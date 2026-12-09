using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using HackPDM.Adapters.Common;
using HackPDM.Core.Contracts;
using ModelContextProtocol.Protocol;

namespace HackPDM.Adapters.Mcp;

public static class McpErrorMapper
{
	public static McpErrorPayload ToMcpError( PdmError? error, JsonElement? partialValue = null )
	{
		PdmErrorMapping mapping = PdmErrorCatalog.GetMapping( error );
		return new McpErrorPayload(
			Code: mapping.McpCode,
			PdmErrorCode: error?.Code ?? PdmErrorCode.InternalError,
			Message: PdmErrorCatalog.SanitizeMessage( error ),
			Target: error?.Target,
			IsRetryable: PdmErrorCatalog.IsRetryable( error ),
			Details: error?.Details,
			ItemErrors: error?.ItemErrors,
			PartialValue: partialValue );
	}

	public static CallToolResult ToErrorToolResult( PdmError? error, JsonElement? partialValue = null )
	{
		McpErrorPayload payload = ToMcpError( error, partialValue );
		string json = McpJsonSerialization.Serialize( payload );
		return new CallToolResult
		{
			IsError = true,
			Content = [ new TextContentBlock { Text = json } ],
		};
	}

	public static CallToolResult ToSuccessToolResult<T>( T value )
	{
		string json = McpJsonSerialization.Serialize( value );
		return new CallToolResult
		{
			IsError = false,
			Content = [ new TextContentBlock { Text = json } ],
		};
	}

	public static CallToolResult ToResultToolResult( PdmResult result )
	{
		if( !result.IsSuccess )
			return ToErrorToolResult( result.Error );

		string json = McpJsonSerialization.Serialize( result );
		return new CallToolResult
		{
			IsError = false,
			Content = [ new TextContentBlock { Text = json } ],
		};
	}

	public static CallToolResult ToResultToolResult<T>( PdmResult<T> result )
	{
		if( result.IsSuccess )
			return ToSuccessToolResult( result.Value! );

		JsonElement? partialValue = null;
		if( result.Error?.Code == PdmErrorCode.PartialFailure && result.Value is not null )
			partialValue = McpJsonSerialization.SerializeToElement( result.Value );

		return ToErrorToolResult( result.Error, partialValue );
	}
}
