using System.Globalization;

using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Google.Rpc;

using Grpc.Core;

using HackPDM.Adapters.Common;
using HackPDM.Core.Contracts;

using GrpcStatus = Grpc.Core.Status;
using GrpcStatusCode = Grpc.Core.StatusCode;
using RpcStatus = Google.Rpc.Status;

namespace HackPDM.Adapters.Grpc;

/// <summary>
/// Translates <see cref="PdmError"/> and <see cref="PdmResult{T}"/> deterministically into
/// <see cref="RpcException"/> carrying <see cref="ErrorInfo"/> metadata via <see cref="PdmErrorCatalog"/>.
/// </summary>
public static class GrpcErrorMapper
{
	public const string StatusDetailsHeader = "grpc-status-details-bin";
	public const string ErrorInfoHeader = "google.rpc.errorinfo-bin";

	public static RpcException ToRpcException( PdmError? error )
	{
		PdmError normalized = error ?? new PdmError( PdmErrorCode.InternalError, "An internal PDM error occurred." );
		PdmErrorMapping mapping = PdmErrorCatalog.GetMapping( normalized );
		GrpcStatusCode statusCode = System.Enum.IsDefined( typeof( GrpcStatusCode ), mapping.GrpcStatusCode )
			? (GrpcStatusCode)mapping.GrpcStatusCode
			: GrpcStatusCode.Internal;
		string detail = PdmErrorCatalog.SanitizeMessage( normalized );

		ErrorInfo errorInfo = new()
		{
			Reason = mapping.GrpcErrorReason,
			Domain = PdmErrorCatalog.ErrorDomain,
		};
		errorInfo.Metadata[ "code" ] = normalized.Code.ToString();
		errorInfo.Metadata[ "retryable" ] = PdmErrorCatalog.IsRetryable( normalized ) ? "true" : "false";

		if( !string.IsNullOrWhiteSpace( normalized.Target ) )
			errorInfo.Metadata[ "target" ] = normalized.Target;
		if( mapping.RetryAfterSeconds is int retryAfter )
			errorInfo.Metadata[ "retry_after_seconds" ] = retryAfter.ToString( CultureInfo.InvariantCulture );
		if( normalized.Details is not null )
		{
			foreach( ( string key, string value ) in normalized.Details )
			{
				if( !string.IsNullOrWhiteSpace( key ) && value is not null )
					errorInfo.Metadata[ key ] = value;
			}
		}

		RpcStatus rpcStatus = new()
		{
			Code = mapping.GrpcStatusCode,
			Message = detail,
		};
		rpcStatus.Details.Add( Any.Pack( errorInfo ) );

		Metadata trailers = new()
		{
			{ StatusDetailsHeader, rpcStatus.ToByteArray() },
			{ ErrorInfoHeader, errorInfo.ToByteArray() },
		};

		return new RpcException( new GrpcStatus( statusCode, detail ), trailers );
	}

	public static T UnwrapOrThrow<T>( PdmResult<T> result )
	{
		if( result.IsSuccess && result.Value is not null )
			return result.Value;

		throw ToRpcException( result.Error ?? new PdmError( PdmErrorCode.InternalError, "Operation failed without a result payload." ) );
	}

	public static bool TryExtractErrorInfo( RpcException exception, out ErrorInfo? errorInfo )
	{
		ArgumentNullException.ThrowIfNull( exception );

		Metadata.Entry? detailsEntry = exception.Trailers.Get( StatusDetailsHeader );
		if( detailsEntry is { IsBinary: true } )
		{
			try
			{
				RpcStatus status = RpcStatus.Parser.ParseFrom( detailsEntry.ValueBytes );
				foreach( Any detail in status.Details )
				{
					if( detail.Is( ErrorInfo.Descriptor ) )
					{
						errorInfo = detail.Unpack<ErrorInfo>();
						return true;
					}
				}
			}
			catch( InvalidProtocolBufferException )
			{
			}
		}

		Metadata.Entry? rawEntry = exception.Trailers.Get( ErrorInfoHeader );
		if( rawEntry is { IsBinary: true } )
		{
			try
			{
				errorInfo = ErrorInfo.Parser.ParseFrom( rawEntry.ValueBytes );
				return true;
			}
			catch( InvalidProtocolBufferException )
			{
			}
		}

		errorInfo = null;
		return false;
	}
}
