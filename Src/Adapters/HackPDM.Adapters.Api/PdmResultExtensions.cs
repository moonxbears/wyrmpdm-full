using HackPDM.Core.Contracts;

namespace WyrmPDM.Sdk;

/// <summary>Exception thrown by <see cref="PdmResultExtensions"/> when a <see cref="PdmResult"/> fails.</summary>
public sealed class PdmOperationException : Exception
{
	public PdmError Error { get; }
	public PdmErrorCode Code => Error.Code;
	public bool IsRetryable => Error.IsRetryable;
	public string? Target => Error.Target;
	public IReadOnlyList<PdmItemError>? ItemErrors => Error.ItemErrors;

	public PdmOperationException( PdmError error )
		: base( ValidateError( error ).Message )
	{
		Error = error;
	}

	public PdmOperationException( PdmError error, Exception? innerException )
		: base( ValidateError( error ).Message, innerException )
	{
		Error = error;
	}

	private static PdmError ValidateError( PdmError error )
	{
		ArgumentNullException.ThrowIfNull( error );
		return error;
	}
}

/// <summary>Ergonomic unwrapping extensions for callers preferring exceptions over <see cref="PdmResult{T}"/>.</summary>
public static class PdmResultExtensions
{
	public static T GetValueOrThrow<T>( this PdmResult<T> result )
		=> result.IsSuccess
			? result.Value!
			: throw new PdmOperationException( result.Error ?? new PdmError( PdmErrorCode.InternalError, "PDM operation failed without error details." ) );

	public static void ThrowIfFailed( this PdmResult result )
	{
		if( !result.IsSuccess )
			throw new PdmOperationException( result.Error ?? new PdmError( PdmErrorCode.InternalError, "PDM operation failed without error details." ) );
	}
}
