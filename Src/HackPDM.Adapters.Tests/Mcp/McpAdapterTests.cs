using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text.Json;

using HackPDM.Adapters.Common;
using HackPDM.Adapters.Mcp;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HackPDM.Adapters.Tests.Mcp;

public sealed class McpAdapterTests
{
	[Fact]
	public void ToolCatalogAdapter_MapsAllCompositeOperations_WithCapabilityAnnotationsAndSchema()
	{
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );
		McpToolCatalogAdapter adapter = new( catalog );

		IReadOnlyList<Tool> allTools = adapter.ListVisibleTools( PdmExecutionPolicy.DesktopDefault );
		Assert.Equal( catalog.GetAll().Count, allTools.Count );

		Tool checkoutExec = Assert.Single( allTools, static t => t.Name == "pdm_execute_checkout" );
		Assert.NotNull( checkoutExec.Annotations );
		Assert.False( checkoutExec.Annotations!.ReadOnlyHint );
		Assert.False( checkoutExec.Annotations.DestructiveHint );
		Assert.True( checkoutExec.Annotations.OpenWorldHint );

		Tool permDelete = Assert.Single( allTools, static t => t.Name == "pdm_execute_permanent_delete" );
		Assert.True( permDelete.Annotations!.DestructiveHint );
		Assert.True( permDelete.InputSchema.TryGetProperty( "required", out JsonElement reqEl ) );
		string[] requiredNames = [ .. reqEl.EnumerateArray().Select( static e => e.GetString()! ) ];
		Assert.Contains( "entryIds", requiredNames );
		Assert.Contains( "confirmPermanentDeletion", requiredNames );

		Tool graphTool = Assert.Single( allTools, static t => t.Name == "pdm_dependency_graph" );
		Assert.True( graphTool.Annotations!.ReadOnlyHint );
		Assert.True( graphTool.Annotations.IdempotentHint );
		Assert.True( graphTool.InputSchema.TryGetProperty( "properties", out JsonElement graphProps ) );
		Assert.True( graphProps.TryGetProperty( "direction", out JsonElement dirProp ) );
		Assert.True( dirProp.TryGetProperty( "enum", out _ ) );

