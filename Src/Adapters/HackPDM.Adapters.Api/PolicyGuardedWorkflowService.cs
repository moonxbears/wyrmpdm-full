using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;

namespace WyrmPDM.Sdk;

/// <summary>
/// Wraps Core's sealed <see cref="IPdmWorkflowService"/> and enforces <see cref="IPdmPolicyGate"/>
/// and <see cref="PdmExecutionPolicy"/> narrowing invariants on every workflow call.
/// </summary>
public sealed class PolicyGuardedWorkflowService : IWyrmWorkflowClient
{
	private static readonly OperationDescriptor ResumeDownloadFallbackDescriptor = new(
		"pdm.execute_resume_download",
		"transfer",
		"Resume Interrupted Download",
		"Resumes a saved interrupted download.",
		OperationKind.Mutation,
		PdmOperationCapabilities.RequiresAuth | PdmOperationCapabilities.RequiresWorkspaceLock | PdmOperationCapabilities.SupportsProgress | PdmOperationCapabilities.SupportsPause | PdmOperationCapabilities.OpenWorld,
		[] );

	private static readonly OperationDescriptor ClearResumableFallbackDescriptor = new(
		"pdm.clear_resumable_download",
		"transfer",
		"Clear Resumable Download",
		"Clears stored download resume state.",
		OperationKind.Mutation,
		PdmOperationCapabilities.Idempotent | PdmOperationCapabilities.RequiresWorkspaceLock,
		[] );

	private readonly IPdmWorkflowService _inner;
	private readonly IPdmSessionContext _session;
	private readonly IPdmPolicyGate _policyGate;
	private readonly IOperationCatalog _catalog;

	public PolicyGuardedWorkflowService(
		IPdmWorkflowService inner,
		IPdmSessionContext session,
		IPdmPolicyGate policyGate,
		IOperationCatalog catalog,
		PdmCallContext? callContext = null )
	{
		ArgumentNullException.ThrowIfNull( inner );
		ArgumentNullException.ThrowIfNull( session );
		ArgumentNullException.ThrowIfNull( policyGate );
		ArgumentNullException.ThrowIfNull( catalog );

		_inner = inner;
		_session = session;
		_policyGate = policyGate;
		_catalog = catalog;
		CallContext = callContext ?? AdapterCallContextFactory.Create( "sdk", Environment.UserName );
	}

	public IPdmOperationLock OperationLock => _inner.OperationLock;
	public bool HasActiveCommit => _inner.HasActiveCommit;
	public PdmCallContext CallContext { get; }

	public IWyrmWorkflowClient WithNarrowedPolicy( PdmExecutionPolicy narrowedPolicy )
	{
		ArgumentNullException.ThrowIfNull( narrowedPolicy );
		PdmExecutionPolicy combined = AdapterCallContextFactory.NarrowPolicy(
			CallContext.NarrowedPolicy ?? _session.Policy,
			narrowedPolicy );
		PdmCallContext nextContext = CallContext with { NarrowedPolicy = combined };
		return new PolicyGuardedWorkflowService( _inner, _session, _policyGate, _catalog, nextContext );
	}

