using System.Security.Claims;

using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace HackPDM.Adapters.Rest;

public sealed record PdmOperationMetadata( string OperationName );

public sealed record PdmWorkflowRouteMetadata( bool IsPlan );

/// <summary>
/// Endpoint filter enforcing <see cref="IPdmPolicyGate"/> with per-request <see cref="PdmCallContext"/>
/// policy narrowing and translating denials/failures into RFC 9457 <c>ProblemDetails</c>.
/// </summary>
public sealed class PdmPolicyEndpointFilter : IEndpointFilter
{
	public static readonly OperationDescriptor ReadVersionContentDescriptor = new(
		Name: "pdm.read_version_content",
		Category: "transfer",
		Title: "Stream Version Content",
		Description: "Streams raw binary content for a stored hp.version.",
		Kind: OperationKind.Query,
		Capabilities: PdmOperationCapabilities.ReadOnly
			| PdmOperationCapabilities.Idempotent
			| PdmOperationCapabilities.RequiresAuth
			| PdmOperationCapabilities.OpenWorld,
		Parameters: [ new( "versionId", "integer", "Target hp.version ID", Required: true, Minimum: 1 ) ] );

	public static readonly OperationDescriptor ResumeDownloadFallbackDescriptor = new(
		Name: "pdm.execute_resume_download",
		Category: "transfer",
		Title: "Resume Interrupted Download",
		Description: "Resumes a saved interrupted download.",
		Kind: OperationKind.Mutation,
		Capabilities: PdmOperationCapabilities.RequiresAuth
			| PdmOperationCapabilities.RequiresWorkspaceLock
			| PdmOperationCapabilities.SupportsProgress
			| PdmOperationCapabilities.SupportsPause
			| PdmOperationCapabilities.OpenWorld,
		Parameters: [] );

	public ValueTask<object?> InvokeAsync( EndpointFilterInvocationContext context, EndpointFilterDelegate next )
	{
		HttpContext httpContext = context.HttpContext;
		Endpoint? endpoint = httpContext.GetEndpoint();

		string? operationName = endpoint?.Metadata.GetMetadata<PdmOperationMetadata>()?.OperationName;
		if( operationName is null && endpoint?.Metadata.GetMetadata<PdmWorkflowRouteMetadata>() is { } wfMeta )
		{
			string? opSlug = httpContext.GetRouteValue( "op" )?.ToString();
			operationName = wfMeta.IsPlan
				? RestWorkflowDispatcher.ResolvePlanOperationName( opSlug )
				: RestWorkflowDispatcher.ResolveExecuteOperationName( opSlug );

			if( operationName is null )
			{
				return ValueTask.FromResult<object?>( PdmHttpResultMapper.ToProblemResult(
					new PdmError( PdmErrorCode.NotFound, $"Unknown workflow operation '{opSlug}'." ),
					httpContext ) );
			}
		}

		PdmCallContext callContext = BuildCallContext( httpContext );
		httpContext.Items[ typeof( PdmCallContext ) ] = callContext;

		if( string.IsNullOrWhiteSpace( operationName ) )
			return next( context );

		CompositeOperationCatalog catalog = httpContext.RequestServices.GetRequiredService<CompositeOperationCatalog>();
		IPdmPolicyGate policyGate = httpContext.RequestServices.GetRequiredService<IPdmPolicyGate>();
		IPdmSessionContext session = httpContext.RequestServices.GetRequiredService<IPdmSessionContext>();

		OperationDescriptor descriptor = ResolveDescriptor( catalog, operationName );
		PdmResult auth = policyGate.Authorize( descriptor, callContext, session );
		if( !auth.IsSuccess )
			return ValueTask.FromResult<object?>( PdmHttpResultMapper.ToProblemResult( auth.Error, httpContext ) );

		return next( context );
	}

	public static PdmCallContext GetOrCreateCallContext( HttpContext httpContext )
	{
		if( httpContext.Items.TryGetValue( typeof( PdmCallContext ), out object? existing ) && existing is PdmCallContext ctx )
			return ctx;
		PdmCallContext created = BuildCallContext( httpContext );
		httpContext.Items[ typeof( PdmCallContext ) ] = created;
		return created;
	}

	public static OperationDescriptor ResolveDescriptor( CompositeOperationCatalog catalog, string operationName )
	{
		if( catalog.TryGet( operationName, out OperationDescriptor descriptor ) )
			return descriptor;

		return operationName switch
		{
			"pdm.read_version_content" => ReadVersionContentDescriptor,
			"pdm.execute_resume_download" => ResumeDownloadFallbackDescriptor,
			_ => throw new InvalidOperationException( $"Operation '{operationName}' is not registered in CompositeOperationCatalog." ),
		};
	}

	private static PdmCallContext BuildCallContext( HttpContext httpContext )
	{
		string? principal = httpContext.User.Identity?.Name;
		if( string.IsNullOrWhiteSpace( principal ) )
			principal = httpContext.Request.Headers[ "X-Caller-Principal" ].FirstOrDefault();

		List<string> scopes = [];
		foreach( Claim claim in httpContext.User.Claims )
		{
			if( string.Equals( claim.Type, "scope", StringComparison.OrdinalIgnoreCase )
				|| string.Equals( claim.Type, "scp", StringComparison.OrdinalIgnoreCase ) )
			{
				foreach( string part in claim.Value.Split( ' ', StringSplitOptions.RemoveEmptyEntries ) )
					scopes.Add( part );
			}
		}

		foreach( string? headerVal in httpContext.Request.Headers[ "X-Pdm-Scope" ] )
		{
			if( string.IsNullOrWhiteSpace( headerVal ) )
				continue;
			foreach( string part in headerVal.Split( [ ' ', ',' ], StringSplitOptions.RemoveEmptyEntries ) )
				scopes.Add( part );
		}

		return AdapterCallContextFactory.CreateFromScopes(
			transport: "rest",
			callerPrincipal: principal,
			scopes: scopes );
	}
}
