using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

namespace HackPDM.Adapters.Common;

/// <summary>
/// Enforces <see cref="PdmExecutionPolicy.AllowDestructive"/> parity on conditional destructive
/// command flags uniformly across all protocol adapters.
/// </summary>
public static class PdmPolicyCommandGuard
{
	public static PdmResult Validate( PdmExecutionPolicy effectivePolicy, ExecuteGetLatestCommand command )
	{
		ArgumentNullException.ThrowIfNull( effectivePolicy );
		ArgumentNullException.ThrowIfNull( command );

		if( !effectivePolicy.AllowDestructive && command.OverwriteLocalModified )
		{
			return PdmResult.Failure(
				PdmErrorCode.PolicyDenied,
				"Overwriting locally modified files is denied under non-destructive policy." );
		}

		return PdmResult.Success();
	}

	public static PdmResult Validate( PdmExecutionPolicy effectivePolicy, ExecuteUnCheckoutCommand command )
	{
		ArgumentNullException.ThrowIfNull( effectivePolicy );
		ArgumentNullException.ThrowIfNull( command );

		if( !effectivePolicy.AllowDestructive && command.RevertLocalChanges )
		{
			return PdmResult.Failure(
				PdmErrorCode.PolicyDenied,
				"Reverting local uncommitted changes is denied under non-destructive policy." );
		}

		if( !effectivePolicy.AllowDestructive && command.ForceOtherMachine )
		{
			return PdmResult.Failure(
				PdmErrorCode.PolicyDenied,
				"Force-releasing a checkout held on another machine is denied under non-destructive policy." );
		}

		return PdmResult.Success();
	}

	public static PdmResult Validate( PdmExecutionPolicy effectivePolicy, ExecuteLogicalDeleteCommand command )
	{
		ArgumentNullException.ThrowIfNull( effectivePolicy );
		ArgumentNullException.ThrowIfNull( command );

		if( !effectivePolicy.AllowDestructive && command.DeleteUnmodifiedLocalFiles )
		{
			return PdmResult.Failure(
				PdmErrorCode.PolicyDenied,
				"Deleting unmodified local files during logical delete is denied under non-destructive policy." );
		}

		return PdmResult.Success();
	}

	public static PdmResult Validate( PdmExecutionPolicy effectivePolicy, ExecuteDownloadVersionsCommand command )
	{
		ArgumentNullException.ThrowIfNull( effectivePolicy );
		ArgumentNullException.ThrowIfNull( command );

		if( !effectivePolicy.AllowDestructive && command.ConflictResolution == FileConflictResolution.Overwrite )
		{
			return PdmResult.Failure(
				PdmErrorCode.PolicyDenied,
				"FileConflictResolution.Overwrite is denied under non-destructive policy; use Skip or Fail." );
		}

		return PdmResult.Success();
	}
}
