using Grpc.Core;

using HackPDM.Adapters.Common;
using HackPDM.Adapters.Grpc.V1;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

using CoreWorkflowService = HackPDM.Core.Application.IPdmWorkflowService;
using GrpcWorkflowBase = HackPDM.Adapters.Grpc.V1.PdmWorkflowService.PdmWorkflowServiceBase;
using ProtoV1 = HackPDM.Adapters.Grpc.V1;

namespace HackPDM.Adapters.Grpc;

public sealed class PdmWorkflowGrpcService(
	CoreWorkflowService workflow,
	IPdmSessionContext session,
	CompositeOperationCatalog catalog ) : GrpcWorkflowBase
{
	public const int MaxPreviewUploadBytes = 16 * 1024 * 1024;

	private readonly CoreWorkflowService _workflow = workflow ?? throw new ArgumentNullException( nameof( workflow ) );
	private readonly IPdmSessionContext _session = session ?? throw new ArgumentNullException( nameof( session ) );
	private readonly CompositeOperationCatalog _catalog = catalog ?? throw new ArgumentNullException( nameof( catalog ) );

	// --- Phase 1: Unary Plans ---

	public override async Task<GetLatestPlan> PlanGetLatest( ProtoV1.PlanGetLatestRequest request, ServerCallContext context )
	{
		Core.Contracts.PlanGetLatestRequest dtoReq = new(
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			EntryIds: request.EntryIds.Count > 0 ? [ .. request.EntryIds ] : null,
			Recursive: request.Recursive,
			OverwriteLocalModified: request.OverwriteLocalModified );

		PdmResult<GetLatestPlanDto> result = await _workflow.PlanGetLatestAsync( dtoReq, context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<CheckoutPlan> PlanCheckout( ProtoV1.PlanCheckoutRequest request, ServerCallContext context )
	{
		Core.Contracts.PlanCheckoutRequest dtoReq = new(
			EntryIds: request.EntryIds.Count > 0 ? [ .. request.EntryIds ] : null,
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			Recursive: request.Recursive,
			IncludeDependencies: request.HasIncludeDependencies ? request.IncludeDependencies : true );

		PdmResult<CheckoutPlanDto> result = await _workflow.PlanCheckoutAsync( dtoReq, context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<UnCheckoutPlan> PlanUnCheckout( ProtoV1.PlanUnCheckoutRequest request, ServerCallContext context )
	{
		Core.Contracts.PlanUnCheckoutRequest dtoReq = new(
			EntryIds: [ .. request.EntryIds ],
			IncludeDependencies: request.HasIncludeDependencies ? request.IncludeDependencies : true,
			ForceOtherMachine: request.ForceOtherMachine );

		PdmResult<UnCheckoutPlanDto> result = await _workflow.PlanUnCheckoutAsync( dtoReq, context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<CommitPlan> PlanCommit( ProtoV1.PlanCommitRequest request, ServerCallContext context )
	{
		Core.Contracts.PlanCommitRequest dtoReq = new(
			LocalPaths: request.LocalPaths.Count > 0 ? [ .. request.LocalPaths ] : null,
			EntryIds: request.EntryIds.Count > 0 ? [ .. request.EntryIds ] : null,
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			Recursive: request.Recursive,
			Comment: string.IsNullOrWhiteSpace( request.Comment ) ? null : request.Comment );

		PdmResult<CommitPlanDto> result = await _workflow.PlanCommitAsync( dtoReq, progress: null, ct: context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<DeletePlan> PlanLogicalDelete( ProtoV1.PlanLogicalDeleteRequest request, ServerCallContext context )
	{
		PdmResult<DeletePlanDto> result = await _workflow.PlanLogicalDeleteAsync(
			new Core.Contracts.PlanLogicalDeleteRequest( [ .. request.EntryIds ], request.DeleteUnmodifiedLocalFiles ),
			context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<RestorePlan> PlanRestoreDeleted( ProtoV1.PlanRestoreRequest request, ServerCallContext context )
	{
		Core.Contracts.PlanRestoreRequest dtoReq = new(
			EntryIds: request.EntryIds.Count > 0 ? [ .. request.EntryIds ] : null,
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			Recursive: request.Recursive,
			DirectoryIds: request.DirectoryIds.Count > 0 ? [ .. request.DirectoryIds ] : null );

		PdmResult<RestorePlanDto> result = await _workflow.PlanRestoreDeletedAsync( dtoReq, context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<PermanentDeletePlan> PlanPermanentDelete( ProtoV1.PlanPermanentDeleteRequest request, ServerCallContext context )
	{
		PdmResult<PermanentDeletePlanDto> result = await _workflow.PlanPermanentDeleteAsync(
			new Core.Contracts.PlanPermanentDeleteRequest( [ .. request.EntryIds ] ),
			context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	public override async Task<VersionDownloadPlan> PlanVersionDownload( ProtoV1.PlanVersionDownloadRequest request, ServerCallContext context )
	{
		Core.Contracts.PlanVersionDownloadRequest dtoReq = new(
			VersionIds: [ .. request.VersionIds ],
			Target: ProtoMappers.FromProto( request.Target ) );

		PdmResult<VersionDownloadPlanDto> result = await _workflow.PlanVersionDownloadAsync( dtoReq, context.CancellationToken ).ConfigureAwait( false );
		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	// --- Phase 2: Server-Streaming Executes ---

	public override Task ExecuteGetLatest(
		ExecuteGetLatestRequest request,
		IServerStreamWriter<DownloadOperationEvent> responseStream,
		ServerCallContext context )
	{
		string? digest = string.IsNullOrWhiteSpace( request.ExpectedPlanDigest ) ? null : request.ExpectedPlanDigest;
		PdmPolicyInterceptor.EnsurePlanDigestIfRequired( context, _session, _catalog, "pdm.execute_get_latest", digest );

		ExecuteGetLatestCommand cmd = new(
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			EntryIds: request.EntryIds.Count > 0 ? [ .. request.EntryIds ] : null,
			Recursive: request.Recursive,
			OverwriteLocalModified: request.OverwriteLocalModified,
			ExpectedPlanDigest: digest );

		EnsureCommandAllowed( PdmPolicyCommandGuard.Validate( PdmPolicyInterceptor.GetEffectivePolicy( context, _session ), cmd ) );

		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecuteGetLatestAsync( cmd, progress, pause: null, ct ),
			responseStream,
			static ev => new DownloadOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new DownloadOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	public override Task ExecuteCheckout(
		ExecuteCheckoutRequest request,
		IServerStreamWriter<CheckoutOperationEvent> responseStream,
		ServerCallContext context )
	{
		string? digest = string.IsNullOrWhiteSpace( request.ExpectedPlanDigest ) ? null : request.ExpectedPlanDigest;
		PdmPolicyInterceptor.EnsurePlanDigestIfRequired( context, _session, _catalog, "pdm.execute_checkout", digest );

		ExecuteCheckoutCommand cmd = new(
			EntryIds: request.EntryIds.Count > 0 ? [ .. request.EntryIds ] : null,
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			Recursive: request.Recursive,
			DownloadLatestFirst: request.HasDownloadLatestFirst ? request.DownloadLatestFirst : true,
			IncludeDependencies: request.HasIncludeDependencies ? request.IncludeDependencies : true,
			ExpectedPlanDigest: digest );

		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecuteCheckoutAsync( cmd, progress, pause: null, ct ),
			responseStream,
			static ev => new CheckoutOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new CheckoutOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	public override Task ExecuteUnCheckout(
		ExecuteUnCheckoutRequest request,
		IServerStreamWriter<UnCheckoutOperationEvent> responseStream,
		ServerCallContext context )
	{
		string? digest = string.IsNullOrWhiteSpace( request.ExpectedPlanDigest ) ? null : request.ExpectedPlanDigest;
		PdmPolicyInterceptor.EnsurePlanDigestIfRequired( context, _session, _catalog, "pdm.execute_uncheckout", digest );

		ExecuteUnCheckoutCommand cmd = new(
			EntryIds: [ .. request.EntryIds ],
			IncludeDependencies: request.HasIncludeDependencies ? request.IncludeDependencies : true,
			RevertLocalChanges: request.RevertLocalChanges,
			ExpectedPlanDigest: digest,
			ForceOtherMachine: request.ForceOtherMachine );

		EnsureCommandAllowed( PdmPolicyCommandGuard.Validate( PdmPolicyInterceptor.GetEffectivePolicy( context, _session ), cmd ) );

		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecuteUnCheckoutAsync( cmd, progress, ct ),
			responseStream,
			static ev => new UnCheckoutOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new UnCheckoutOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	public override Task ExecuteCommit(
		ExecuteCommitRequest request,
		IServerStreamWriter<CommitOperationEvent> responseStream,
		ServerCallContext context )
	{
		string? digest = string.IsNullOrWhiteSpace( request.ExpectedPlanDigest ) ? null : request.ExpectedPlanDigest;
		PdmPolicyInterceptor.EnsurePlanDigestIfRequired( context, _session, _catalog, "pdm.execute_commit", digest );

		ExecuteCommitCommand cmd = new(
			LocalPaths: request.LocalPaths.Count > 0 ? [ .. request.LocalPaths ] : null,
			EntryIds: request.EntryIds.Count > 0 ? [ .. request.EntryIds ] : null,
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			Recursive: request.Recursive,
			Comment: string.IsNullOrWhiteSpace( request.Comment ) ? null : request.Comment,
			SkipBrokenDependencies: request.SkipBrokenDependencies,
			ExpectedPlanDigest: digest );

		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecuteCommitAsync( cmd, progress, pause: null, ct ),
			responseStream,
			static ev => new CommitOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new CommitOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	public override Task ExecuteLogicalDelete(
		ExecuteLogicalDeleteRequest request,
		IServerStreamWriter<DeleteOperationEvent> responseStream,
		ServerCallContext context )
	{
		string? digest = string.IsNullOrWhiteSpace( request.ExpectedPlanDigest ) ? null : request.ExpectedPlanDigest;
		PdmPolicyInterceptor.EnsurePlanDigestIfRequired( context, _session, _catalog, "pdm.execute_logical_delete", digest );

		ExecuteLogicalDeleteCommand cmd = new(
			EntryIds: [ .. request.EntryIds ],
			ExpectedPlanDigest: digest,
			DeleteUnmodifiedLocalFiles: request.DeleteUnmodifiedLocalFiles );

		EnsureCommandAllowed( PdmPolicyCommandGuard.Validate( PdmPolicyInterceptor.GetEffectivePolicy( context, _session ), cmd ) );

		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecuteLogicalDeleteAsync( cmd, progress, ct ),
			responseStream,
			static ev => new DeleteOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new DeleteOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	public override Task ExecuteRestoreDeleted(
		ExecuteRestoreRequest request,
		IServerStreamWriter<RestoreOperationEvent> responseStream,
		ServerCallContext context )
	{
		string? digest = string.IsNullOrWhiteSpace( request.ExpectedPlanDigest ) ? null : request.ExpectedPlanDigest;
		PdmPolicyInterceptor.EnsurePlanDigestIfRequired( context, _session, _catalog, "pdm.execute_restore_deleted", digest );

		ExecuteRestoreCommand cmd = new(
			EntryIds: request.EntryIds.Count > 0 ? [ .. request.EntryIds ] : null,
			DirectoryId: request.HasDirectoryId ? request.DirectoryId : null,
			Recursive: request.Recursive,
			ExpectedPlanDigest: digest,
			DirectoryIds: request.DirectoryIds.Count > 0 ? [ .. request.DirectoryIds ] : null );

		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecuteRestoreDeletedAsync( cmd, progress, ct ),
			responseStream,
			static ev => new RestoreOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new RestoreOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	public override Task ExecutePermanentDelete(
		ExecutePermanentDeleteRequest request,
		IServerStreamWriter<DeleteOperationEvent> responseStream,
		ServerCallContext context )
	{
		string? digest = string.IsNullOrWhiteSpace( request.ExpectedPlanDigest ) ? null : request.ExpectedPlanDigest;
		PdmPolicyInterceptor.EnsurePlanDigestIfRequired( context, _session, _catalog, "pdm.execute_permanent_delete", digest );

		ExecutePermanentDeleteCommand cmd = new(
			EntryIds: [ .. request.EntryIds ],
			ConfirmPermanentDeletion: request.ConfirmPermanentDeletion,
			ExpectedPlanDigest: digest );

		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecutePermanentDeleteAsync( cmd, progress, ct ),
			responseStream,
			static ev => new DeleteOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new DeleteOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	public override Task ExecuteDownloadVersions(
		ExecuteDownloadVersionsRequest request,
		IServerStreamWriter<DownloadOperationEvent> responseStream,
		ServerCallContext context )
	{
		string? digest = string.IsNullOrWhiteSpace( request.ExpectedPlanDigest ) ? null : request.ExpectedPlanDigest;
		PdmPolicyInterceptor.EnsurePlanDigestIfRequired( context, _session, _catalog, "pdm.execute_download_versions", digest );

		ExecuteDownloadVersionsCommand cmd = new(
			VersionIds: [ .. request.VersionIds ],
			Target: ProtoMappers.FromProto( request.Target ),
			ConflictResolution: ProtoMappers.FromProto( request.ConflictResolution ),
			ExpectedPlanDigest: digest );

		EnsureCommandAllowed( PdmPolicyCommandGuard.Validate( PdmPolicyInterceptor.GetEffectivePolicy( context, _session ), cmd ) );

		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecuteDownloadVersionsAsync( cmd, progress, pause: null, ct ),
			responseStream,
			static ev => new DownloadOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new DownloadOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	public override Task ExecuteResumeDownload(
		Empty request,
		IServerStreamWriter<DownloadOperationEvent> responseStream,
		ServerCallContext context )
	{
		return StreamOperationAsync(
			( progress, ct ) => _workflow.ExecuteResumeDownloadAsync( progress, pause: null, ct ),
			responseStream,
			static ev => new DownloadOperationEvent { Progress = ProtoMappers.ToProto( ev ) },
			static outcome => new DownloadOperationEvent { Outcome = ProtoMappers.ToProto( outcome ) },
			context.CancellationToken );
	}

	// --- Client-Streaming Preview Image Upload ---

	public override async Task<PreviewUploadOutcome> UploadPreviewImage(
		IAsyncStreamReader<PreviewChunk> requestStream,
		ServerCallContext context )
	{
		int versionId = 0;
		using MemoryStream buffer = new();

		await foreach( PreviewChunk chunk in requestStream.ReadAllAsync( context.CancellationToken ).ConfigureAwait( false ) )
		{
			if( chunk.VersionId > 0 )
			{
				if( versionId > 0 && versionId != chunk.VersionId )
				{
					throw GrpcErrorMapper.ToRpcException( new PdmError(
						PdmErrorCode.InvalidInput,
						"All preview chunks in a stream must target the same version_id." ) );
				}
				versionId = chunk.VersionId;
			}

			if( chunk.Data.Length > 0 )
			{
				if( buffer.Length + chunk.Data.Length > MaxPreviewUploadBytes )
				{
					throw GrpcErrorMapper.ToRpcException( new PdmError(
						PdmErrorCode.InvalidInput,
						$"Preview image exceeds maximum allowed size of {MaxPreviewUploadBytes} bytes." ) );
				}
				chunk.Data.WriteTo( buffer );
			}
		}

		if( versionId <= 0 )
		{
			throw GrpcErrorMapper.ToRpcException( new PdmError(
				PdmErrorCode.InvalidInput,
				"version_id must be a positive integer." ) );
		}

		if( buffer.Length == 0 )
		{
			throw GrpcErrorMapper.ToRpcException( new PdmError(
				PdmErrorCode.InvalidInput,
				"Preview image stream contained no image bytes." ) );
		}

		PdmResult<PreviewUploadOutcomeDto> result = await _workflow.UploadPreviewImageAsync(
			new UploadPreviewImageCommand( versionId, ImageBytes: buffer.ToArray() ),
			context.CancellationToken ).ConfigureAwait( false );

		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}

	private static void EnsureCommandAllowed( PdmResult validation )
	{
		if( !validation.IsSuccess )
			throw GrpcErrorMapper.ToRpcException( validation.Error! );
	}

	private static async Task StreamOperationAsync<TOutcome, TWireEvent>(
		Func<IProgress<PdmProgressEvent>, CancellationToken, Task<PdmResult<TOutcome>>> run,
		IServerStreamWriter<TWireEvent> responseStream,
		Func<PdmProgressEvent, TWireEvent> wrapProgress,
		Func<TOutcome, TWireEvent> wrapOutcome,
		CancellationToken ct )
	{
		try
		{
			await foreach( PdmOperationEvent<TOutcome> ev in PdmOperationStream.RunAsync( run, ct ).ConfigureAwait( false ) )
			{
				if( ev.Progress is not null )
				{
					await responseStream.WriteAsync( wrapProgress( ev.Progress ), ct ).ConfigureAwait( false );
				}
				else if( ev.Outcome is { } outcome )
				{
					if( outcome.IsSuccess && outcome.Value is not null )
					{
						await responseStream.WriteAsync( wrapOutcome( outcome.Value ), ct ).ConfigureAwait( false );
					}
					else if( outcome.Error?.Code == PdmErrorCode.PartialFailure && outcome.Value is not null )
					{
						await responseStream.WriteAsync( wrapOutcome( outcome.Value ), ct ).ConfigureAwait( false );
					}
					else
					{
						throw GrpcErrorMapper.ToRpcException( outcome.Error ?? new PdmError( PdmErrorCode.InternalError, "Operation failed." ) );
					}
				}
			}
		}
		catch( OperationCanceledException ) when( ct.IsCancellationRequested )
		{
			throw GrpcErrorMapper.ToRpcException( new PdmError( PdmErrorCode.Cancelled, "Operation cancelled." ) );
		}
	}
}
