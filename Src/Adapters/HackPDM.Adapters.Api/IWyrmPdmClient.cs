using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;
using HackPDM.Full.Graph;

namespace WyrmPDM.Sdk;

/// <summary>
/// Policy-enforcing workflow facade delegating all operations to Core's sealed <see cref="IPdmWorkflowService"/>.
/// </summary>
public interface IWyrmWorkflowClient
{
	IPdmOperationLock OperationLock { get; }
	bool HasActiveCommit { get; }
	PdmCallContext CallContext { get; }

	IWyrmWorkflowClient WithNarrowedPolicy( PdmExecutionPolicy narrowedPolicy );

	Task<PdmResult<SessionStatusDto>> SignInAsync(
		SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default );
	Task<PdmResult> SignOutAsync( CancellationToken ct = default );

	Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync(
		PlanGetLatestRequest request, CancellationToken ct = default );
	Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync(
		ExecuteGetLatestCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default );

	Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync(
		PlanCheckoutRequest request, CancellationToken ct = default );
	Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync(
		ExecuteCheckoutCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default );

	Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync(
		PlanUnCheckoutRequest request, CancellationToken ct = default );
	Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync(
		ExecuteUnCheckoutCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default );

	Task<PdmResult<CommitPlanDto>> PlanCommitAsync(
		PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default );
	Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync(
		ExecuteCommitCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default );

	Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync(
		PlanLogicalDeleteRequest request, CancellationToken ct = default );
	Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync(
		ExecuteLogicalDeleteCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default );

	Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync(
		PlanRestoreRequest request, CancellationToken ct = default );
	Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync(
		ExecuteRestoreCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default );

	Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync(
		PlanPermanentDeleteRequest request, CancellationToken ct = default );
	Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync(
		ExecutePermanentDeleteCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default );

	Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync(
		PlanVersionDownloadRequest request, CancellationToken ct = default );
	Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync(
		ExecuteDownloadVersionsCommand command,
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default );

	Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync(
		UploadPreviewImageCommand command, CancellationToken ct = default );

	Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync(
		PlanLocalDeleteRequest request, CancellationToken ct = default );
	Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync(
		ExecuteLocalDeleteCommand command, CancellationToken ct = default );

	Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync(
		IProgress<PdmProgressEvent>? progress = null,
		OperationPauseController? pause = null,
		CancellationToken ct = default );
	Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default );

	bool PrepareForShutdown();
	Task WaitActiveCommitCleanupAsync( TimeSpan timeout );
}

/// <summary>Programmatic in-process .NET SDK surface for WyrmPDM Full.</summary>
public interface IWyrmPdmClient : IAsyncDisposable
{
	IPdmSessionContext Session { get; }
	IPdmReadClient Vault { get; }
	IWyrmWorkflowClient Workflows { get; }
	IDependencyGraphService Graph { get; }
	IPdmEventStream Events { get; }
	IOperationCatalog Catalog { get; }
}
