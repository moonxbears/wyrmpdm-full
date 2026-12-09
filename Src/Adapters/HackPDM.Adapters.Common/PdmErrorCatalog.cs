using System.Collections.Frozen;

using HackPDM.Core.Contracts;

namespace HackPDM.Adapters.Common;

public sealed record PdmErrorMapping(
	PdmErrorCode Code,
	int HttpStatusCode,
	string ProblemTypeUri,
	string Title,
	int GrpcStatusCode,
	string GrpcStatusName,
	string GrpcErrorReason,
	string GraphQlCode,
	string McpCode,
	bool DefaultRetryable = false,
	int? RetryAfterSeconds = null );

/// <summary>
/// Canonical 5-target error taxonomy lookup mapping <see cref="PdmErrorCode"/> deterministically across
/// HTTP/REST (RFC 9457), gRPC (StatusCode + ErrorInfo.reason), GraphQL extensions, MCP tools, and retry metadata.
/// </summary>
public static class PdmErrorCatalog
{
	public const string ErrorDomain = "wyrmpdm.dev";
	public const string ProblemBaseUri = "https://wyrmpdm.dev/errors/";

	private static readonly PdmErrorMapping FallbackInternal = new(
		PdmErrorCode.InternalError,
		500,
		$"{ProblemBaseUri}internal-error",
		"Internal Error",
		13,
		"Internal",
		"INTERNAL_ERROR",
		"PDM_INTERNAL_ERROR",
		"internal_error" );

	private static readonly PdmErrorMapping[] Definitions =
	[
		new( PdmErrorCode.None, 200, $"{ProblemBaseUri}none", "OK", 0, "OK", "NONE", "PDM_NONE", "none" ),
		new( PdmErrorCode.InvalidInput, 400, $"{ProblemBaseUri}invalid-input", "Invalid Input", 3, "InvalidArgument", "INVALID_INPUT", "PDM_INVALID_INPUT", "invalid_input" ),
		new( PdmErrorCode.ValidationFailed, 422, $"{ProblemBaseUri}validation-failed", "Validation Failed", 9, "FailedPrecondition", "VALIDATION_FAILED", "PDM_VALIDATION_FAILED", "validation_failed" ),
		new( PdmErrorCode.Unauthenticated, 401, $"{ProblemBaseUri}unauthenticated", "Unauthenticated", 16, "Unauthenticated", "UNAUTHENTICATED", "PDM_UNAUTHENTICATED", "unauthenticated" ),
		new( PdmErrorCode.Forbidden, 403, $"{ProblemBaseUri}forbidden", "Forbidden", 7, "PermissionDenied", "FORBIDDEN", "PDM_FORBIDDEN", "forbidden" ),
		new( PdmErrorCode.PolicyDenied, 403, $"{ProblemBaseUri}policy-denied", "Policy Denied", 7, "PermissionDenied", "POLICY_DENIED", "PDM_POLICY_DENIED", "policy_denied" ),
		new( PdmErrorCode.NotFound, 404, $"{ProblemBaseUri}not-found", "Not Found", 5, "NotFound", "NOT_FOUND", "PDM_NOT_FOUND", "not_found" ),
		new( PdmErrorCode.Conflict, 409, $"{ProblemBaseUri}conflict", "Conflict", 10, "Aborted", "CONFLICT", "PDM_CONFLICT", "conflict" ),
		new( PdmErrorCode.OperationInProgress, 409, $"{ProblemBaseUri}operation-in-progress", "Operation In Progress", 10, "Aborted", "OPERATION_IN_PROGRESS", "PDM_OPERATION_IN_PROGRESS", "operation_in_progress", DefaultRetryable: true, RetryAfterSeconds: 2 ),
		new( PdmErrorCode.PreconditionFailed, 412, $"{ProblemBaseUri}precondition-failed", "Precondition Failed", 9, "FailedPrecondition", "PRECONDITION_FAILED", "PDM_PRECONDITION_FAILED", "precondition_failed" ),
		new( PdmErrorCode.PartialFailure, 207, $"{ProblemBaseUri}partial-failure", "Partial Failure", 10, "Aborted", "PARTIAL_FAILURE", "PDM_PARTIAL_FAILURE", "partial_failure" ),
		new( PdmErrorCode.Cancelled, 499, $"{ProblemBaseUri}cancelled", "Operation Cancelled", 1, "Cancelled", "CANCELLED", "PDM_CANCELLED", "cancelled" ),
		new( PdmErrorCode.Timeout, 504, $"{ProblemBaseUri}timeout", "Operation Timeout", 4, "DeadlineExceeded", "TIMEOUT", "PDM_TIMEOUT", "timeout", DefaultRetryable: true ),
		new( PdmErrorCode.UpstreamUnavailable, 503, $"{ProblemBaseUri}upstream-unavailable", "Upstream Unavailable", 14, "Unavailable", "UPSTREAM_UNAVAILABLE", "PDM_UPSTREAM_UNAVAILABLE", "upstream_unavailable", DefaultRetryable: true, RetryAfterSeconds: 5 ),
		new( PdmErrorCode.UpstreamError, 502, $"{ProblemBaseUri}upstream-error", "Upstream Error", 2, "Unknown", "UPSTREAM_ERROR", "PDM_UPSTREAM_ERROR", "upstream_error" ),
		new( PdmErrorCode.IoError, 423, $"{ProblemBaseUri}io-error", "Workspace I/O Error", 9, "FailedPrecondition", "IO_ERROR", "PDM_IO_ERROR", "io_error" ),
		FallbackInternal,
	];

	public static IReadOnlyDictionary<PdmErrorCode, PdmErrorMapping> AllMappings { get; } =
		Definitions.ToFrozenDictionary( static d => d.Code );

	public static PdmErrorMapping GetMapping( PdmErrorCode code )
		=> AllMappings.TryGetValue( code, out PdmErrorMapping? mapping ) ? mapping : FallbackInternal;

	public static PdmErrorMapping GetMapping( PdmError? error )
		=> error is null ? FallbackInternal : GetMapping( error.Code );

	public static bool IsRetryable( PdmError? error )
		=> error is not null && ( error.IsRetryable || GetMapping( error.Code ).DefaultRetryable );

	public static string SanitizeMessage( PdmError? error )
	{
		if( error is null )
			return "An unknown PDM error occurred.";
		if( error.Code == PdmErrorCode.InternalError )
			return "An internal PDM error occurred.";
		return string.IsNullOrWhiteSpace( error.Message )
			? GetMapping( error.Code ).Title
			: error.Message;
	}
}
