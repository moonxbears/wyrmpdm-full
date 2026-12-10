using System.Text.Json;

using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace HackPDM.Adapters.Mcp;

public sealed class McpToolExecutor(
	PdmAdapterHost host,
	McpToolCatalogAdapter toolCatalog,
	PdmExecutionPolicy serverPolicy,
	string transportName = "mcp" )
{
	private readonly PdmAdapterHost _host = host ?? throw new ArgumentNullException( nameof( host ) );
	private readonly McpToolCatalogAdapter _toolCatalog = toolCatalog ?? throw new ArgumentNullException( nameof( toolCatalog ) );
	private readonly PdmExecutionPolicy _serverPolicy = serverPolicy ?? throw new ArgumentNullException( nameof( serverPolicy ) );
	private readonly string _transportName = string.IsNullOrWhiteSpace( transportName ) ? "mcp" : transportName;

	public async ValueTask<CallToolResult> ExecuteAsync(
		RequestContext<CallToolRequestParams> context,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( context );

		string? toolName = context.Params?.Name;
		if( string.IsNullOrWhiteSpace( toolName ) || !_toolCatalog.TryResolveOperation( toolName, out OperationDescriptor descriptor ) )
			throw new McpProtocolException( $"Unknown MCP tool '{toolName}'.", ModelContextProtocol.McpErrorCode.InvalidParams );

		string? callerPrincipal = context.User?.Identity?.Name;
		PdmCallContext callContext = AdapterCallContextFactory.Create(
			_transportName,
			string.IsNullOrWhiteSpace( callerPrincipal ) ? "mcp-client" : callerPrincipal,
			_serverPolicy );

		PdmResult auth = _host.PolicyGate.Authorize( descriptor, callContext, _host.Session );
		if( !auth.IsSuccess )
			return McpErrorMapper.ToErrorToolResult( auth.Error );

		PdmExecutionPolicy effectivePolicy = AdapterCallContextFactory.NarrowPolicy( _host.Session.Policy, callContext.NarrowedPolicy );
		IDictionary<string, JsonElement>? args = context.Params?.Arguments;

		PdmError? paramValidation = ValidateRequiredAndConstraints( descriptor, args );
		if( paramValidation is not null )
			return McpErrorMapper.ToErrorToolResult( paramValidation );

		ThrottledMcpProgressBridge? progress = CreateProgressBridge( context, ct );

		try {
			return await DispatchAsync( descriptor, args, effectivePolicy, progress, ct ).ConfigureAwait( false );
		} catch( OperationCanceledException ) when( ct.IsCancellationRequested ) {
			return McpErrorMapper.ToErrorToolResult( new PdmError( PdmErrorCode.Cancelled, "Operation cancelled by MCP client." ) );
		} catch( JsonException ex ) {
			return McpErrorMapper.ToErrorToolResult( new PdmError( PdmErrorCode.InvalidInput, $"Invalid tool arguments: {ex.Message}" ) );
		} catch( Exception ex ) {
			return McpErrorMapper.ToErrorToolResult( new PdmError( PdmErrorCode.InternalError, ex.Message ) );
		} finally {
			if( progress is not null )
				await progress.FlushAsync().ConfigureAwait( false );
		}
	}

	private async Task<CallToolResult> DispatchAsync(
		OperationDescriptor descriptor,
		IDictionary<string, JsonElement>? args,
		PdmExecutionPolicy effectivePolicy,
		IProgress<PdmProgressEvent>? progress,
		CancellationToken ct )
	{
		switch( descriptor.Name ) {
			case "pdm.probe_server": {
				ProbeServerQuery query = DeserializeRequired<ProbeServerQuery>( args );
				return McpErrorMapper.ToResultToolResult( await _host.Reads.ProbeServerAsync( query, ct ).ConfigureAwait( false ) );
			}
			case "pdm.session_status": {
				return McpErrorMapper.ToResultToolResult( await _host.Reads.GetSessionStatusAsync( ct ).ConfigureAwait( false ) );
			}
			case "pdm.lookup_tables": {
				LookupTablesQuery query = DeserializeOrDefault( args, new LookupTablesQuery() );
				return McpErrorMapper.ToResultToolResult( await _host.Reads.GetLookupTablesAsync( query, ct ).ConfigureAwait( false ) );
			}
			case "pdm.directory_tree": {
				DirectoryTreeQuery query = DeserializeOrDefault( args, new DirectoryTreeQuery() );
				return McpErrorMapper.ToResultToolResult( await _host.Reads.GetDirectoryTreeAsync( query, progress, ct ).ConfigureAwait( false ) );
			}
			case "pdm.find_directories": {
				FindDirectoriesQuery query = DeserializeOrDefault( args, new FindDirectoriesQuery() );
				return McpErrorMapper.ToResultToolResult( await _host.Reads.FindDirectoriesAsync( query, ct ).ConfigureAwait( false ) );
			}
			case "pdm.list_entries": {
				ListEntriesQuery query = DeserializeOrDefault( args, new ListEntriesQuery( null ) );
				return McpErrorMapper.ToResultToolResult( await _host.Reads.ListDirectoryEntriesAsync( query, progress, ct ).ConfigureAwait( false ) );
			}
			case "pdm.entry_details": {
				EntryDetailQuery query = DeserializeRequired<EntryDetailQuery>( args );
				PdmResult<EntryDetailsBundleDto> bundle = await LoadSingleEntryDetailsAsync( query, ct ).ConfigureAwait( false );
				return McpErrorMapper.ToResultToolResult( bundle );
			}
			case "pdm.search_entries": {
				SearchEntriesQuery query = DeserializeOrDefault( args, new SearchEntriesQuery() );
				return McpErrorMapper.ToResultToolResult( await _host.Reads.SearchEntriesAsync( query, ct ).ConfigureAwait( false ) );
			}
			case "pdm.get_preview": {
				PreviewImageQuery query = DeserializeOrDefault( args, new PreviewImageQuery() );
				return McpErrorMapper.ToResultToolResult( await _host.Reads.GetPreviewImageAsync( query, ct ).ConfigureAwait( false ) );
			}
			case "pdm.get_resumable_download": {
				return McpErrorMapper.ToResultToolResult( await _host.Reads.GetResumableDownloadAsync( ct ).ConfigureAwait( false ) );
			}
			case "pdm.dependency_graph": {
				(int[] entryIds, GraphDirection direction) = ParseDependencyGraphArgs( args );
				if( entryIds.Length == 0 )
					return McpErrorMapper.ToErrorToolResult( new PdmError( PdmErrorCode.InvalidInput, "Parameter 'entryIds' must contain at least one entry ID." ) );
				return McpErrorMapper.ToResultToolResult( await _host.Graph.LoadAsync( entryIds, direction, ct ).ConfigureAwait( false ) );
			}
			case "pdm.sign_in": {
				SignInCommand cmd = DeserializeOrDefault( args, new SignInCommand() );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.SignInAsync( cmd, progress, ct ).ConfigureAwait( false ) );
			}
			case "pdm.sign_out": {
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.SignOutAsync( ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_get_latest": {
				PlanGetLatestRequest req = DeserializeOrDefault( args, new PlanGetLatestRequest() );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanGetLatestAsync( req, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_get_latest": {
				ExecuteGetLatestCommand cmd = DeserializeOrDefault( args, new ExecuteGetLatestCommand() );
				if( PdmPolicyCommandGuard.Validate( effectivePolicy, cmd ) is { IsSuccess: false } guard )
					return McpErrorMapper.ToErrorToolResult( guard.Error );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecuteGetLatestAsync( cmd, progress, null, ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_checkout": {
				PlanCheckoutRequest req = DeserializeOrDefault( args, new PlanCheckoutRequest() );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanCheckoutAsync( req, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_checkout": {
				ExecuteCheckoutCommand cmd = DeserializeOrDefault( args, new ExecuteCheckoutCommand() );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecuteCheckoutAsync( cmd, progress, null, ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_uncheckout": {
				PlanUnCheckoutRequest req = DeserializeRequired<PlanUnCheckoutRequest>( args );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanUnCheckoutAsync( req, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_uncheckout": {
				ExecuteUnCheckoutCommand cmd = DeserializeRequired<ExecuteUnCheckoutCommand>( args );
				if( PdmPolicyCommandGuard.Validate( effectivePolicy, cmd ) is { IsSuccess: false } guard )
					return McpErrorMapper.ToErrorToolResult( guard.Error );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecuteUnCheckoutAsync( cmd, progress, ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_commit": {
				PlanCommitRequest req = DeserializeOrDefault( args, new PlanCommitRequest() );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanCommitAsync( req, progress, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_commit": {
				ExecuteCommitCommand cmd = DeserializeOrDefault( args, new ExecuteCommitCommand() );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecuteCommitAsync( cmd, progress, null, ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_logical_delete": {
				PlanLogicalDeleteRequest req = DeserializeRequired<PlanLogicalDeleteRequest>( args );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanLogicalDeleteAsync( req, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_logical_delete": {
				ExecuteLogicalDeleteCommand cmd = DeserializeRequired<ExecuteLogicalDeleteCommand>( args );
				if( PdmPolicyCommandGuard.Validate( effectivePolicy, cmd ) is { IsSuccess: false } guard )
					return McpErrorMapper.ToErrorToolResult( guard.Error );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecuteLogicalDeleteAsync( cmd, progress, ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_restore_deleted": {
				PlanRestoreRequest req = DeserializeOrDefault( args, new PlanRestoreRequest() );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanRestoreDeletedAsync( req, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_restore_deleted": {
				ExecuteRestoreCommand cmd = DeserializeOrDefault( args, new ExecuteRestoreCommand() );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecuteRestoreDeletedAsync( cmd, progress, ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_permanent_delete": {
				PlanPermanentDeleteRequest req = DeserializeRequired<PlanPermanentDeleteRequest>( args );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanPermanentDeleteAsync( req, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_permanent_delete": {
				ExecutePermanentDeleteCommand cmd = DeserializeRequired<ExecutePermanentDeleteCommand>( args );
				if( !cmd.ConfirmPermanentDeletion )
					return McpErrorMapper.ToErrorToolResult( new PdmError( PdmErrorCode.ValidationFailed, "confirmPermanentDeletion must be true." ) );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecutePermanentDeleteAsync( cmd, progress, ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_version_download": {
				PlanVersionDownloadRequest req = DeserializeRequired<PlanVersionDownloadRequest>( args );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanVersionDownloadAsync( req, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_download_versions": {
				ExecuteDownloadVersionsCommand cmd = DeserializeRequired<ExecuteDownloadVersionsCommand>( args );
				if( PdmPolicyCommandGuard.Validate( effectivePolicy, cmd ) is { IsSuccess: false } guard )
					return McpErrorMapper.ToErrorToolResult( guard.Error );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecuteDownloadVersionsAsync( cmd, progress, null, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_resume_download": {
				return McpErrorMapper.ToResultToolResult( await this._host.Workflow.ExecuteResumeDownloadAsync( progress, null, ct ).ConfigureAwait( false ) );
			}
			case "pdm.clear_resumable_download": {
				return McpErrorMapper.ToResultToolResult( await this._host.Workflow.ClearResumableDownloadAsync( ct ).ConfigureAwait( false ) );
			}
			case "pdm.upload_preview": {
				UploadPreviewImageCommand cmd = DeserializeRequired<UploadPreviewImageCommand>( args );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.UploadPreviewImageAsync( cmd, ct ).ConfigureAwait( false ) );
			}
			case "pdm.plan_local_delete": {
				PlanLocalDeleteRequest req = DeserializeRequired<PlanLocalDeleteRequest>( args );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.PlanLocalDeleteAsync( req, ct ).ConfigureAwait( false ) );
			}
			case "pdm.execute_local_delete": {
				ExecuteLocalDeleteCommand cmd = DeserializeRequired<ExecuteLocalDeleteCommand>( args );
				if( CheckPlanDigestPolicy( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } digestErr )
					return McpErrorMapper.ToErrorToolResult( digestErr );
				return McpErrorMapper.ToResultToolResult( await _host.Workflow.ExecuteLocalDeleteAsync( cmd, ct ).ConfigureAwait( false ) );
			}
			default:
			return McpErrorMapper.ToErrorToolResult( new PdmError( PdmErrorCode.NotFound, $"Operation '{descriptor.Name}' is not supported by the MCP dispatcher." ) );
		}
	}

	private async Task<PdmResult<EntryDetailsBundleDto>> LoadSingleEntryDetailsAsync( EntryDetailQuery query, CancellationToken ct )
	{
		PdmResult<IReadOnlyList<VersionHistoryDto>> history = await _host.Reads.GetEntryHistoryAsync( query, ct ).ConfigureAwait( false );
		if( !history.IsSuccess )
			return PdmResult<EntryDetailsBundleDto>.Failure( history.Error! );

		PdmResult<IReadOnlyList<VersionRelationDto>> parents = await _host.Reads.GetEntryParentsAsync( query, ct ).ConfigureAwait( false );
		if( !parents.IsSuccess )
			return PdmResult<EntryDetailsBundleDto>.Failure( parents.Error! );

		PdmResult<IReadOnlyList<VersionRelationDto>> children = await _host.Reads.GetEntryChildrenAsync( query, ct ).ConfigureAwait( false );
		if( !children.IsSuccess )
			return PdmResult<EntryDetailsBundleDto>.Failure( children.Error! );

		PdmResult<IReadOnlyList<VersionPropertyDto>> props = await _host.Reads.GetEntryPropertiesAsync( query, ct ).ConfigureAwait( false );
		if( !props.IsSuccess )
			return PdmResult<EntryDetailsBundleDto>.Failure( props.Error! );

		return PdmResult<EntryDetailsBundleDto>.Success( new EntryDetailsBundleDto(
			query.EntryId,
			history.Value ?? [],
			parents.Value ?? [],
			children.Value ?? [],
			props.Value ?? [] ) );
	}

	private static PdmError? CheckPlanDigestPolicy(
		OperationDescriptor descriptor,
		PdmExecutionPolicy effectivePolicy,
		string? expectedPlanDigest )
	{
		if( effectivePolicy.RequirePlanConfirmationToken
			&& descriptor.Capabilities.HasFlag( PdmOperationCapabilities.RequiresPlanDigest )
			&& string.IsNullOrWhiteSpace( expectedPlanDigest ) ) {
			return new PdmError(
				PdmErrorCode.PreconditionFailed,
				$"Operation '{descriptor.Name}' requires 'expectedPlanDigest' from the corresponding plan tool under the active policy." );
		}
		return null;
	}

	private static PdmError? ValidateRequiredAndConstraints(
		OperationDescriptor descriptor,
		IDictionary<string, JsonElement>? args )
	{
		foreach( OperationParameterDescriptor param in descriptor.Parameters ) {
			JsonElement val = default;
			bool hasValue = args is not null && TryGetArgumentCaseInsensitive( args, param.Name, out val ) && val.ValueKind != JsonValueKind.Null && val.ValueKind != JsonValueKind.Undefined;
			if( param.Required && !hasValue )
				return new PdmError( PdmErrorCode.InvalidInput, $"Missing required parameter '{param.Name}'." );

			if( !hasValue )
				continue;

			if( ( param.Minimum.HasValue || param.Maximum.HasValue ) && val.ValueKind == JsonValueKind.Number && val.TryGetInt64( out long num ) ) {
				if( param.Minimum is int min && num < min )
					return new PdmError( PdmErrorCode.InvalidInput, $"Parameter '{param.Name}' must be >= {min}." );
				if( param.Maximum is int max && num > max )
					return new PdmError( PdmErrorCode.InvalidInput, $"Parameter '{param.Name}' must be <= {max}." );
			}

			if( param.AllowedValues is { Count: > 0 } allowed && val.ValueKind == JsonValueKind.String ) {
				string? str = val.GetString();
				if( str is null || !allowed.Any( a => string.Equals( a, str, StringComparison.OrdinalIgnoreCase ) ) )
					return new PdmError( PdmErrorCode.InvalidInput, $"Parameter '{param.Name}' must be one of: {string.Join( ", ", allowed )}." );
			}
		}
		return null;
	}

	private static (int[] EntryIds, GraphDirection Direction) ParseDependencyGraphArgs( IDictionary<string, JsonElement>? args )
	{
		int[] entryIds = [];
		GraphDirection direction = GraphDirection.Both;

		if( args is not null ) {
			if( TryGetArgumentCaseInsensitive( args, "entryIds", out JsonElement idsEl ) && idsEl.ValueKind == JsonValueKind.Array ) {
				List<int> ids = [];
				foreach( JsonElement el in idsEl.EnumerateArray() ) {
					if( el.ValueKind == JsonValueKind.Number && el.TryGetInt32( out int id ) )
						ids.Add( id );
				}
				entryIds = [ .. ids ];
			}

			if( TryGetArgumentCaseInsensitive( args, "direction", out JsonElement dirEl )
				&& dirEl.ValueKind == JsonValueKind.String
				&& Enum.TryParse( dirEl.GetString(), ignoreCase: true, out GraphDirection parsed ) ) {
				direction = parsed;
			}
		}

		return (entryIds, direction);
	}

	private static bool TryGetArgumentCaseInsensitive(
		IDictionary<string, JsonElement> args,
		string name,
		out JsonElement value )
	{
		if( args.TryGetValue( name, out value ) )
			return true;

		foreach( KeyValuePair<string, JsonElement> kv in args ) {
			if( string.Equals( kv.Key, name, StringComparison.OrdinalIgnoreCase ) ) {
				value = kv.Value;
				return true;
			}
		}
		value = default;
		return false;
	}

	private static T DeserializeRequired<T>( IDictionary<string, JsonElement>? args )
		=> McpJsonSerialization.DeserializeArguments<T>( args )
			?? throw new JsonException( $"Could not deserialize arguments as '{typeof( T ).Name}'." );

	private static T DeserializeOrDefault<T>( IDictionary<string, JsonElement>? args, T fallback )
		=> args is null or { Count: 0 }
			? fallback
			: McpJsonSerialization.DeserializeArguments<T>( args ) ?? fallback;

	private static ThrottledMcpProgressBridge? CreateProgressBridge(
		RequestContext<CallToolRequestParams> context,
		CancellationToken ct )
	{
		if( context.Params?.ProgressToken is not { } token )
			return null;

		return new ThrottledMcpProgressBridge( context.Server, token, ct );
	}

	private sealed class ThrottledMcpProgressBridge(
		McpServer server,
		ProgressToken token,
		CancellationToken ct ) : IProgress<PdmProgressEvent>
	{
		private readonly Lock _gate = new();
		private readonly List<Task> _pending = [];
		private long _lastTransferTickMs;

		public void Report( PdmProgressEvent ev )
		{
			if( ct.IsCancellationRequested )
				return;

			if( ev.Kind == PdmProgressKind.TransferBytes ) {
				long now = Environment.TickCount64;
				long prev = Volatile.Read( ref _lastTransferTickMs );
				if( now - prev < 100 )
					return;
				Volatile.Write( ref _lastTransferTickMs, now );
			}

			ProgressNotificationValue value = new()
			{
				Progress = ev.Processed,
				Total = ev.Total > 0 ? ev.Total : null,
				Message = ev.Message ?? ev.Phase ?? ev.Kind.ToString(),
			};

			Task sendTask = SendSafeAsync( value );
			lock( _gate )
				_pending.Add( sendTask );
		}

		public Task FlushAsync()
		{
			Task[] snapshot;
			lock( _gate ) {
				if( _pending.Count == 0 )
					return Task.CompletedTask;
				snapshot = [ .. _pending ];
				_pending.Clear();
			}
			return Task.WhenAll( snapshot );
		}

		private async Task SendSafeAsync( ProgressNotificationValue value )
		{
			try {
				await server.NotifyProgressAsync( token, value, cancellationToken: ct ).ConfigureAwait( false );
			} catch( Exception ) {
				// Progress notifications are best-effort; observe cancellation/disconnect faults cleanly.
			}
		}
	}
}