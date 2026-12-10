using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Services;

namespace HackPDM.Adapters.Common;

/// <summary>
/// Uniform adapter authorization facade delegating directly to Core's <see cref="IPdmPolicyGate"/>
/// and <see cref="CoreSafetyPolicyEvaluator"/> so Desktop and all Adapters enforce the exact same
/// monotonic policy engine with zero duplicated flag logic.
/// </summary>
public static class PdmPolicyCommandGuard
{
	private static readonly OperationDescriptor s_flagValidationDescriptor = new(
		Name: "pdm.validate_command_flags",
		Category: "policy",
		Title: "Validate Command Flags",
		Description: "Delegates command-level destructive flag validation to CoreSafetyPolicyEvaluator.",
		Kind: OperationKind.Mutation,
		Capabilities: PdmOperationCapabilities.None,
		Parameters: [] );

	private static readonly PdmCallContext s_flagValidationCall = new(
		CallId: "policy-flag-check",
		CallerPrincipal: "policy-guard",
		Transport: "adapter" );

	/// <summary>
	/// Authorizes <paramref name="operation"/> and optional <paramref name="command"/> payload
	/// through Core's composable monotonic <see cref="IPdmPolicyGate"/>.
	/// </summary>
	public static PdmResult Authorize(
		IPdmPolicyGate policyGate,
		OperationDescriptor operation,
		PdmCallContext callContext,
		IPdmSessionContext session,
		object? command = null )
	{
		ArgumentNullException.ThrowIfNull( policyGate );
		ArgumentNullException.ThrowIfNull( operation );
		ArgumentNullException.ThrowIfNull( callContext );
		ArgumentNullException.ThrowIfNull( session );

		return policyGate.Authorize( operation, callContext, session, command );
	}

	public static PdmResult Validate( PdmExecutionPolicy effectivePolicy, ExecuteGetLatestCommand command )
	{
		return EvaluateCommandFlags( effectivePolicy, command );
	}

	public static PdmResult Validate( PdmExecutionPolicy effectivePolicy, ExecuteUnCheckoutCommand command )
	{
		return EvaluateCommandFlags( effectivePolicy, command );
	}

	public static PdmResult Validate( PdmExecutionPolicy effectivePolicy, ExecuteLogicalDeleteCommand command )
	{
		return EvaluateCommandFlags( effectivePolicy, command );
	}

	public static PdmResult Validate( PdmExecutionPolicy effectivePolicy, ExecuteDownloadVersionsCommand command )
	{
		return EvaluateCommandFlags( effectivePolicy, command );
	}

	private static PdmResult EvaluateCommandFlags( PdmExecutionPolicy effectivePolicy, object command )
	{
		ArgumentNullException.ThrowIfNull( effectivePolicy );
		ArgumentNullException.ThrowIfNull( command );

		PdmExecutionPolicy flagPolicy = new(
			ReadOnly: false,
			AllowDestructive: effectivePolicy.AllowDestructive,
			RequirePlanConfirmationToken: false );
		FlagValidationSessionContext session = new( flagPolicy );
		return CoreSafetyPolicyEvaluator.Instance.Evaluate(
			s_flagValidationDescriptor,
			s_flagValidationCall,
			session,
			command );
	}

	private sealed class FlagValidationSessionContext( PdmExecutionPolicy policy ) : IPdmSessionContext
	{
		private static readonly PdmSessionSnapshot s_snapshot = new(
			SessionId: "policy-flag-check",
			AccountKey: string.Empty,
			OdooUrl: null,
			Database: null,
			Username: null,
			UserId: 1,
			NodeId: null,
			NodeName: null,
			RootDirectoryId: null,
			VaultRootPath: string.Empty,
			TempRootPath: string.Empty,
			IsAuthenticated: true,
			VersionMismatchMessage: null,
			PersistDownloadResume: false );

		public PdmSessionSnapshot Current => s_snapshot;
		public IPdmOperationLock OperationLock => IPdmOperationLock.NoOp;
		public PdmExecutionPolicy Policy => policy;
		public event Action<PdmSessionSnapshot>? Changed { add { } remove { } }
	}
}