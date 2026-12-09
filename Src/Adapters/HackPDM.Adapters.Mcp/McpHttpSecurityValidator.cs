using System.Security.Cryptography;
using System.Text;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace HackPDM.Adapters.Mcp;

public sealed record McpHttpSecurityOptions(
	string? ExpectedBearerToken,
	IReadOnlyList<string>? AllowedOrigins = null,
	bool AllowLoopbackOrigins = true );

public sealed record McpSecurityValidationResult(
	bool IsAllowed,
	int StatusCode,
	string? FailureReason = null )
{
	public static McpSecurityValidationResult Ok { get; } = new( true, StatusCodes.Status200OK );
}

/// <summary>
/// Validates Streamable HTTP MCP requests against DNS rebinding (<c>Origin</c> header validation)
/// and constant-time bearer token authentication (<see cref="CryptographicOperations.FixedTimeEquals"/>).
/// </summary>
public static class McpHttpSecurityValidator
{
	public static McpSecurityValidationResult ValidateRequest(
		string? originHeader,
		string? authorizationHeader,
		McpHttpSecurityOptions options )
	{
		ArgumentNullException.ThrowIfNull( options );

		if( !IsOriginAllowed( originHeader, options ) )
		{
			return new McpSecurityValidationResult(
				false,
				StatusCodes.Status403Forbidden,
				"Origin header rejected by MCP DNS-rebinding policy." );
		}

		if( !string.IsNullOrEmpty( options.ExpectedBearerToken )
			&& !IsBearerTokenValid( authorizationHeader, options.ExpectedBearerToken ) )
		{
			return new McpSecurityValidationResult(
				false,
				StatusCodes.Status401Unauthorized,
				"Missing or invalid bearer token." );
		}

		return McpSecurityValidationResult.Ok;
	}

	public static bool IsOriginAllowed( string? originHeader, McpHttpSecurityOptions options )
	{
		if( string.IsNullOrWhiteSpace( originHeader ) )
			return true;

		if( !Uri.TryCreate( originHeader.Trim(), UriKind.Absolute, out Uri? originUri ) )
			return false;

		if( !string.Equals( originUri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase )
			&& !string.Equals( originUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase ) )
		{
			return false;
		}

		if( !string.IsNullOrEmpty( originUri.UserInfo ) || !string.IsNullOrEmpty( originUri.Query ) || !string.IsNullOrEmpty( originUri.Fragment ) )
			return false;

		if( originUri.AbsolutePath.Length > 1 )
			return false;

		string normalizedOrigin = $"{originUri.Scheme.ToLowerInvariant()}://{originUri.Authority.ToLowerInvariant()}";
		if( options.AllowedOrigins is not null )
		{
			foreach( string allowed in options.AllowedOrigins )
			{
				if( Uri.TryCreate( allowed?.Trim(), UriKind.Absolute, out Uri? allowedUri ) )
				{
					string normalizedAllowed = $"{allowedUri.Scheme.ToLowerInvariant()}://{allowedUri.Authority.ToLowerInvariant()}";
					if( string.Equals( normalizedOrigin, normalizedAllowed, StringComparison.Ordinal ) )
						return true;
				}
			}
		}

		return options.AllowLoopbackOrigins && originUri.IsLoopback;
	}

	public static bool IsBearerTokenValid( string? authorizationHeader, string expectedToken )
	{
		if( string.IsNullOrWhiteSpace( authorizationHeader ) || string.IsNullOrEmpty( expectedToken ) )
			return false;

		const string BearerPrefix = "Bearer ";
		string trimmed = authorizationHeader.Trim();
		if( !trimmed.StartsWith( BearerPrefix, StringComparison.OrdinalIgnoreCase ) )
			return false;

		string presentedToken = trimmed[ BearerPrefix.Length.. ].Trim();
		if( presentedToken.Length == 0 )
			return false;

		byte[] expectedHash = SHA256.HashData( Encoding.UTF8.GetBytes( expectedToken ) );
		byte[] actualHash = SHA256.HashData( Encoding.UTF8.GetBytes( presentedToken ) );
		return CryptographicOperations.FixedTimeEquals( expectedHash, actualHash );
	}
}

public static class McpHttpSecurityMiddlewareExtensions
{
	public static IApplicationBuilder UseMcpHttpSecurity(
		this IApplicationBuilder app,
		McpHttpSecurityOptions options )
	{
		ArgumentNullException.ThrowIfNull( app );
		ArgumentNullException.ThrowIfNull( options );

		return app.Use( async ( context, next ) =>
		{
			string? origin = context.Request.Headers.Origin.ToString();
			string? auth = context.Request.Headers.Authorization.ToString();
			McpSecurityValidationResult check = McpHttpSecurityValidator.ValidateRequest( origin, auth, options );
			if( !check.IsAllowed )
			{
				context.Response.StatusCode = check.StatusCode;
				if( check.StatusCode == StatusCodes.Status401Unauthorized )
					context.Response.Headers.WWWAuthenticate = "Bearer realm=\"wyrmpdm-mcp\"";
				context.Response.ContentType = "application/json; charset=utf-8";
				await System.Text.Json.JsonSerializer.SerializeAsync(
					context.Response.Body,
					new McpErrorPayload(
						Code: check.StatusCode == StatusCodes.Status401Unauthorized ? "unauthenticated" : "forbidden",
						PdmErrorCode: check.StatusCode == StatusCodes.Status401Unauthorized
							? Core.Contracts.PdmErrorCode.Unauthenticated
							: Core.Contracts.PdmErrorCode.Forbidden,
						Message: check.FailureReason ?? "Request denied." ),
					McpJsonContext.Default.McpErrorPayload,
					context.RequestAborted ).ConfigureAwait( false );
				return;
			}

			await next().ConfigureAwait( false );
		} );
	}
}
