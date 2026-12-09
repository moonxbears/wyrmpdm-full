using System.Security.Cryptography;

using Google.Rpc;

using Grpc.Core;

using HackPDM.Adapters.Grpc;

namespace HackPDM.Adapters.Tests.Grpc;

public sealed class GrpcErrorMapperTests
{
	[Fact]
	public void EveryPdmErrorCode_MapsToExpectedGrpcStatusAndErrorInfo()
	{
		foreach( PdmErrorCode code in Enum.GetValues<PdmErrorCode>() )
		{
			PdmErrorMapping expected = PdmErrorCatalog.GetMapping( code );
			PdmError error = new(
				code,
				$"Message for {code}",
				Target: "entry:42",
				IsRetryable: expected.DefaultRetryable,
				Details: new Dictionary<string, string> { [ "custom" ] = "val" } );

			RpcException ex = GrpcErrorMapper.ToRpcException( error );
			Assert.Equal( (StatusCode)expected.GrpcStatusCode, ex.StatusCode );

			Assert.True( GrpcErrorMapper.TryExtractErrorInfo( ex, out ErrorInfo? info ) );
			Assert.NotNull( info );
			Assert.Equal( expected.GrpcErrorReason, info!.Reason );
			Assert.Equal( PdmErrorCatalog.ErrorDomain, info.Domain );
			Assert.Equal( code.ToString(), info.Metadata[ "code" ] );
			Assert.Equal( expected.DefaultRetryable ? "true" : "false", info.Metadata[ "retryable" ] );
			Assert.Equal( "entry:42", info.Metadata[ "target" ] );
			Assert.Equal( "val", info.Metadata[ "custom" ] );
			if( expected.RetryAfterSeconds is int retryAfter )
				Assert.Equal( retryAfter.ToString(), info.Metadata[ "retry_after_seconds" ] );
		}
	}

	[Fact]
	public void InternalError_SanitizesExceptionMessage()
	{
		PdmError err = new( PdmErrorCode.InternalError, "Secret stack trace C:\\users\\secret" );
		RpcException ex = GrpcErrorMapper.ToRpcException( err );

		Assert.Equal( StatusCode.Internal, ex.StatusCode );
		Assert.DoesNotContain( "secret", ex.Status.Detail, StringComparison.OrdinalIgnoreCase );
		Assert.Equal( "An internal PDM error occurred.", ex.Status.Detail );
	}

	[Fact]
	public void UnwrapOrThrow_ReturnsValueOnSuccess_AndThrowsRpcExceptionOnFailure()
	{
		PdmResult<string> ok = PdmResult<string>.Success( "hello" );
		Assert.Equal( "hello", GrpcErrorMapper.UnwrapOrThrow( ok ) );

		PdmResult<string> fail = PdmResult<string>.Failure( PdmErrorCode.Conflict, "Checked out by alice" );
		RpcException ex = Assert.Throws<RpcException>( () => GrpcErrorMapper.UnwrapOrThrow( fail ) );
		Assert.Equal( StatusCode.Aborted, ex.StatusCode );
		Assert.True( GrpcErrorMapper.TryExtractErrorInfo( ex, out ErrorInfo? info ) );
		Assert.Equal( "CONFLICT", info!.Reason );
	}

	internal static string ComputeSha1Hex( byte[] bytes )
		=> Convert.ToHexStringLower( SHA1.HashData( bytes ) );
}