		Tool resumeTool = Assert.Single( allTools, static t => t.Name == "pdm_execute_resume_download" );
		Assert.False( resumeTool.Annotations!.ReadOnlyHint );
		Tool clearResumeTool = Assert.Single( allTools, static t => t.Name == "pdm_clear_resumable_download" );
		Assert.False( clearResumeTool.Annotations!.ReadOnlyHint );
		Assert.True( clearResumeTool.Annotations.IdempotentHint );
	}

	[Fact]
	public void LaunchOptions_And_PolicyFiltering_EnforceReadOnlyAndNoDestructive()
	{
		McpServerLaunchOptions readOnlyOpts = McpServerLaunchOptions.Parse( [ "--stdio", "--read-only" ] );
		PdmExecutionPolicy readOnlyPolicy = readOnlyOpts.BuildEffectivePolicy();
		Assert.True( readOnlyPolicy.ReadOnly );
		Assert.False( readOnlyPolicy.AllowDestructive );
		Assert.True( readOnlyPolicy.RequirePlanConfirmationToken );

		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );
		McpToolCatalogAdapter adapter = new( catalog );

		IReadOnlyList<Tool> readOnlyTools = adapter.ListVisibleTools( readOnlyPolicy );
		Assert.NotEmpty( readOnlyTools );
		foreach( Tool tool in readOnlyTools ) {
			Assert.True( adapter.TryResolveOperation( tool.Name, out OperationDescriptor desc ) );
			Assert.NotEqual( OperationKind.Mutation, desc.Kind );
			Assert.True( desc.Capabilities.HasFlag( PdmOperationCapabilities.ReadOnly ) );
		}
		Assert.Contains( readOnlyTools, static t => t.Name == "pdm_plan_checkout" );
		Assert.Contains( readOnlyTools, static t => t.Name == "pdm_dependency_graph" );
		Assert.DoesNotContain( readOnlyTools, static t => t.Name == "pdm_execute_checkout" );
		Assert.DoesNotContain( readOnlyTools, static t => t.Name == "pdm_execute_resume_download" );
		Assert.DoesNotContain( readOnlyTools, static t => t.Name == "pdm_clear_resumable_download" );

		McpServerLaunchOptions noDestructiveOpts = McpServerLaunchOptions.Parse( [ "--http", "--bind", "127.0.0.1:5190", "--no-destructive", "--token", "tok" ] );
		PdmExecutionPolicy noDestructivePolicy = noDestructiveOpts.BuildEffectivePolicy();
		IReadOnlyList<Tool> nonDestructiveTools = adapter.ListVisibleTools( noDestructivePolicy );
		Assert.Contains( nonDestructiveTools, static t => t.Name == "pdm_execute_checkout" );
		Assert.DoesNotContain( nonDestructiveTools, static t => t.Name == "pdm_execute_logical_delete" );
		Assert.DoesNotContain( nonDestructiveTools, static t => t.Name == "pdm_execute_permanent_delete" );
		Assert.DoesNotContain( nonDestructiveTools, static t => t.Name == "pdm_execute_local_delete" );
	}

	[Fact]
	public void HttpSecurityValidator_EnforcesFixedTimeBearerAuth_AndStrictOriginValidation()
	{
		McpHttpSecurityOptions opts = new(
			ExpectedBearerToken: "super-secret-token-123",
			AllowedOrigins: [ "https://trusted.local:8443" ],
			AllowLoopbackOrigins: true );

		Assert.True( McpHttpSecurityValidator.ValidateRequest( null, "Bearer super-secret-token-123", opts ).IsAllowed );
		Assert.True( McpHttpSecurityValidator.ValidateRequest( "http://127.0.0.1:5190", "Bearer super-secret-token-123", opts ).IsAllowed );
		Assert.True( McpHttpSecurityValidator.ValidateRequest( "http://localhost:3000", "Bearer super-secret-token-123", opts ).IsAllowed );
		Assert.True( McpHttpSecurityValidator.ValidateRequest( "https://trusted.local:8443", "Bearer super-secret-token-123", opts ).IsAllowed );

		McpSecurityValidationResult missingToken = McpHttpSecurityValidator.ValidateRequest( null, null, opts );
		Assert.False( missingToken.IsAllowed );
		Assert.Equal( 401, missingToken.StatusCode );

		McpSecurityValidationResult wrongToken = McpHttpSecurityValidator.ValidateRequest( null, "Bearer wrong-token", opts );
		Assert.False( wrongToken.IsAllowed );
		Assert.Equal( 401, wrongToken.StatusCode );

		McpSecurityValidationResult evilOrigin = McpHttpSecurityValidator.ValidateRequest( "https://evil.example", "Bearer super-secret-token-123", opts );
		Assert.False( evilOrigin.IsAllowed );
		Assert.Equal( 403, evilOrigin.StatusCode );

		McpSecurityValidationResult privateLanOrigin = McpHttpSecurityValidator.ValidateRequest( "http://192.168.1.50:8080", "Bearer super-secret-token-123", opts );
		Assert.False( privateLanOrigin.IsAllowed );
		Assert.Equal( 403, privateLanOrigin.StatusCode );

		McpSecurityValidationResult nullOrigin = McpHttpSecurityValidator.ValidateRequest( "null", "Bearer super-secret-token-123", opts );
		Assert.False( nullOrigin.IsAllowed );
		Assert.Equal( 403, nullOrigin.StatusCode );
	}

	[Fact]
	public void McpErrorMapper_MapsPdmErrorCatalog_AndSanitizesInternalErrors()
	{
		PdmError err = new(
			PdmErrorCode.PartialFailure,
			"2 items failed",
			Target: "commit",
			ItemErrors: [ new PdmItemError( "101", PdmErrorCode.Conflict, "Locked by bob", "part.sldprt" ) ] );

		CallToolResult result = McpErrorMapper.ToErrorToolResult( err );
		Assert.True( result.IsError );
		TextContentBlock block = Assert.IsType<TextContentBlock>( Assert.Single( result.Content ) );
		McpErrorPayload? payload = JsonSerializer.Deserialize( block.Text, McpJsonContext.Default.McpErrorPayload );
		Assert.NotNull( payload );
		Assert.Equal( "partial_failure", payload!.Code );
		Assert.Equal( PdmErrorCode.PartialFailure, payload.PdmErrorCode );
		Assert.Single( payload.ItemErrors! );

		CallToolResult internalResult = McpErrorMapper.ToErrorToolResult( new PdmError( PdmErrorCode.InternalError, "C:\\secret\\trace" ) );
		Assert.True( internalResult.IsError );
		TextContentBlock internalBlock = Assert.IsType<TextContentBlock>( Assert.Single( internalResult.Content ) );
		Assert.DoesNotContain( "secret", internalBlock.Text, StringComparison.OrdinalIgnoreCase );
	}

	[Fact]
	public async Task InMemoryMcpStream_SupportsTools_Progress_PolicyBlocking_Cancellation_AndResources()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.DesktopDefault );
		ProgressFakeReadClient reads = new();
		ProgressFakeWorkflowService workflow = new();
		FakeDependencyGraphService graph = new();

		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithPolicy( PdmExecutionPolicy.DesktopDefault )
			.WithSessionContext( session )
			.WithReadClient( reads )
			.WithWorkflowService( workflow )
			.WithGraphService( graph )
			.WithLocalFileWatcher( new NoOpWatcher() )
			.Build();

		PdmExecutionPolicy serverPolicy = PdmExecutionPolicy.HeadlessSafeDefault with { AllowDestructive = true };

		Pipe clientToServer = new();
		Pipe serverToClient = new();

		ServiceCollection services = new();
		services
			.AddMcpServer()
			.WithStreamServerTransport( clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream() )
			.ConfigureWyrmPdmMcpServer( host, serverPolicy, "mcp-test" );

		await using ServiceProvider sp = services.BuildServiceProvider();
		ModelContextProtocol.Server.McpServer server = sp.GetRequiredService<ModelContextProtocol.Server.McpServer>();

		using CancellationTokenSource serverCts = new();
		Task serverRunTask = server.RunAsync( serverCts.Token );

		await using McpClient client = await McpClient.CreateAsync(
			new StreamClientTransport( clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream(), NullLoggerFactory.Instance ),
			loggerFactory: NullLoggerFactory.Instance,
			cancellationToken: CancellationToken.None );

		IList<McpClientTool> tools = await client.ListToolsAsync();
		Assert.Contains( tools, static t => t.Name == "pdm_plan_checkout" );
		Assert.Contains( tools, static t => t.Name == "pdm_execute_checkout" );
		Assert.Contains( tools, static t => t.Name == "pdm_dependency_graph" );

		// Progress forwarding via _meta.progressToken
		ConcurrentQueue<ProgressNotificationValue> progressUpdates = new();
		TaskCompletionSource<ProgressNotificationValue> firstProgress = new( TaskCreationOptions.RunContinuationsAsynchronously );
		IProgress<ProgressNotificationValue> progress = new SynchronousTestProgress<ProgressNotificationValue>( value =>
		{
			progressUpdates.Enqueue( value );
			firstProgress.TrySetResult( value );
		} );
		CallToolResult execResult = await client.CallToolAsync(
			"pdm_execute_checkout",
			new Dictionary<string, object?> { [ "entryIds" ] = new[] { 10, 20 } },
			progress: progress );
		Assert.False( execResult.IsError ?? false );

		ProgressNotificationValue received = await firstProgress.Task.WaitAsync( TimeSpan.FromSeconds( 5 ) );
		Assert.NotNull( received );
		Assert.NotEmpty( progressUpdates );

		// RequirePlanConfirmationToken blocks permanent delete without expectedPlanDigest
		CallToolResult missingDigest = await client.CallToolAsync(
			"pdm_execute_permanent_delete",
			new Dictionary<string, object?>
			{
				[ "entryIds" ] = new[] { 10 },
				[ "confirmPermanentDeletion" ] = true,
			} );
		Assert.True( missingDigest.IsError );
		TextContentBlock digestErrBlock = Assert.IsType<TextContentBlock>( Assert.Single( missingDigest.Content ) );
		McpErrorPayload? digestErr = JsonSerializer.Deserialize( digestErrBlock.Text, McpJsonContext.Default.McpErrorPayload );
		Assert.Equal( "precondition_failed", digestErr?.Code );

		// Passing planDigest succeeds
		CallToolResult permOk = await client.CallToolAsync(
			"pdm_execute_permanent_delete",
			new Dictionary<string, object?>
			{
				[ "entryIds" ] = new[] { 10 },
				[ "confirmPermanentDeletion" ] = true,
				[ "expectedPlanDigest" ] = "digest-perm-delete",
			} );
		Assert.False( permOk.IsError ?? false );

		// Canonical resume operations dispatch cleanly through McpToolExecutor
		CallToolResult resumeOk = await client.CallToolAsync( "pdm_execute_resume_download" );
		Assert.False( resumeOk.IsError ?? false );
		Assert.Contains( "pdm.execute_resume_download", workflow.InvokedOperations );

		CallToolResult clearResumeOk = await client.CallToolAsync( "pdm_clear_resumable_download" );
		Assert.False( clearResumeOk.IsError ?? false );
		Assert.Contains( "pdm.clear_resumable_download", workflow.InvokedOperations );

		// Resources & templates
		IList<McpClientResource> resources = await client.ListResourcesAsync();
		Assert.Contains( resources, static r => r.Uri == McpResourceHandler.SessionStatusUri );
		Assert.Contains( resources, static r => r.Uri == McpResourceHandler.VaultTreeUri );

		IList<McpClientResourceTemplate> templates = await client.ListResourceTemplatesAsync();
		Assert.Contains( templates, static t => t.UriTemplate == McpResourceHandler.DirectoryEntriesTemplate );
		Assert.Contains( templates, static t => t.UriTemplate == McpResourceHandler.EntryHistoryTemplate );
		Assert.Contains( templates, static t => t.UriTemplate == McpResourceHandler.EntryPropertiesTemplate );
		Assert.Contains( templates, static t => t.UriTemplate == McpResourceHandler.VersionPreviewTemplate );
		Assert.Contains( templates, static t => t.UriTemplate == McpResourceHandler.EntryGraphTemplate );

		ReadResourceResult treeRead = await client.ReadResourceAsync( McpResourceHandler.VaultTreeUri );
		TextResourceContents treeText = Assert.IsType<TextResourceContents>( Assert.Single( treeRead.Contents ) );
		Assert.Contains( "root", treeText.Text, StringComparison.Ordinal );

		ReadResourceResult previewRead = await client.ReadResourceAsync( "wyrmpdm://vault/versions/42/preview" );
		BlobResourceContents previewBlob = Assert.IsType<BlobResourceContents>( Assert.Single( previewRead.Contents ) );
		Assert.Equal( new byte[] { 0x89, 0x50, 0x4E, 0x47 }, previewBlob.DecodedData.ToArray() );

		ReadResourceResult graphRead = await client.ReadResourceAsync( "wyrmpdm://vault/entries/7/graph?direction=Parents" );
		TextResourceContents graphText = Assert.IsType<TextResourceContents>( Assert.Single( graphRead.Contents ) );
		Assert.Contains( "7", graphText.Text, StringComparison.Ordinal );

		serverCts.Cancel();
		try { await serverRunTask; } catch( OperationCanceledException ) { }
		await host.DisposeAsync();
	}

	[Fact]
	public async Task ReadOnlyPolicy_BlocksMutationOnToolsCall_AndNoDestructiveBlocksOverwrite()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.DesktopDefault );
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithPolicy( PdmExecutionPolicy.DesktopDefault )
			.WithSessionContext( session )
			.WithReadClient( new ProgressFakeReadClient() )
			.WithWorkflowService( new ProgressFakeWorkflowService() )
			.WithGraphService( new FakeDependencyGraphService() )
			.WithLocalFileWatcher( new NoOpWatcher() )
			.Build();

		// 1. ReadOnly server filters Mutation tools out of tools/list AND blocks tools/call if invoked directly
		await using( InMemoryMcpPair readOnlyPair = await InMemoryMcpPair.CreateAsync( host, PdmExecutionPolicy.ReadOnlyDefault ) ) {
			IList<McpClientTool> listed = await readOnlyPair.Client.ListToolsAsync();
			Assert.DoesNotContain( listed, static t => t.Name == "pdm_execute_checkout" );

			CallToolResult denied = await readOnlyPair.Client.CallToolAsync(
				"pdm_execute_checkout",
				new Dictionary<string, object?> { [ "entryIds" ] = new[] { 1 } } );
			Assert.True( denied.IsError );
			Assert.Contains( "policy_denied", ( ( TextContentBlock )denied.Content[ 0 ] ).Text, StringComparison.Ordinal );
		}

		// 2. NoDestructive blocks Overwrite on execute_download_versions while allowing Skip
		await using( InMemoryMcpPair noDestructPair = await InMemoryMcpPair.CreateAsync( host, PdmExecutionPolicy.HeadlessSafeDefault ) ) {
			CallToolResult overwriteDenied = await noDestructPair.Client.CallToolAsync(
				"pdm_execute_download_versions",
				new Dictionary<string, object?>
				{
					[ "versionIds" ] = new[] { 55 },
					[ "conflictResolution" ] = "Overwrite",
				} );
			Assert.True( overwriteDenied.IsError );
			Assert.Contains( "policy_denied", ( ( TextContentBlock )overwriteDenied.Content[ 0 ] ).Text, StringComparison.Ordinal );

			CallToolResult skipAllowed = await noDestructPair.Client.CallToolAsync(
				"pdm_execute_download_versions",
				new Dictionary<string, object?>
				{
					[ "versionIds" ] = new[] { 55 },
					[ "conflictResolution" ] = "Skip",
				} );
			Assert.False( skipAllowed.IsError ?? false );
		}

		await host.DisposeAsync();
	}

	[Fact]
	public async Task HeadlessSafeDefault_BlocksDestructiveWorkflowFlags_WithoutInvokingWorkflowService()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		ProgressFakeWorkflowService workflow = new();
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithPolicy( PdmExecutionPolicy.HeadlessSafeDefault )
			.WithSessionContext( session )
			.WithReadClient( new ProgressFakeReadClient() )
			.WithWorkflowService( workflow )
			.WithGraphService( new FakeDependencyGraphService() )
			.WithLocalFileWatcher( new NoOpWatcher() )
			.Build();

		await using InMemoryMcpPair pair = await InMemoryMcpPair.CreateAsync( host, PdmExecutionPolicy.HeadlessSafeDefault );

		CallToolResult getLatestDenied = await pair.Client.CallToolAsync(
			"pdm_execute_get_latest",
			new Dictionary<string, object?>
			{
				[ "entryIds" ] = new[] { 1 },
				[ "overwriteLocalModified" ] = true,
			} );
		Assert.True( getLatestDenied.IsError );
		Assert.Contains( "policy_denied", ( ( TextContentBlock )getLatestDenied.Content[ 0 ] ).Text, StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_get_latest", workflow.InvokedOperations );

		CallToolResult unCheckoutDenied = await pair.Client.CallToolAsync(
			"pdm_execute_uncheckout",
			new Dictionary<string, object?>
			{
				[ "entryIds" ] = new[] { 1 },
				[ "revertLocalChanges" ] = true,
			} );
		Assert.True( unCheckoutDenied.IsError );
		Assert.Contains( "policy_denied", ( ( TextContentBlock )unCheckoutDenied.Content[ 0 ] ).Text, StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_uncheckout", workflow.InvokedOperations );

		CallToolResult downloadDenied = await pair.Client.CallToolAsync(
			"pdm_execute_download_versions",
			new Dictionary<string, object?>
			{
				[ "versionIds" ] = new[] { 55 },
				[ "conflictResolution" ] = "Overwrite",
			} );
		Assert.True( downloadDenied.IsError );
		Assert.Contains( "policy_denied", ( ( TextContentBlock )downloadDenied.Content[ 0 ] ).Text, StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_download_versions", workflow.InvokedOperations );

		CallToolResult getLatestOk = await pair.Client.CallToolAsync(
			"pdm_execute_get_latest",
			new Dictionary<string, object?>
			{
				[ "entryIds" ] = new[] { 1 },
				[ "overwriteLocalModified" ] = false,
			} );
		Assert.False( getLatestOk.IsError ?? false );
		Assert.Contains( "pdm.execute_get_latest", workflow.InvokedOperations );

		CallToolResult unCheckoutOk = await pair.Client.CallToolAsync(
			"pdm_execute_uncheckout",
			new Dictionary<string, object?>
			{
				[ "entryIds" ] = new[] { 1 },
				[ "revertLocalChanges" ] = false,
			} );
		Assert.False( unCheckoutOk.IsError ?? false );
		Assert.Contains( "pdm.execute_uncheckout", workflow.InvokedOperations );

		CallToolResult downloadOk = await pair.Client.CallToolAsync(
			"pdm_execute_download_versions",
			new Dictionary<string, object?>
			{
				[ "versionIds" ] = new[] { 55 },
				[ "conflictResolution" ] = "Skip",
			} );
		Assert.False( downloadOk.IsError ?? false );
		Assert.Contains( "pdm.execute_download_versions", workflow.InvokedOperations );

		await host.DisposeAsync();
	}

	private sealed class InMemoryMcpPair : IAsyncDisposable
	{
		private readonly ServiceProvider _sp;
		private readonly CancellationTokenSource _cts;
		private readonly Task _serverTask;
		public McpClient Client { get; }

		private InMemoryMcpPair( ServiceProvider sp, CancellationTokenSource cts, Task serverTask, McpClient client )
		{
			_sp = sp;
			_cts = cts;
			_serverTask = serverTask;
			Client = client;
		}

		public static async Task<InMemoryMcpPair> CreateAsync( PdmAdapterHost host, PdmExecutionPolicy serverPolicy )
		{
			Pipe clientToServer = new();
			Pipe serverToClient = new();

			ServiceCollection services = new();
			services
				.AddMcpServer()
				.WithStreamServerTransport( clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream() )
				.ConfigureWyrmPdmMcpServer( host, serverPolicy, "mcp-test" );

			ServiceProvider sp = services.BuildServiceProvider();
			ModelContextProtocol.Server.McpServer server = sp.GetRequiredService<ModelContextProtocol.Server.McpServer>();
			CancellationTokenSource cts = new();
			Task serverTask = server.RunAsync( cts.Token );

			McpClient client = await McpClient.CreateAsync(
				new StreamClientTransport( clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream(), NullLoggerFactory.Instance ),
				loggerFactory: NullLoggerFactory.Instance,
				cancellationToken: CancellationToken.None );

			return new InMemoryMcpPair( sp, cts, serverTask, client );
		}

		public async ValueTask DisposeAsync()
		{
			await Client.DisposeAsync().ConfigureAwait( false );
			_cts.Cancel();
			try { await _serverTask.ConfigureAwait( false ); } catch( OperationCanceledException ) { }
			_cts.Dispose();
			await _sp.DisposeAsync().ConfigureAwait( false );
		}
	}

	private sealed class SynchronousTestProgress<T>( Action<T> onReport ) : IProgress<T>
	{
		public void Report( T value ) => onReport( value );
	}

	private sealed class NoOpWatcher : ILocalFileWatcher
	{
		public event Action<IReadOnlyList<LocalFileChange>>? Changed { add { } remove { } }
		public event Action? Overflowed { add { } remove { } }
		public void Watch( string? folder ) { }
	}

	private sealed class FakeDependencyGraphService : IDependencyGraphService
	{
		public Task<PdmResult<DependencyGraph>> LoadAsync( IReadOnlyList<int> entryIds, GraphDirection direction, CancellationToken ct = default )
			=> Task.FromResult( PdmResult<DependencyGraph>.Success(
				new DependencyGraph( entryIds, [ new GraphNode( entryIds[ 0 ], "assy.sldasm", "sldasm", 1024, "CAD", 10, false, false, "root\\assy.sldasm" ) ], [], false ) ) );
	}

	private sealed class ProgressFakeReadClient : IPdmReadClient
	{
		private readonly FakeReadClient _inner = new();
		public IOdooReadOnlyGateway ReadOnlyGateway => _inner.ReadOnlyGateway;
		public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default ) => _inner.ProbeServerAsync( query, ct );
		public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default )
			=> Task.FromResult( PdmResult<SessionStatusDto>.Success( new SessionStatusDto( true, 42, "tester", "pdm", "https://odoo.test", 7, "NODE", 1, ".", "." ) ) );
		public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default ) => _inner.GetLookupTablesAsync( query, ct );
		public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default ) => _inner.IsCurrentUserPdmAdminAsync( ct );
		public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.GetDirectoryTreeAsync( query, progress, ct );
		public Task<PdmResult<IReadOnlyList<DirectorySummaryDto>>> FindDirectoriesAsync( FindDirectoriesQuery query, CancellationToken ct = default ) => _inner.FindDirectoriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<int>>> GetDirectoryEntryIdsAsync( DirectoryEntryIdsQuery query, CancellationToken ct = default ) => _inner.GetDirectoryEntryIdsAsync( query, ct );
		public Task<PdmResult<EntryListPageDto>> ListDirectoryEntriesAsync( ListEntriesQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ListDirectoryEntriesAsync( query, progress, ct );
		public Task<PdmResult<EntryDto?>> RefreshEntryStatusAsync( RefreshEntryQuery query, CancellationToken ct = default ) => _inner.RefreshEntryStatusAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionHistoryDto>>> GetEntryHistoryAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryHistoryAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryParentsAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryParentsAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryChildrenAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryChildrenAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionPropertyDto>>> GetEntryPropertiesAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryPropertiesAsync( query, ct );
		public Task<PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>> GetVersionsBatchAsync( IReadOnlyList<int> versionIds, CancellationToken ct = default ) => _inner.GetVersionsBatchAsync( versionIds, ct );
		public Task<PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>> GetEntryDetailsBatchAsync( BatchEntryDetailsQuery query, CancellationToken ct = default ) => _inner.GetEntryDetailsBatchAsync( query, ct );
		public Task<PdmResult<SearchResultsDto>> SearchEntriesAsync( SearchEntriesQuery query, CancellationToken ct = default ) => _inner.SearchEntriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<SearchablePropertyDto>>> GetSearchablePropertiesAsync( CancellationToken ct = default ) => _inner.GetSearchablePropertiesAsync( ct );
		public Task<PdmResult<PreviewImageDto?>> GetPreviewImageAsync( PreviewImageQuery query, CancellationToken ct = default )
			=> Task.FromResult( PdmResult<PreviewImageDto?>.Success( new PreviewImageDto( query.VersionId ?? 42, [ 0x89, 0x50, 0x4E, 0x47 ], "image/png" ) ) );
		public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default ) => _inner.OpenVersionContentStreamAsync( query, ct );
		public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default ) => _inner.GetResumableDownloadAsync( ct );
	}

	private sealed class ProgressFakeWorkflowService : IPdmWorkflowService
	{
		private readonly FakeWorkflowService _inner = new();
		public IReadOnlyList<string> InvokedOperations => _inner.InvokedOperations;
		public IPdmOperationLock OperationLock => _inner.OperationLock;
		public bool HasActiveCommit => _inner.HasActiveCommit;
		public Task<PdmResult<SessionStatusDto>> SignInAsync( SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.SignInAsync( command, progress, ct );
		public Task<PdmResult> SignOutAsync( CancellationToken ct = default ) => _inner.SignOutAsync( ct );
		public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync( PlanGetLatestRequest request, CancellationToken ct = default ) => _inner.PlanGetLatestAsync( request, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync( ExecuteGetLatestCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteGetLatestAsync( command, progress, pause, ct );
		public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync( PlanCheckoutRequest request, CancellationToken ct = default ) => _inner.PlanCheckoutAsync( request, ct );
		public Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync( ExecuteCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			progress?.Report( new PdmProgressEvent( "op1", "pdm.execute_checkout", PdmProgressKind.ItemProcessed, "Checking out", 1, 2, 0, 0, 0, "Checking out 1/2", DateTimeOffset.UtcNow ) );
			return _inner.ExecuteCheckoutAsync( command, progress, pause, ct );
		}
		public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync( PlanUnCheckoutRequest request, CancellationToken ct = default ) => _inner.PlanUnCheckoutAsync( request, ct );
		public Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync( ExecuteUnCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteUnCheckoutAsync( command, progress, ct );
		public Task<PdmResult<CommitPlanDto>> PlanCommitAsync( PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.PlanCommitAsync( request, progress, ct );
		public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync( ExecuteCommitCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteCommitAsync( command, progress, pause, ct );
		public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync( PlanLogicalDeleteRequest request, CancellationToken ct = default ) => _inner.PlanLogicalDeleteAsync( request, ct );
		public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync( ExecuteLogicalDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteLogicalDeleteAsync( command, progress, ct );
		public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync( PlanRestoreRequest request, CancellationToken ct = default ) => _inner.PlanRestoreDeletedAsync( request, ct );
		public Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync( ExecuteRestoreCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteRestoreDeletedAsync( command, progress, ct );
		public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync( PlanPermanentDeleteRequest request, CancellationToken ct = default ) => _inner.PlanPermanentDeleteAsync( request, ct );
		public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync( ExecutePermanentDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecutePermanentDeleteAsync( command, progress, ct );
		public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync( PlanVersionDownloadRequest request, CancellationToken ct = default ) => _inner.PlanVersionDownloadAsync( request, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync( ExecuteDownloadVersionsCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteDownloadVersionsAsync( command, progress, pause, ct );
		public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync( UploadPreviewImageCommand command, CancellationToken ct = default ) => _inner.UploadPreviewImageAsync( command, ct );
		public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync( PlanLocalDeleteRequest request, CancellationToken ct = default ) => _inner.PlanLocalDeleteAsync( request, ct );
		public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync( ExecuteLocalDeleteCommand command, CancellationToken ct = default ) => _inner.ExecuteLocalDeleteAsync( command, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync( IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteResumeDownloadAsync( progress, pause, ct );
		public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default ) => _inner.ClearResumableDownloadAsync( ct );
		public bool PrepareForShutdown() => _inner.PrepareForShutdown();
		public Task WaitActiveCommitCleanupAsync( TimeSpan timeout ) => _inner.WaitActiveCommitCleanupAsync( timeout );
	}
}