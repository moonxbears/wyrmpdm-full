namespace HackPDM.Adapters.Tests.Common;

public sealed class PdmErrorCatalogTests
{
	[Fact]
	public void EveryPdmErrorCode_HasCompleteDeterministicMapping()
	{
		PdmErrorCode[] allCodes = Enum.GetValues<PdmErrorCode>();
		Assert.Equal( 17, allCodes.Length );

		HashSet<string> problemTypes = new( StringComparer.Ordinal );
		HashSet<string> graphQlCodes = new( StringComparer.Ordinal );
		HashSet<string> mcpCodes = new( StringComparer.Ordinal );
		HashSet<string> grpcReasons = new( StringComparer.Ordinal );

		foreach( PdmErrorCode code in allCodes )
		{
			PdmErrorMapping mapping = PdmErrorCatalog.GetMapping( code );
			Assert.Equal( code, mapping.Code );
			Assert.True( mapping.HttpStatusCode is >= 200 and < 600 );
			Assert.True( Uri.TryCreate( mapping.ProblemTypeUri, UriKind.Absolute, out Uri? uri ) && uri.Scheme == Uri.UriSchemeHttps );
			Assert.False( string.IsNullOrWhiteSpace( mapping.Title ) );
			Assert.False( string.IsNullOrWhiteSpace( mapping.GrpcStatusName ) );
			Assert.False( string.IsNullOrWhiteSpace( mapping.GrpcErrorReason ) );
			Assert.StartsWith( "PDM_", mapping.GraphQlCode, StringComparison.Ordinal );
			Assert.False( string.IsNullOrWhiteSpace( mapping.McpCode ) );

			Assert.True( problemTypes.Add( mapping.ProblemTypeUri ), $"Duplicate ProblemTypeUri for {code}" );
			Assert.True( graphQlCodes.Add( mapping.GraphQlCode ), $"Duplicate GraphQlCode for {code}" );
			Assert.True( mcpCodes.Add( mapping.McpCode ), $"Duplicate McpCode for {code}" );
			Assert.True( grpcReasons.Add( mapping.GrpcErrorReason ), $"Duplicate GrpcErrorReason for {code}" );
		}
	}

	[Theory]
	[InlineData( PdmErrorCode.InvalidInput, 400, 3, "InvalidArgument", "PDM_INVALID_INPUT", "invalid_input", false )]
	[InlineData( PdmErrorCode.ValidationFailed, 422, 9, "FailedPrecondition", "PDM_VALIDATION_FAILED", "validation_failed", false )]
	[InlineData( PdmErrorCode.Unauthenticated, 401, 16, "Unauthenticated", "PDM_UNAUTHENTICATED", "unauthenticated", false )]
	[InlineData( PdmErrorCode.Forbidden, 403, 7, "PermissionDenied", "PDM_FORBIDDEN", "forbidden", false )]
	[InlineData( PdmErrorCode.PolicyDenied, 403, 7, "PermissionDenied", "PDM_POLICY_DENIED", "policy_denied", false )]
	[InlineData( PdmErrorCode.NotFound, 404, 5, "NotFound", "PDM_NOT_FOUND", "not_found", false )]
	[InlineData( PdmErrorCode.Conflict, 409, 10, "Aborted", "PDM_CONFLICT", "conflict", false )]
	[InlineData( PdmErrorCode.OperationInProgress, 409, 10, "Aborted", "PDM_OPERATION_IN_PROGRESS", "operation_in_progress", true )]
	[InlineData( PdmErrorCode.PreconditionFailed, 412, 9, "FailedPrecondition", "PDM_PRECONDITION_FAILED", "precondition_failed", false )]
	[InlineData( PdmErrorCode.PartialFailure, 207, 10, "Aborted", "PDM_PARTIAL_FAILURE", "partial_failure", false )]
	[InlineData( PdmErrorCode.Cancelled, 499, 1, "Cancelled", "PDM_CANCELLED", "cancelled", false )]
	[InlineData( PdmErrorCode.Timeout, 504, 4, "DeadlineExceeded", "PDM_TIMEOUT", "timeout", true )]
	[InlineData( PdmErrorCode.UpstreamUnavailable, 503, 14, "Unavailable", "PDM_UPSTREAM_UNAVAILABLE", "upstream_unavailable", true )]
	[InlineData( PdmErrorCode.UpstreamError, 502, 2, "Unknown", "PDM_UPSTREAM_ERROR", "upstream_error", false )]
	[InlineData( PdmErrorCode.IoError, 423, 9, "FailedPrecondition", "PDM_IO_ERROR", "io_error", false )]
	[InlineData( PdmErrorCode.InternalError, 500, 13, "Internal", "PDM_INTERNAL_ERROR", "internal_error", false )]
	public void CanonicalErrorTable_MatchesFiveTargetSpec(
		PdmErrorCode code,
		int expectedHttp,
		int expectedGrpcCode,
		string expectedGrpcName,
		string expectedGraphQl,
		string expectedMcp,
		bool expectedRetryable )
	{
		PdmErrorMapping mapping = PdmErrorCatalog.GetMapping( code );
		Assert.Equal( expectedHttp, mapping.HttpStatusCode );
		Assert.Equal( expectedGrpcCode, mapping.GrpcStatusCode );
		Assert.Equal( expectedGrpcName, mapping.GrpcStatusName );
		Assert.Equal( expectedGraphQl, mapping.GraphQlCode );
		Assert.Equal( expectedMcp, mapping.McpCode );
		Assert.Equal( expectedRetryable, mapping.DefaultRetryable );
		Assert.Equal( expectedRetryable, PdmErrorCatalog.IsRetryable( new PdmError( code, "msg" ) ) );
	}

	[Fact]
	public void IsRetryable_And_SanitizeMessage_HonorErrorDetailsAndSanitizeInternal()
	{
		PdmError explicitRetryable = new( PdmErrorCode.UpstreamError, "try again", IsRetryable: true );
		Assert.True( PdmErrorCatalog.IsRetryable( explicitRetryable ) );

		PdmError internalErr = new( PdmErrorCode.InternalError, "NullReferenceException at C:\\secret\\stack" );
		string sanitized = PdmErrorCatalog.SanitizeMessage( internalErr );
		Assert.DoesNotContain( "secret", sanitized, StringComparison.OrdinalIgnoreCase );
		Assert.Equal( "An internal PDM error occurred.", sanitized );

		PdmError domainErr = new( PdmErrorCode.Conflict, "Entry checked out by alice" );
		Assert.Equal( "Entry checked out by alice", PdmErrorCatalog.SanitizeMessage( domainErr ) );
	}
}
