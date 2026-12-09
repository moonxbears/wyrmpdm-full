using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;

using HotChocolate;

namespace HackPDM.Adapters.GraphQl;

public sealed class Mutation
{
	// --- Phase 1: Side-Effect-Free Plans ---

	public Task<GetLatestPlanPayload> PlanGetLatestAsync(
		PlanGetLatestInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		return ExecutePlanAsync(
			"pdm.plan_get_latest",
			authorizer,
			() => workflow.PlanGetLatestAsync(
				new PlanGetLatestRequest( input.DirectoryId, input.EntryIds, input.Recursive, input.OverwriteLocalModified ),
				ct ),
			static plan => new GetLatestPlanPayload( Plan: plan ),
			static err => new GetLatestPlanPayload( Error: err ) );
	}

	public Task<CheckoutPlanPayload> PlanCheckoutAsync(
		PlanCheckoutInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		return ExecutePlanAsync(
			"pdm.plan_checkout",
			authorizer,
			() => workflow.PlanCheckoutAsync(
				new PlanCheckoutRequest( input.EntryIds, input.DirectoryId, input.Recursive, input.IncludeDependencies ),
				ct ),
			static plan => new CheckoutPlanPayload( Plan: plan ),
			static err => new CheckoutPlanPayload( Error: err ) );
	}

	public Task<UnCheckoutPlanPayload> PlanUnCheckoutAsync(
		PlanUnCheckoutInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		return ExecutePlanAsync(
			"pdm.plan_uncheckout",
			authorizer,
			() => workflow.PlanUnCheckoutAsync(
				new PlanUnCheckoutRequest( input.EntryIds, input.IncludeDependencies, input.ForceOtherMachine ),
				ct ),
			static plan => new UnCheckoutPlanPayload( Plan: plan ),
			static err => new UnCheckoutPlanPayload( Error: err ) );
	}

	public Task<CommitPlanPayload> PlanCommitAsync(
		PlanCommitInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		return ExecutePlanAsync(
			"pdm.plan_commit",
			authorizer,
			() => workflow.PlanCommitAsync(
				new PlanCommitRequest( input.LocalPaths, input.EntryIds, input.DirectoryId, input.Recursive, input.Comment ),
				progress: null,
				ct ),
			static plan => new CommitPlanPayload( Plan: plan ),
			static err => new CommitPlanPayload( Error: err ) );
	}

	public Task<DeletePlanPayload> PlanLogicalDeleteAsync(
		PlanLogicalDeleteInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		return ExecutePlanAsync(
			"pdm.plan_logical_delete",
			authorizer,
			() => workflow.PlanLogicalDeleteAsync( new PlanLogicalDeleteRequest( input.EntryIds, input.DeleteUnmodifiedLocalFiles ), ct ),
			static plan => new DeletePlanPayload( Plan: plan ),
			static err => new DeletePlanPayload( Error: err ) );
	}

	public Task<RestorePlanPayload> PlanRestoreDeletedAsync(
		PlanRestoreInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		return ExecutePlanAsync(
			"pdm.plan_restore_deleted",
			authorizer,
			() => workflow.PlanRestoreDeletedAsync(
				new PlanRestoreRequest( input.EntryIds, input.DirectoryId, input.Recursive, input.DirectoryIds ),
				ct ),
			static plan => new RestorePlanPayload( Plan: plan ),
			static err => new RestorePlanPayload( Error: err ) );
	}

	public Task<PermanentDeletePlanPayload> PlanPermanentDeleteAsync(
		PlanPermanentDeleteInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		return ExecutePlanAsync(
			"pdm.plan_permanent_delete",
			authorizer,
			() => workflow.PlanPermanentDeleteAsync( new PlanPermanentDeleteRequest( input.EntryIds ), ct ),
			static plan => new PermanentDeletePlanPayload( Plan: plan ),
			static err => new PermanentDeletePlanPayload( Error: err ) );
	}

	public Task<VersionDownloadPlanPayload> PlanVersionDownloadAsync(
		PlanVersionDownloadInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		return ExecutePlanAsync(
			"pdm.plan_version_download",
			authorizer,
			() => workflow.PlanVersionDownloadAsync(
				new PlanVersionDownloadRequest( input.VersionIds, input.Target ),
				ct ),
			static plan => new VersionDownloadPlanPayload( Plan: plan ),
			static err => new VersionDownloadPlanPayload( Error: err ) );
	}

	// --- Phase 2: Enqueued Async Executions (Backed by OperationJobRegistry) ---