	public Task<PdmResult<SessionStatusDto>> SignInAsync(
		SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		=> GuardedAsync( "pdm.sign_in", null, () => _inner.SignInAsync( command, progress, ct ) );

	public Task<PdmResult> SignOutAsync( CancellationToken ct = default )
		=> GuardedVoidAsync( "pdm.sign_out", () => _inner.SignOutAsync( ct ) );

	public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync(
		PlanGetLatestRequest request, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_get_latest", null, () => _inner.PlanGetLatestAsync( request, ct ) );

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync(
		ExecuteGetLatestCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_get_latest", command.ExpectedPlanDigest,
			effective => PdmPolicyCommandGuard.Validate( effective, command ),
			() => _inner.ExecuteGetLatestAsync( command, progress, pause, ct ) );
	}

	public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync(
		PlanCheckoutRequest request, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_checkout", null, () => _inner.PlanCheckoutAsync( request, ct ) );

	public Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync(
		ExecuteCheckoutCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_checkout", command.ExpectedPlanDigest,
			() => _inner.ExecuteCheckoutAsync( command, progress, pause, ct ) );
	}

	public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync(
		PlanUnCheckoutRequest request, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_uncheckout", null, () => _inner.PlanUnCheckoutAsync( request, ct ) );

	public Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync(
		ExecuteUnCheckoutCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_uncheckout", command.ExpectedPlanDigest,
			effective => PdmPolicyCommandGuard.Validate( effective, command ),
			() => _inner.ExecuteUnCheckoutAsync( command, progress, ct ) );
	}

	public Task<PdmResult<CommitPlanDto>> PlanCommitAsync(
		PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_commit", null, () => _inner.PlanCommitAsync( request, progress, ct ) );

	public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync(
		ExecuteCommitCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_commit", command.ExpectedPlanDigest,
			() => _inner.ExecuteCommitAsync( command, progress, pause, ct ) );
	}

	public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync(
		PlanLogicalDeleteRequest request, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_logical_delete", null, () => _inner.PlanLogicalDeleteAsync( request, ct ) );

	public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync(
		ExecuteLogicalDeleteCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_logical_delete", command.ExpectedPlanDigest,
			effective => PdmPolicyCommandGuard.Validate( effective, command ),
			() => _inner.ExecuteLogicalDeleteAsync( command, progress, ct ) );
	}

	public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync(
		PlanRestoreRequest request, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_restore_deleted", null, () => _inner.PlanRestoreDeletedAsync( request, ct ) );

	public Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync(
		ExecuteRestoreCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_restore_deleted", command.ExpectedPlanDigest,
			() => _inner.ExecuteRestoreDeletedAsync( command, progress, ct ) );
	}

	public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync(
		PlanPermanentDeleteRequest request, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_permanent_delete", null, () => _inner.PlanPermanentDeleteAsync( request, ct ) );

	public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync(
		ExecutePermanentDeleteCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_permanent_delete", command.ExpectedPlanDigest,
			() => _inner.ExecutePermanentDeleteAsync( command, progress, ct ) );
	}

	public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync(
		PlanVersionDownloadRequest request, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_version_download", null, () => _inner.PlanVersionDownloadAsync( request, ct ) );

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync(
		ExecuteDownloadVersionsCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_download_versions", command.ExpectedPlanDigest,
			effective => PdmPolicyCommandGuard.Validate( effective, command ),
			() => _inner.ExecuteDownloadVersionsAsync( command, progress, pause, ct ) );
	}

	public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync(
		UploadPreviewImageCommand command, CancellationToken ct = default )
		=> GuardedAsync( "pdm.upload_preview", null, () => _inner.UploadPreviewImageAsync( command, ct ) );

	public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync(
		PlanLocalDeleteRequest request, CancellationToken ct = default )
		=> GuardedAsync( "pdm.plan_local_delete", null, () => _inner.PlanLocalDeleteAsync( request, ct ) );

	public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync(
		ExecuteLocalDeleteCommand command, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return GuardedAsync( "pdm.execute_local_delete", command.ExpectedPlanDigest,
			() => _inner.ExecuteLocalDeleteAsync( command, ct ) );
	}

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync(
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
		=> GuardedAsync( "pdm.execute_resume_download", null,
			() => _inner.ExecuteResumeDownloadAsync( progress, pause, ct ) );

	public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default )
		=> GuardedVoidAsync( "pdm.clear_resumable_download", () => _inner.ClearResumableDownloadAsync( ct ) );

	public bool PrepareForShutdown() => _inner.PrepareForShutdown();

	public Task WaitActiveCommitCleanupAsync( TimeSpan timeout ) => _inner.WaitActiveCommitCleanupAsync( timeout );

	private PdmResult AuthorizeCore(
		string operationName,
		string? expectedPlanDigest,
		Func<PdmExecutionPolicy, PdmResult>? commandGuard = null )
	{
		OperationDescriptor descriptor = ResolveDescriptor( operationName );
		PdmResult auth = _policyGate.Authorize( descriptor, CallContext, _session );
		if( !auth.IsSuccess )
			return auth;

		PdmExecutionPolicy effective = AdapterCallContextFactory.NarrowPolicy( _session.Policy, CallContext.NarrowedPolicy );
		if( effective.RequirePlanConfirmationToken
			&& descriptor.Capabilities.HasFlag( PdmOperationCapabilities.RequiresPlanDigest )
			&& string.IsNullOrWhiteSpace( expectedPlanDigest ) )
		{
			return PdmResult.Failure(
				PdmErrorCode.PreconditionFailed,
				$"Operation '{operationName}' requires ExpectedPlanDigest under the active execution policy." );
		}

		if( commandGuard is not null )
		{
			PdmResult guard = commandGuard( effective );
			if( !guard.IsSuccess )
				return guard;
		}

		return PdmResult.Success();
	}

	private OperationDescriptor ResolveDescriptor( string operationName )
	{
		if( _catalog.TryGet( operationName, out OperationDescriptor descriptor ) )
			return descriptor;

		return operationName switch
		{
			"pdm.execute_resume_download" => ResumeDownloadFallbackDescriptor,
			"pdm.clear_resumable_download" => ClearResumableFallbackDescriptor,
			_ => throw new InvalidOperationException( $"Operation '{operationName}' is not registered in IOperationCatalog." ),
		};
	}

	private Task<PdmResult<T>> GuardedAsync<T>(
		string operationName,
		string? expectedPlanDigest,
		Func<Task<PdmResult<T>>> execute )
		=> GuardedAsync( operationName, expectedPlanDigest, commandGuard: null, execute );

	private Task<PdmResult<T>> GuardedAsync<T>(
		string operationName,
		string? expectedPlanDigest,
		Func<PdmExecutionPolicy, PdmResult>? commandGuard,
		Func<Task<PdmResult<T>>> execute )
	{
		PdmResult auth = AuthorizeCore( operationName, expectedPlanDigest, commandGuard );
		return auth.IsSuccess
			? execute()
			: Task.FromResult( PdmResult<T>.Failure( auth.Error! ) );
	}

	private Task<PdmResult> GuardedVoidAsync(
		string operationName,
		Func<Task<PdmResult>> execute )
	{
		PdmResult auth = AuthorizeCore( operationName, null );
		return auth.IsSuccess
			? execute()
			: Task.FromResult( PdmResult.Failure( auth.Error! ) );
	}
}
