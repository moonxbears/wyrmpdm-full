using System.Globalization;
using System.Text.Json;

using HackPDM.Adapters.Common;
using HackPDM.Core.Contracts;
using Microsoft.AspNetCore.Http;

namespace HackPDM.Adapters.Rest;

public static class PdmHttpResultMapper
{
	public static IResult ToHttpResult( PdmResult result, HttpContext? httpContext = null )
		=> result.IsSuccess
			? TypedResults.Ok( result )
			: ToProblemResult( result.Error, httpContext );

	public static IResult ToHttpResult<T>( PdmResult<T> result, HttpContext? httpContext = null )
	{
		if( result.IsSuccess )
			return TypedResults.Ok( result.Value );

		if( result.Error?.Code == PdmErrorCode.PartialFailure
			&& result.Value is not null
			&& RestJsonSerialization.TrySerializeToElement( result.Value, out JsonElement partial ) )
		{
			return TypedResults.Json(
				new RestPartialFailureDto( partial, result.Error ),
				RestJsonContext.Default.RestPartialFailureDto,
				statusCode: StatusCodes.Status207MultiStatus );
		}

		return ToProblemResult( result.Error, httpContext );
	}

	public static IResult ToProblemResult( PdmError? error, HttpContext? httpContext = null )
	{
		PdmErrorMapping mapping = PdmErrorCatalog.GetMapping( error );

		if( httpContext is not null && mapping.RetryAfterSeconds is int retryAfter )
			httpContext.Response.Headers.RetryAfter = retryAfter.ToString( CultureInfo.InvariantCulture );

		Dictionary<string, object?> extensions = new( StringComparer.Ordinal )
		{
			[ "errorCode" ] = ( error?.Code ?? PdmErrorCode.InternalError ).ToString(),
			[ "retryable" ] = PdmErrorCatalog.IsRetryable( error ),
		};

		if( !string.IsNullOrWhiteSpace( error?.Target ) )
			extensions[ "target" ] = error.Target;
		if( error?.Details is { Count: > 0 } details )
			extensions[ "details" ] = details;
		if( error?.ItemErrors is { Count: > 0 } itemErrors )
			extensions[ "itemErrors" ] = itemErrors;

		return Results.Problem(
			detail: PdmErrorCatalog.SanitizeMessage( error ),
			statusCode: mapping.HttpStatusCode,
			title: mapping.Title,
			type: mapping.ProblemTypeUri,
			extensions: extensions );
	}
}