	public OperationHandlePayload ExecuteGetLatest(
		ExecuteGetLatestInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] OperationJobRegistry jobs,
		[Service] GraphQlPolicyAuthorizer authorizer )
	{
		ArgumentNullException.ThrowIfNull( input );
		ExecuteGetLatestCommand cmd = new(
			input.DirectoryId,
			input.EntryIds,
			input.Recursive,
			input.OverwriteLocalModified,
			input.ExpectedPlanDigest );

		return StartWorkflowJob(
			"pdm.execute_get_latest",
			input.ExpectedPlanDigest,
			authorizer,
			jobs,
			( progress, pause, ct ) => workflow.ExecuteGetLatestAsync( cmd, progress, pause, ct ),
			effective => PdmPolicyCommandGuard.Validate( effective, cmd ) );
	}

	public OperationHandlePayload ExecuteCheckout(
		ExecuteCheckoutInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] OperationJobRegistry jobs,
		[Service] GraphQlPolicyAuthorizer authorizer )
	{
		ArgumentNullException.ThrowIfNull( input );
		ExecuteCheckoutCommand cmd = new(
			input.EntryIds,
			input.DirectoryId,
			input.Recursive,
			input.DownloadLatestFirst,
			input.IncludeDependencies,
			input.ExpectedPlanDigest );

		return StartWorkflowJob(
			"pdm.execute_checkout",
			input.ExpectedPlanDigest,
			authorizer,
			jobs,
			( progress, pause, ct ) => workflow.ExecuteCheckoutAsync( cmd, progress, pause, ct ) );
	}

	public OperationHandlePayload ExecuteUnCheckout(
		ExecuteUnCheckoutInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] OperationJobRegistry jobs,
		[Service] GraphQlPolicyAuthorizer authorizer )
	{
		ArgumentNullException.ThrowIfNull( input );
		ExecuteUnCheckoutCommand cmd = new(
			input.EntryIds,
			input.IncludeDependencies,
			input.RevertLocalChanges,
			input.ExpectedPlanDigest,
			input.ForceOtherMachine );

		return StartWorkflowJob(
			"pdm.execute_uncheckout",
			input.ExpectedPlanDigest,
			authorizer,
			jobs,
			( progress, _, ct ) => workflow.ExecuteUnCheckoutAsync( cmd, progress, ct ),
			effective => PdmPolicyCommandGuard.Validate( effective, cmd ) );
	}

	public OperationHandlePayload ExecuteCommit(
		ExecuteCommitInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] OperationJobRegistry jobs,
		[Service] GraphQlPolicyAuthorizer authorizer )
	{
		ArgumentNullException.ThrowIfNull( input );
		ExecuteCommitCommand cmd = new(
			input.LocalPaths,
			input.EntryIds,
			input.DirectoryId,
			input.Recursive,
			input.Comment,
			input.SkipBrokenDependencies,
			input.ExpectedPlanDigest );

		return StartWorkflowJob(
			"pdm.execute_commit",
			input.ExpectedPlanDigest,
			authorizer,
			jobs,
			( progress, pause, ct ) => workflow.ExecuteCommitAsync( cmd, progress, pause, ct ) );
	}

	public OperationHandlePayload ExecuteLogicalDelete(
		ExecuteLogicalDeleteInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] OperationJobRegistry jobs,
		[Service] GraphQlPolicyAuthorizer authorizer )
	{
		ArgumentNullException.ThrowIfNull( input );
		ExecuteLogicalDeleteCommand cmd = new( input.EntryIds, input.ExpectedPlanDigest, input.DeleteUnmodifiedLocalFiles );

		return StartWorkflowJob(
			"pdm.execute_logical_delete",
			input.ExpectedPlanDigest,
			authorizer,
			jobs,
			( progress, _, ct ) => workflow.ExecuteLogicalDeleteAsync( cmd, progress, ct ),
			effective => PdmPolicyCommandGuard.Validate( effective, cmd ) );
	}

	public OperationHandlePayload ExecuteRestoreDeleted(
		ExecuteRestoreInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] OperationJobRegistry jobs,
		[Service] GraphQlPolicyAuthorizer authorizer )
	{
		ArgumentNullException.ThrowIfNull( input );
		ExecuteRestoreCommand cmd = new(
			input.EntryIds,
			input.DirectoryId,
			input.Recursive,
			input.ExpectedPlanDigest,
			input.DirectoryIds );

		return StartWorkflowJob(
			"pdm.execute_restore_deleted",
			input.ExpectedPlanDigest,
			authorizer,
			jobs,
			( progress, _, ct ) => workflow.ExecuteRestoreDeletedAsync( cmd, progress, ct ) );
	}

	public OperationHandlePayload ExecutePermanentDelete(
		ExecutePermanentDeleteInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] OperationJobRegistry jobs,
		[Service] GraphQlPolicyAuthorizer authorizer )
	{
		ArgumentNullException.ThrowIfNull( input );
		ExecutePermanentDeleteCommand cmd = new(
			input.EntryIds,
			input.ConfirmPermanentDeletion,
			input.ExpectedPlanDigest );

		return StartWorkflowJob(
			"pdm.execute_permanent_delete",
			input.ExpectedPlanDigest,
			authorizer,
			jobs,
			( progress, _, ct ) => workflow.ExecutePermanentDeleteAsync( cmd, progress, ct ) );
	}

	public OperationHandlePayload ExecuteDownloadVersions(
		ExecuteDownloadVersionsInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] OperationJobRegistry jobs,
		[Service] GraphQlPolicyAuthorizer authorizer )
	{
		ArgumentNullException.ThrowIfNull( input );
		ExecuteDownloadVersionsCommand cmd = new(
			input.VersionIds,
			input.Target,
			input.ConflictResolution,
			input.ExpectedPlanDigest );

		return StartWorkflowJob(
			"pdm.execute_download_versions",
			input.ExpectedPlanDigest,
			authorizer,
			jobs,
			( progress, pause, ct ) => workflow.ExecuteDownloadVersionsAsync( cmd, progress, pause, ct ),
			effective => PdmPolicyCommandGuard.Validate( effective, cmd ) );
	}

	public async Task<PreviewUploadPayload> UploadPreviewImageAsync(
		UploadPreviewImageInput input,
		[Service] IPdmWorkflowService workflow,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		PdmResult auth = authorizer.Authorize( "pdm.upload_preview" );
		if( !auth.IsSuccess )
		{
			if( GraphQlPolicyAuthorizer.ShouldThrowTopLevelError( auth.Error! ) )
				throw new PdmGraphQlException( auth.Error! );
			return new PreviewUploadPayload( Error: auth.Error );
		}

		byte[]? imageBytes = null;
		if( !string.IsNullOrWhiteSpace( input.ImageBase64 ) )
		{
			try
			{
				imageBytes = Convert.FromBase64String( input.ImageBase64 );
			}
			catch( FormatException )
			{
				return new PreviewUploadPayload( Error: new PdmError(
					PdmErrorCode.InvalidInput,
					"imageBase64 is not valid Base64." ) );
			}
		}

		PdmResult<PreviewUploadOutcomeDto> result = await workflow.UploadPreviewImageAsync(
			new UploadPreviewImageCommand( input.VersionId, input.LocalImagePath, imageBytes ),
			ct ).ConfigureAwait( false );

		if( !result.IsSuccess )
		{
			PdmError err = result.Error ?? new PdmError( PdmErrorCode.InternalError, "Preview upload failed." );
			if( GraphQlPolicyAuthorizer.ShouldThrowTopLevelError( err ) )
				throw new PdmGraphQlException( err );
			return new PreviewUploadPayload( Error: err );
		}

		return new PreviewUploadPayload( Outcome: result.Value );
	}

	private static async Task<TPayload> ExecutePlanAsync<TPlan, TPayload>(
		string operationName,
		GraphQlPolicyAuthorizer authorizer,
		Func<Task<PdmResult<TPlan>>> runPlan,
		Func<TPlan, TPayload> onSuccess,
		Func<PdmError, TPayload> onFailure )
	{
		PdmResult auth = authorizer.Authorize( operationName );
		if( !auth.IsSuccess )
		{
			if( GraphQlPolicyAuthorizer.ShouldThrowTopLevelError( auth.Error! ) )
				throw new PdmGraphQlException( auth.Error! );
			return onFailure( auth.Error! );
		}

		PdmResult<TPlan> result = await runPlan().ConfigureAwait( false );
		if( !result.IsSuccess || result.Value is null )
		{
			PdmError err = result.Error ?? new PdmError( PdmErrorCode.InternalError, $"Operation '{operationName}' failed." );
			if( GraphQlPolicyAuthorizer.ShouldThrowTopLevelError( err ) )
				throw new PdmGraphQlException( err );
			return onFailure( err );
		}

		return onSuccess( result.Value );
	}

	private static OperationHandlePayload StartWorkflowJob<TOutcome>(
		string operationName,
		string? expectedPlanDigest,
		GraphQlPolicyAuthorizer authorizer,
		OperationJobRegistry jobs,
		Func<IProgress<PdmProgressEvent>, OperationPauseController, CancellationToken, Task<PdmResult<TOutcome>>> run,
		Func<PdmExecutionPolicy, PdmResult>? commandGuard = null )
	{
		PdmResult auth = authorizer.Authorize( operationName, expectedPlanDigest, commandGuard: commandGuard );
		if( !auth.IsSuccess )
		{
			if( GraphQlPolicyAuthorizer.ShouldThrowTopLevelError( auth.Error! ) )
				throw new PdmGraphQlException( auth.Error! );
			return new OperationHandlePayload( OperationId: null, Status: OperationJobStatus.Failed, Error: auth.Error );
		}

		PdmCallContext callContext = authorizer.BuildCallContext();
		OperationJobHandle<TOutcome> handle = jobs.Start( operationName, callContext, run );
		return new OperationHandlePayload( OperationId: handle.OperationId, Status: OperationJobStatus.Running, Error: null );
	}
}
