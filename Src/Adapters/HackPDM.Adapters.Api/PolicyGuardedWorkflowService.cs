using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;

namespace WyrmPDM.Sdk;

/// <summary>
/// Wraps Core's sealed <see cref="IPdmWorkflowService"/>, enforcing Core's monotonic
/// <see cref="IPdmPolicyGate"/> (including command flags and plan confirmation tokens)
/// and pushing the per-call <see cref="PdmCallContext"/> onto <see cref="IPdmCallContextAccessor"/>.
/// </summary>
public sealed class PolicyGuardedWorkflowService : IWyrmWorkflowClient
{
	private readonly IPdmWorkflowService _inner;
	private readonly IPdmSessionContext _session;
	private readonly IPdmPolicyGate _policyGate;
	private readonly IOperationCatalog _catalog;
	private readonly IPdmCallContextAccessor? _callContextAccessor;

	public PolicyGuardedWorkflowService(
		IPdmWorkflowService inner,
		IPdmSessionContext session,
		IPdmPolicyGate policyGate,
		IOperationCatalog catalog,
		PdmCallContext? callContext = null,
		IPdmCallContextAccessor? callContextAccessor = null )
	{
		ArgumentNullException.ThrowIfNull( inner );
		ArgumentNullException.ThrowIfNull( session );
		ArgumentNullException.ThrowIfNull( policyGate );
		ArgumentNullException.ThrowIfNull( catalog );

		this._inner = inner;
		this._session = session;
		this._policyGate = policyGate;
		this._catalog = catalog;
		this._callContextAccessor = callContextAccessor;
		this.CallContext = callContext ?? AdapterCallContextFactory.Create( "sdk", Environment.UserName );
	}

	public IPdmOperationLock OperationLock => this._inner.OperationLock;
	public bool HasActiveCommit => this._inner.HasActiveCommit;
	public PdmCallContext CallContext { get; }

	public IWyrmWorkflowClient WithNarrowedPolicy( PdmExecutionPolicy narrowedPolicy )
	{
		ArgumentNullException.ThrowIfNull( narrowedPolicy );
		PdmExecutionPolicy combined = AdapterCallContextFactory.NarrowPolicy(
			this.CallContext.NarrowedPolicy ?? this._session.Policy,
			narrowedPolicy );
		PdmCallContext nextContext = this.CallContext with { NarrowedPolicy = combined };
		return new PolicyGuardedWorkflowService(
			this._inner,
			this._session,
			this._policyGate,
			this._catalog,
			nextContext,
			this._callContextAccessor );
	}

	public Task<PdmResult<SessionStatusDto>> SignInAsync(
		SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync( "pdm.sign_in", command, () => this._inner.SignInAsync( command, progress, ct ) );
	}

	public Task<PdmResult> SignOutAsync( CancellationToken ct = default )
	{
		return this.GuardedVoidAsync( "pdm.sign_out", () => this._inner.SignOutAsync( ct ) );
	}

