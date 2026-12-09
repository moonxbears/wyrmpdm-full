using System.Collections.Frozen;

using Grpc.Core;
using Grpc.Core.Interceptors;

using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

namespace HackPDM.Adapters.Grpc;

/// <summary>
/// Server interceptor resolving the target <see cref="OperationDescriptor"/> from gRPC method paths,
/// building a narrowed <see cref="PdmCallContext"/>, and enforcing <see cref="IPdmPolicyGate"/>
/// before any service handler executes.
/// </summary>
public sealed class PdmPolicyInterceptor(
	IPdmSessionContext session,
	IPdmPolicyGate policyGate,
	CompositeOperationCatalog catalog ) : Interceptor
{
	public const string CallerHeader = "x-pdm-caller";
	public const string CallIdHeader = "x-pdm-call-id";
	public const string ScopesHeader = "x-pdm-scopes";
	public const string ReadOnlyHeader = "x-pdm-read-only";
	public const string NoDestructiveHeader = "x-pdm-no-destructive";
	public const string RequirePlanDigestHeader = "x-pdm-require-plan-digest";
	public const string DenyOperationsHeader = "x-pdm-deny";

	internal static readonly object CallContextStateKey = new();
	internal static readonly object DescriptorStateKey = new();

	private static readonly OperationDescriptor DownloadContentFallback = new(
		"pdm.download_version_content",
		"transfer",
		"Download Version Content",
		"Streams version binary content chunks.",
		OperationKind.Query,
		PdmOperationCapabilities.ReadOnly | PdmOperationCapabilities.Idempotent | PdmOperationCapabilities.RequiresAuth | PdmOperationCapabilities.OpenWorld,
		[ new( "versionId", "integer", "Target hp.version ID", Required: true, Minimum: 1 ) ] );

	private static readonly OperationDescriptor SubscribeEventsFallback = new(
		"pdm.subscribe_events",
		"events",
		"Subscribe Events",
		"Streams workspace and operation domain events.",
		OperationKind.Query,
		PdmOperationCapabilities.ReadOnly | PdmOperationCapabilities.Idempotent,
		[] );

	private static readonly OperationDescriptor ResumeDownloadFallback = new(
		"pdm.execute_resume_download",
		"transfer",
		"Resume Interrupted Download",
		"Resumes a saved interrupted download.",
		OperationKind.Mutation,
		PdmOperationCapabilities.RequiresAuth | PdmOperationCapabilities.RequiresWorkspaceLock | PdmOperationCapabilities.SupportsProgress | PdmOperationCapabilities.SupportsPause | PdmOperationCapabilities.OpenWorld,
		[] );

	private static readonly FrozenDictionary<string, string> MethodToOperationMap =
		new Dictionary<string, string>( StringComparer.Ordinal )
		{
			// PdmQueryService
			[ "/wyrmpdm.v1.PdmQueryService/GetSessionStatus" ] = "pdm.session_status",
			[ "/wyrmpdm.v1.PdmQueryService/GetDirectoryTree" ] = "pdm.directory_tree",
			[ "/wyrmpdm.v1.PdmQueryService/ListEntries" ] = "pdm.list_entries",
			[ "/wyrmpdm.v1.PdmQueryService/SearchEntries" ] = "pdm.search_entries",
			[ "/wyrmpdm.v1.PdmQueryService/GetEntryDetailsBatch" ] = "pdm.entry_details",
			[ "/wyrmpdm.v1.PdmQueryService/DownloadVersionContent" ] = "pdm.download_version_content",

			// PdmWorkflowService Plans
			[ "/wyrmpdm.v1.PdmWorkflowService/PlanGetLatest" ] = "pdm.plan_get_latest",
			[ "/wyrmpdm.v1.PdmWorkflowService/PlanCheckout" ] = "pdm.plan_checkout",
			[ "/wyrmpdm.v1.PdmWorkflowService/PlanUnCheckout" ] = "pdm.plan_uncheckout",
			[ "/wyrmpdm.v1.PdmWorkflowService/PlanCommit" ] = "pdm.plan_commit",
			[ "/wyrmpdm.v1.PdmWorkflowService/PlanLogicalDelete" ] = "pdm.plan_logical_delete",
			[ "/wyrmpdm.v1.PdmWorkflowService/PlanRestoreDeleted" ] = "pdm.plan_restore_deleted",
			[ "/wyrmpdm.v1.PdmWorkflowService/PlanPermanentDelete" ] = "pdm.plan_permanent_delete",
			[ "/wyrmpdm.v1.PdmWorkflowService/PlanVersionDownload" ] = "pdm.plan_version_download",

			// PdmWorkflowService Executes & Upload
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecuteGetLatest" ] = "pdm.execute_get_latest",
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecuteCheckout" ] = "pdm.execute_checkout",
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecuteUnCheckout" ] = "pdm.execute_uncheckout",
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecuteCommit" ] = "pdm.execute_commit",
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecuteLogicalDelete" ] = "pdm.execute_logical_delete",
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecuteRestoreDeleted" ] = "pdm.execute_restore_deleted",
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecutePermanentDelete" ] = "pdm.execute_permanent_delete",
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecuteDownloadVersions" ] = "pdm.execute_download_versions",
			[ "/wyrmpdm.v1.PdmWorkflowService/ExecuteResumeDownload" ] = "pdm.execute_resume_download",
			[ "/wyrmpdm.v1.PdmWorkflowService/UploadPreviewImage" ] = "pdm.upload_preview",

			// PdmEventService
			[ "/wyrmpdm.v1.PdmEventService/SubscribeEvents" ] = "pdm.subscribe_events",

			// PdmGraphService (Full-only read projection)
			[ "/wyrmpdm.v1.PdmGraphService/GetDependencyGraph" ] = "pdm.dependency_graph",
		}.ToFrozenDictionary( StringComparer.Ordinal );

	private readonly IPdmSessionContext _session = session ?? throw new ArgumentNullException( nameof( session ) );
	private readonly IPdmPolicyGate _policyGate = policyGate ?? throw new ArgumentNullException( nameof( policyGate ) );
	private readonly CompositeOperationCatalog _catalog = catalog ?? throw new ArgumentNullException( nameof( catalog ) );

	public override Task<TResponse> UnaryServerHandler<TRequest, TResponse>(
		TRequest request,
		ServerCallContext context,
		UnaryServerMethod<TRequest, TResponse> continuation )
	{
		AuthorizeCall( context );
		return continuation( request, context );
	}

	public override Task ServerStreamingServerHandler<TRequest, TResponse>(
		TRequest request,
		IServerStreamWriter<TResponse> responseStream,
		ServerCallContext context,
		ServerStreamingServerMethod<TRequest, TResponse> continuation )
	{
		AuthorizeCall( context );
		return continuation( request, responseStream, context );
	}

	public override Task<TResponse> ClientStreamingServerHandler<TRequest, TResponse>(
		IAsyncStreamReader<TRequest> requestStream,
		ServerCallContext context,
		ClientStreamingServerMethod<TRequest, TResponse> continuation )
	{
		AuthorizeCall( context );
		return continuation( requestStream, context );
	}

	public override Task DuplexStreamingServerHandler<TRequest, TResponse>(
		IAsyncStreamReader<TRequest> requestStream,
		IServerStreamWriter<TResponse> responseStream,
		ServerCallContext context,
		DuplexStreamingServerMethod<TRequest, TResponse> continuation )
	{
		AuthorizeCall( context );
		return continuation( requestStream, responseStream, context );
	}

	public void AuthorizeCall( ServerCallContext context )
	{
		ArgumentNullException.ThrowIfNull( context );

		if( !TryResolveDescriptor( context.Method, out OperationDescriptor descriptor ) )
		{
			if( context.Method.StartsWith( "/wyrmpdm.v1.", StringComparison.Ordinal ) )
			{
				throw GrpcErrorMapper.ToRpcException( new PdmError(
					PdmErrorCode.PolicyDenied,
					$"gRPC method '{context.Method}' is not registered in the WyrmPDM operation catalog." ) );
			}
			return;
		}

		PdmCallContext callContext = BuildCallContext( context );
		PdmResult auth = _policyGate.Authorize( descriptor, callContext, _session );
		if( !auth.IsSuccess )
			throw GrpcErrorMapper.ToRpcException( auth.Error );

		context.UserState[ CallContextStateKey ] = callContext;
		context.UserState[ DescriptorStateKey ] = descriptor;
	}

	public static PdmCallContext BuildCallContext( ServerCallContext context )
	{
		Metadata headers = context.RequestHeaders;
		string? caller = GetHeader( headers, CallerHeader )
			?? context.AuthContext?.PeerIdentity?.FirstOrDefault()?.Value;
		string? callId = GetHeader( headers, CallIdHeader );
		string? rawScopes = GetHeader( headers, ScopesHeader );
		bool readOnly = ParseBoolHeader( headers, ReadOnlyHeader );
		bool allowDestructive = !ParseBoolHeader( headers, NoDestructiveHeader );
		bool requirePlanDigest = ParseBoolHeader( headers, RequirePlanDigestHeader );
		string? rawDenied = GetHeader( headers, DenyOperationsHeader );

		IEnumerable<string>? scopes = string.IsNullOrWhiteSpace( rawScopes )
			? null
			: rawScopes.Split( [ ' ', ',' ], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );

		IEnumerable<string>? denied = string.IsNullOrWhiteSpace( rawDenied )
			? null
			: rawDenied.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries );

		return AdapterCallContextFactory.CreateFromScopes(
			transport: "grpc",
			callerPrincipal: caller,
			scopes: scopes,
			readOnly: readOnly,
			allowDestructive: allowDestructive,
			requirePlanConfirmationToken: requirePlanDigest,
			deniedOperations: denied,
			callId: callId );
	}

	public static PdmExecutionPolicy GetEffectivePolicy( ServerCallContext context, IPdmSessionContext session )
	{
		PdmCallContext callContext = context.UserState.TryGetValue( CallContextStateKey, out object? existing )
			&& existing is PdmCallContext cc
			? cc
			: BuildCallContext( context );
		return AdapterCallContextFactory.NarrowPolicy( session.Policy, callContext.NarrowedPolicy );
	}

	public static void EnsurePlanDigestIfRequired(
		ServerCallContext context,
		IPdmSessionContext session,
		CompositeOperationCatalog catalog,
		string operationName,
		string? expectedPlanDigest )
	{
		PdmCallContext callContext = context.UserState.TryGetValue( CallContextStateKey, out object? existing )
			&& existing is PdmCallContext cc
			? cc
			: BuildCallContext( context );

		OperationDescriptor? descriptor = context.UserState.TryGetValue( DescriptorStateKey, out object? descObj )
			&& descObj is OperationDescriptor d
			? d
			: catalog.TryGet( operationName, out OperationDescriptor found ) ? found : null;

		if( descriptor is null )
			return;

		PdmExecutionPolicy effective = AdapterCallContextFactory.NarrowPolicy( session.Policy, callContext.NarrowedPolicy );
		if( effective.RequirePlanConfirmationToken
			&& descriptor.Capabilities.HasFlag( PdmOperationCapabilities.RequiresPlanDigest )
			&& string.IsNullOrWhiteSpace( expectedPlanDigest ) )
		{
			throw GrpcErrorMapper.ToRpcException( new PdmError(
				PdmErrorCode.PreconditionFailed,
				$"Operation '{operationName}' requires expected_plan_digest under the active execution policy." ) );
		}
	}

	private bool TryResolveDescriptor( string method, out OperationDescriptor descriptor )
	{
		if( !MethodToOperationMap.TryGetValue( method, out string? operationName ) )
		{
			descriptor = null!;
			return false;
		}

		if( _catalog.TryGet( operationName, out descriptor ) )
			return true;

		descriptor = operationName switch
		{
			"pdm.download_version_content" => DownloadContentFallback,
			"pdm.subscribe_events" => SubscribeEventsFallback,
			"pdm.execute_resume_download" => ResumeDownloadFallback,
			_ => null!,
		};
		return descriptor is not null;
	}

	private static string? GetHeader( Metadata headers, string name )
	{
		foreach( Metadata.Entry entry in headers )
		{
			if( !entry.IsBinary && string.Equals( entry.Key, name, StringComparison.OrdinalIgnoreCase ) )
				return entry.Value;
		}
		return null;
	}

	private static bool ParseBoolHeader( Metadata headers, string name )
	{
		string? value = GetHeader( headers, name );
		return bool.TryParse( value, out bool parsed ) && parsed;
	}
}
