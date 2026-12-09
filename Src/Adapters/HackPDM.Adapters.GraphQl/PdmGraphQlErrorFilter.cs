using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

using HotChocolate;

namespace HackPDM.Adapters.GraphQl;

public sealed class PdmGraphQlException( PdmError error )
	: Exception( PdmErrorCatalog.SanitizeMessage( error ) )
{
	public PdmError Error { get; } = error ?? throw new ArgumentNullException( nameof( error ) );
}

/// <summary>
/// Translates <see cref="PdmGraphQlException"/> and <see cref="PdmOperationInProgressException"/>
/// into GraphQL errors carrying canonical <c>extensions.code = "PDM_..."</c> and retry metadata
/// via <see cref="PdmErrorCatalog"/>.
/// </summary>
public sealed class PdmGraphQlErrorFilter : IErrorFilter
{
	public IError OnError( IError error )
	{
		ArgumentNullException.ThrowIfNull( error );

		PdmError? pdmError = error.Exception switch
		{
			PdmGraphQlException gqlEx => gqlEx.Error,
			PdmOperationInProgressException busyEx => new PdmError(
				PdmErrorCode.OperationInProgress,
				busyEx.Message,
				IsRetryable: true ),
			OperationCanceledException => new PdmError(
				PdmErrorCode.Cancelled,
				"Operation cancelled." ),
			_ => null,
		};

		if( pdmError is null )
			return error;

		PdmErrorMapping mapping = PdmErrorCatalog.GetMapping( pdmError );
		string sanitizedMessage = PdmErrorCatalog.SanitizeMessage( pdmError );
		bool retryable = PdmErrorCatalog.IsRetryable( pdmError );

		IErrorBuilder builder = ErrorBuilder.FromError( error )
			.SetMessage( sanitizedMessage )
			.SetCode( mapping.GraphQlCode )
			.SetExtension( "code", mapping.GraphQlCode )
			.SetExtension( "pdmErrorCode", pdmError.Code.ToString() )
			.SetExtension( "retryable", retryable );

		if( !string.IsNullOrWhiteSpace( pdmError.Target ) )
			builder.SetExtension( "target", pdmError.Target );

		if( mapping.RetryAfterSeconds is int retryAfter )
			builder.SetExtension( "retryAfterSeconds", retryAfter );

		return builder.Build();
	}
}