	public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync(
		PlanGetLatestRequest request, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync( "pdm.plan_get_latest", request, () => this._inner.PlanGetLatestAsync( request, ct ) );
	}

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync(
		ExecuteGetLatestCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_get_latest",
			command,
			() => this._inner.ExecuteGetLatestAsync( command, progress, pause, ct ) );
	}

	public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync(
		PlanCheckoutRequest request, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync( "pdm.plan_checkout", request, () => this._inner.PlanCheckoutAsync( request, ct ) );
	}

	public Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync(
		ExecuteCheckoutCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_checkout",
			command,
			() => this._inner.ExecuteCheckoutAsync( command, progress, pause, ct ) );
	}

	public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync(
		PlanUnCheckoutRequest request, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync( "pdm.plan_uncheckout", request, () => this._inner.PlanUnCheckoutAsync( request, ct ) );
	}

	public Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync(
		ExecuteUnCheckoutCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_uncheckout",
			command,
			() => this._inner.ExecuteUnCheckoutAsync( command, progress, ct ) );
	}

	public Task<PdmResult<CommitPlanDto>> PlanCommitAsync(
		PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync( "pdm.plan_commit", request, () => this._inner.PlanCommitAsync( request, progress, ct ) );
	}

	public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync(
		ExecuteCommitCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_commit",
			command,
			() => this._inner.ExecuteCommitAsync( command, progress, pause, ct ) );
	}

	public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync(
		PlanLogicalDeleteRequest request, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync(
			"pdm.plan_logical_delete",
			request,
			() => this._inner.PlanLogicalDeleteAsync( request, ct ) );
	}

	public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync(
		ExecuteLogicalDeleteCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_logical_delete",
			command,
			() => this._inner.ExecuteLogicalDeleteAsync( command, progress, ct ) );
	}

	public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync(
		PlanRestoreRequest request, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync(
			"pdm.plan_restore_deleted",
			request,
			() => this._inner.PlanRestoreDeletedAsync( request, ct ) );
	}

	public Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync(
		ExecuteRestoreCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_restore_deleted",
			command,
			() => this._inner.ExecuteRestoreDeletedAsync( command, progress, ct ) );
	}

	public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync(
		PlanPermanentDeleteRequest request, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync(
			"pdm.plan_permanent_delete",
			request,
			() => this._inner.PlanPermanentDeleteAsync( request, ct ) );
	}

	public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync(
		ExecutePermanentDeleteCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_permanent_delete",
			command,
			() => this._inner.ExecutePermanentDeleteAsync( command, progress, ct ) );
	}

	public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync(
		PlanVersionDownloadRequest request, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync(
			"pdm.plan_version_download",
			request,
			() => this._inner.PlanVersionDownloadAsync( request, ct ) );
	}

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync(
		ExecuteDownloadVersionsCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_download_versions",
			command,
			() => this._inner.ExecuteDownloadVersionsAsync( command, progress, pause, ct ) );
	}

	public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync(
		UploadPreviewImageCommand command, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.upload_preview",
			command,
			() => this._inner.UploadPreviewImageAsync( command, ct ) );
	}

	public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync(
		PlanLocalDeleteRequest request, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( request );
		return this.GuardedAsync(
			"pdm.plan_local_delete",
			request,
			() => this._inner.PlanLocalDeleteAsync( request, ct ) );
	}

	public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync(
		ExecuteLocalDeleteCommand command, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( command );
		return this.GuardedAsync(
			"pdm.execute_local_delete",
			command,
			() => this._inner.ExecuteLocalDeleteAsync( command, ct ) );
	}

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync(
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default )
	{
		return this.GuardedAsync(
			"pdm.execute_resume_download",
			command: null,
			() => this._inner.ExecuteResumeDownloadAsync( progress, pause, ct ) );
	}

	public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default )
	{
		return this.GuardedVoidAsync( "pdm.clear_resumable_download", () => this._inner.ClearResumableDownloadAsync( ct ) );
	}

	public bool PrepareForShutdown()
	{
		return this._inner.PrepareForShutdown();
	}

	public Task WaitActiveCommitCleanupAsync( TimeSpan timeout )
	{
		return this._inner.WaitActiveCommitCleanupAsync( timeout );
	}

	private PdmResult AuthorizeCore( string operationName, object? command )
	{
		OperationDescriptor descriptor = this.ResolveDescriptor( operationName );
		return PdmPolicyCommandGuard.Authorize( this._policyGate, descriptor, this.CallContext, this._session, command );
	}

	private OperationDescriptor ResolveDescriptor( string operationName )
	{
		if( this._catalog.TryGet( operationName, out OperationDescriptor descriptor ) ) {
			return descriptor;
		}

		throw new InvalidOperationException( $"Operation '{operationName}' is not registered in IOperationCatalog." );
	}

	private Task<PdmResult<T>> GuardedAsync<T>(
		string operationName,
		object? command,
		Func<Task<PdmResult<T>>> execute )
	{
		PdmResult auth = this.AuthorizeCore( operationName, command );
		if( !auth.IsSuccess ) {
			return Task.FromResult( PdmResult<T>.Failure( auth.Error! ) );
		}

		return this.ExecuteWithCallContextAsync( execute );
	}

	private Task<PdmResult> GuardedVoidAsync(
		string operationName,
		Func<Task<PdmResult>> execute )
	{
		PdmResult auth = this.AuthorizeCore( operationName, command: null );
		if( !auth.IsSuccess ) {
			return Task.FromResult( PdmResult.Failure( auth.Error! ) );
		}

		return this.ExecuteWithCallContextAsync( execute );
	}

	private async Task<TResult> ExecuteWithCallContextAsync<TResult>( Func<Task<TResult>> execute )
	{
		using IDisposable? scope = this._callContextAccessor?.Push( this.CallContext );
		return await execute().ConfigureAwait( false );
	}
}