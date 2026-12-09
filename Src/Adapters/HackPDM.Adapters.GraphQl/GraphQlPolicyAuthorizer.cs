using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

using Microsoft.AspNetCore.Http;

namespace HackPDM.Adapters.GraphQl;

public sealed class GraphQlPolicyAuthorizer(
	IPdmSessionContext session,
	IPdmPolicyGate policyGate,
	CompositeOperationCatalog catalog,
	IHttpContextAccessor? httpContextAccessor = null )
{
	public const string CallerHeader = "x-pdm-caller";
	public const string CallIdHeader = "x-pdm-call-id";
	public const string ScopesHeader = "x-pdm-scopes";
	public const string ReadOnlyHeader = "x-pdm-read-only";
	public const string NoDestructiveHeader = "x-pdm-no-destructive";
	public const string RequirePlanDigestHeader = "x-pdm-require-plan-digest";
	public const string DenyOperationsHeader = "x-pdm-deny";

	private readonly IPdmSessionContext _session = session ?? throw new ArgumentNullException( nameof( session ) );
	private readonly IPdmPolicyGate _policyGate = policyGate ?? throw new ArgumentNullException( nameof( policyGate ) );
	private readonly CompositeOperationCatalog _catalog = catalog ?? throw new ArgumentNullException( nameof( catalog ) );
	private readonly IHttpContextAccessor? _httpContextAccessor = httpContextAccessor;

	public PdmCallContext BuildCallContext( PdmExecutionPolicy? overrideNarrowing = null )
	{
		HttpContext? http = _httpContextAccessor?.HttpContext;
		if( http is null )
		{
			return AdapterCallContextFactory.Create(
				transport: "graphql",
				callerPrincipal: "graphql-client",
				narrowedPolicy: overrideNarrowing );
		}

		IHeaderDictionary headers = http.Request.Headers;
		string? caller = GetHeader( headers, CallerHeader ) ?? http.User?.Identity?.Name;
		string? callId = GetHeader( headers, CallIdHeader ) ?? http.TraceIdentifier;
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

		PdmCallContext fromHeaders = AdapterCallContextFactory.CreateFromScopes(
			transport: "graphql",
			callerPrincipal: caller,
			scopes: scopes,
			readOnly: readOnly,
			allowDestructive: allowDestructive,
			requirePlanConfirmationToken: requirePlanDigest,
			deniedOperations: denied,
			callId: callId );

		if( overrideNarrowing is null )
			return fromHeaders;

		return fromHeaders with
		{
			NarrowedPolicy = AdapterCallContextFactory.NarrowPolicy(
				fromHeaders.NarrowedPolicy ?? PdmExecutionPolicy.DesktopDefault,
				overrideNarrowing ),
		};
	}

	public PdmResult Authorize(
		string operationName,
		string? expectedPlanDigest = null,
		PdmExecutionPolicy? overrideNarrowing = null,
		Func<PdmExecutionPolicy, PdmResult>? commandGuard = null )
	{
		if( !_catalog.TryGet( operationName, out OperationDescriptor descriptor ) )
			throw new InvalidOperationException( $"Operation '{operationName}' is not registered in CompositeOperationCatalog." );

		PdmCallContext callContext = BuildCallContext( overrideNarrowing );
		PdmResult auth = _policyGate.Authorize( descriptor, callContext, _session );
		if( !auth.IsSuccess )
			return auth;

		PdmExecutionPolicy effective = AdapterCallContextFactory.NarrowPolicy( _session.Policy, callContext.NarrowedPolicy );
		if( effective.RequirePlanConfirmationToken
			&& descriptor.Capabilities.HasFlag( PdmOperationCapabilities.RequiresPlanDigest )
			&& string.IsNullOrWhiteSpace( expectedPlanDigest ) )
		{
			return PdmResult.Failure(
				PdmErrorCode.PreconditionFailed,
				$"Operation '{operationName}' requires expectedPlanDigest under the active execution policy." );
		}

		if( commandGuard is not null )
		{
			PdmResult guard = commandGuard( effective );
			if( !guard.IsSuccess )
				return guard;
		}

		return PdmResult.Success();
	}

	public static bool ShouldThrowTopLevelError( PdmError error )
		=> error.Code is PdmErrorCode.Unauthenticated
			or PdmErrorCode.Timeout
			or PdmErrorCode.UpstreamUnavailable
			or PdmErrorCode.UpstreamError
			or PdmErrorCode.InternalError
			or PdmErrorCode.Cancelled;

	private static string? GetHeader( IHeaderDictionary headers, string key )
		=> headers.TryGetValue( key, out Microsoft.Extensions.Primitives.StringValues values )
			? values.ToString()
			: null;

	private static bool ParseBoolHeader( IHeaderDictionary headers, string key )
		=> bool.TryParse( GetHeader( headers, key ), out bool value ) && value;
}
