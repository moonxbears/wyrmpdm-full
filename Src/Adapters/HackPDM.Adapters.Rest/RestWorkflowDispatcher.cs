using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;
using Microsoft.AspNetCore.Http;

namespace HackPDM.Adapters.Rest;

internal static class RestWorkflowDispatcher
{
	public static string? ResolvePlanOperationName( string? slug )
	{
		if( string.IsNullOrWhiteSpace( slug ) )
			return null;

		return NormalizeSlug( slug ) switch
		{
			"get-latest" or "plan-get-latest" => "pdm.plan_get_latest",
			"checkout" or "plan-checkout" => "pdm.plan_checkout",
			"uncheckout" or "undo-checkout" or "plan-uncheckout" => "pdm.plan_uncheckout",
			"commit" or "plan-commit" => "pdm.plan_commit",
			"logical-delete" or "delete" or "plan-logical-delete" => "pdm.plan_logical_delete",
			"restore-deleted" or "restore" or "plan-restore-deleted" => "pdm.plan_restore_deleted",
			"permanent-delete" or "plan-permanent-delete" => "pdm.plan_permanent_delete",
			"version-download" or "download-versions" or "plan-version-download" => "pdm.plan_version_download",
			"local-delete" or "plan-local-delete" => "pdm.plan_local_delete",
			_ => null,
		};
	}

	public static string? ResolveExecuteOperationName( string? slug )
	{
		if( string.IsNullOrWhiteSpace( slug ) )
			return null;

		return NormalizeSlug( slug ) switch
		{
			"sign-in" or "signin" => "pdm.sign_in",
			"sign-out" or "signout" => "pdm.sign_out",
			"get-latest" or "execute-get-latest" => "pdm.execute_get_latest",
			"checkout" or "execute-checkout" => "pdm.execute_checkout",
			"uncheckout" or "undo-checkout" or "execute-uncheckout" => "pdm.execute_uncheckout",
			"commit" or "execute-commit" => "pdm.execute_commit",
			"logical-delete" or "delete" or "execute-logical-delete" => "pdm.execute_logical_delete",
			"restore-deleted" or "restore" or "execute-restore-deleted" => "pdm.execute_restore_deleted",
			"permanent-delete" or "execute-permanent-delete" => "pdm.execute_permanent_delete",
			"download-versions" or "version-download" or "execute-download-versions" => "pdm.execute_download_versions",
			"local-delete" or "execute-local-delete" => "pdm.execute_local_delete",
			"resume-download" or "execute-resume-download" => "pdm.execute_resume_download",
			_ => null,
		};
	}

	public static async Task<IResult> HandlePlanAsync(
		string op,
		HttpContext httpContext,
		IPdmWorkflowService workflow,
		CancellationToken ct )
	{
		string? operationName = ResolvePlanOperationName( op );
		if( operationName is null )
			return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.NotFound, $"Unknown workflow plan operation '{op}'." ), httpContext );

		try
		{
			switch( operationName )
			{
				case "pdm.plan_get_latest":
				{
					PlanGetLatestRequest req = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanGetLatestRequest, () => new PlanGetLatestRequest(), ct ).ConfigureAwait( false );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanGetLatestAsync( req, ct ).ConfigureAwait( false ), httpContext );
				}
				case "pdm.plan_checkout":
				{
					PlanCheckoutRequest req = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanCheckoutRequest, () => new PlanCheckoutRequest(), ct ).ConfigureAwait( false );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanCheckoutAsync( req, ct ).ConfigureAwait( false ), httpContext );
				}
				case "pdm.plan_uncheckout":
				{
					PlanUnCheckoutRequest? req = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanUnCheckoutRequest, ct ).ConfigureAwait( false );
					if( req is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for plan_uncheckout." ), httpContext );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanUnCheckoutAsync( req, ct ).ConfigureAwait( false ), httpContext );
				}
				case "pdm.plan_commit":
				{
					PlanCommitRequest req = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanCommitRequest, () => new PlanCommitRequest(), ct ).ConfigureAwait( false );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanCommitAsync( req, null, ct ).ConfigureAwait( false ), httpContext );
				}
				case "pdm.plan_logical_delete":
				{
					PlanLogicalDeleteRequest? req = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanLogicalDeleteRequest, ct ).ConfigureAwait( false );
					if( req is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for plan_logical_delete." ), httpContext );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanLogicalDeleteAsync( req, ct ).ConfigureAwait( false ), httpContext );
				}
				case "pdm.plan_restore_deleted":
				{
					PlanRestoreRequest req = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanRestoreRequest, () => new PlanRestoreRequest(), ct ).ConfigureAwait( false );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanRestoreDeletedAsync( req, ct ).ConfigureAwait( false ), httpContext );
				}
				case "pdm.plan_permanent_delete":
				{
					PlanPermanentDeleteRequest? req = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanPermanentDeleteRequest, ct ).ConfigureAwait( false );
					if( req is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for plan_permanent_delete." ), httpContext );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanPermanentDeleteAsync( req, ct ).ConfigureAwait( false ), httpContext );
				}
				case "pdm.plan_version_download":
				{
					PlanVersionDownloadRequest? req = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanVersionDownloadRequest, ct ).ConfigureAwait( false );
					if( req is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for plan_version_download." ), httpContext );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanVersionDownloadAsync( req, ct ).ConfigureAwait( false ), httpContext );
				}
				case "pdm.plan_local_delete":
				{
					PlanLocalDeleteRequest? req = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.PlanLocalDeleteRequest, ct ).ConfigureAwait( false );
					if( req is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for plan_local_delete." ), httpContext );
					return PdmHttpResultMapper.ToHttpResult( await workflow.PlanLocalDeleteAsync( req, ct ).ConfigureAwait( false ), httpContext );
				}
				default:
					return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.NotFound, $"Unknown workflow plan operation '{op}'." ), httpContext );
			}
		}
		catch( JsonException ex )
		{
			return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, $"Invalid JSON request body: {ex.Message}" ), httpContext );
		}
	}

	public static async Task<IResult> HandleExecuteAsync(
		string op,
		bool? wait,
		HttpContext httpContext,
		IPdmWorkflowService workflow,
		IPdmSessionContext session,
		CompositeOperationCatalog catalog,
		OperationJobRegistry jobs,
		CancellationToken ct )
	{
		string? operationName = ResolveExecuteOperationName( op );
		if( operationName is null )
			return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.NotFound, $"Unknown workflow execute operation '{op}'." ), httpContext );

		PdmCallContext callContext = PdmPolicyEndpointFilter.GetOrCreateCallContext( httpContext );
		PdmExecutionPolicy effectivePolicy = AdapterCallContextFactory.NarrowPolicy( session.Policy, callContext.NarrowedPolicy );
		OperationDescriptor descriptor = PdmPolicyEndpointFilter.ResolveDescriptor( catalog, operationName );
		bool waitForCompletion = wait ?? false;

		try
		{
			switch( operationName )
			{
				case "pdm.sign_in":
				{
					SignInCommand cmd = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.SignInCommand, () => new SignInCommand(), ct ).ConfigureAwait( false );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, _, jobCt ) => workflow.SignInAsync( cmd, progress, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.sign_out":
				{
					return await RunVoidJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( _, _, jobCt ) => workflow.SignOutAsync( jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_get_latest":
				{
					ExecuteGetLatestCommand cmd = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecuteGetLatestCommand, () => new ExecuteGetLatestCommand(), ct ).ConfigureAwait( false );
					if( !effectivePolicy.AllowDestructive && cmd.OverwriteLocalModified )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.PolicyDenied, "Overwriting locally modified files is denied under non-destructive policy." ), httpContext );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, pause, jobCt ) => workflow.ExecuteGetLatestAsync( cmd, progress, pause, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_checkout":
				{
					ExecuteCheckoutCommand cmd = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecuteCheckoutCommand, () => new ExecuteCheckoutCommand(), ct ).ConfigureAwait( false );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, pause, jobCt ) => workflow.ExecuteCheckoutAsync( cmd, progress, pause, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_uncheckout":
				{
					ExecuteUnCheckoutCommand? cmd = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecuteUnCheckoutCommand, ct ).ConfigureAwait( false );
					if( cmd is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for execute_uncheckout." ), httpContext );
					if( !effectivePolicy.AllowDestructive && cmd.RevertLocalChanges )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.PolicyDenied, "Reverting local uncommitted changes is denied under non-destructive policy." ), httpContext );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, _, jobCt ) => workflow.ExecuteUnCheckoutAsync( cmd, progress, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_commit":
				{
					ExecuteCommitCommand cmd = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecuteCommitCommand, () => new ExecuteCommitCommand(), ct ).ConfigureAwait( false );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, pause, jobCt ) => workflow.ExecuteCommitAsync( cmd, progress, pause, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_logical_delete":
				{
					ExecuteLogicalDeleteCommand? cmd = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecuteLogicalDeleteCommand, ct ).ConfigureAwait( false );
					if( cmd is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for execute_logical_delete." ), httpContext );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, _, jobCt ) => workflow.ExecuteLogicalDeleteAsync( cmd, progress, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_restore_deleted":
				{
					ExecuteRestoreCommand cmd = await ReadBodyOrDefaultAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecuteRestoreCommand, () => new ExecuteRestoreCommand(), ct ).ConfigureAwait( false );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, _, jobCt ) => workflow.ExecuteRestoreDeletedAsync( cmd, progress, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_permanent_delete":
				{
					ExecutePermanentDeleteCommand? cmd = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecutePermanentDeleteCommand, ct ).ConfigureAwait( false );
					if( cmd is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for execute_permanent_delete." ), httpContext );
					if( !cmd.ConfirmPermanentDeletion )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.ValidationFailed, "confirmPermanentDeletion must be true." ), httpContext );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, _, jobCt ) => workflow.ExecutePermanentDeleteAsync( cmd, progress, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_download_versions":
				{
					ExecuteDownloadVersionsCommand? cmd = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecuteDownloadVersionsCommand, ct ).ConfigureAwait( false );
					if( cmd is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for execute_download_versions." ), httpContext );
					if( !effectivePolicy.AllowDestructive && cmd.ConflictResolution == FileConflictResolution.Overwrite )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.PolicyDenied, "FileConflictResolution.Overwrite is denied under non-destructive policy." ), httpContext );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, pause, jobCt ) => workflow.ExecuteDownloadVersionsAsync( cmd, progress, pause, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_local_delete":
				{
					ExecuteLocalDeleteCommand? cmd = await ReadBodyAsync( httpContext.Request, PdmContractsJsonContext.Default.ExecuteLocalDeleteCommand, ct ).ConfigureAwait( false );
					if( cmd is null )
						return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Request body is required for execute_local_delete." ), httpContext );
					if( ValidatePlanDigest( descriptor, effectivePolicy, cmd.ExpectedPlanDigest ) is { } err )
						return PdmHttpResultMapper.ToProblemResult( err, httpContext );
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( _, _, jobCt ) => workflow.ExecuteLocalDeleteAsync( cmd, jobCt ), ct ).ConfigureAwait( false );
				}
				case "pdm.execute_resume_download":
				{
					return await RunJobAsync( operationName, callContext, waitForCompletion, httpContext, jobs,
						( progress, pause, jobCt ) => workflow.ExecuteResumeDownloadAsync( progress, pause, jobCt ), ct ).ConfigureAwait( false );
				}
				default:
					return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.NotFound, $"Unknown workflow execute operation '{op}'." ), httpContext );
			}
		}
		catch( JsonException ex )
		{
			return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, $"Invalid JSON request body: {ex.Message}" ), httpContext );
		}
	}

	private static async Task<IResult> RunJobAsync<TOutcome>(
		string operationName,
		PdmCallContext callContext,
		bool waitForCompletion,
		HttpContext httpContext,
		OperationJobRegistry jobs,
		Func<IProgress<PdmProgressEvent>, OperationPauseController, CancellationToken, Task<PdmResult<TOutcome>>> run,
		CancellationToken ct )
	{
		OperationJobHandle<TOutcome> handle = jobs.Start( operationName, callContext, run );
		if( waitForCompletion )
		{
			PdmResult<TOutcome> outcome = await handle.Completion.WaitAsync( ct ).ConfigureAwait( false );
			return PdmHttpResultMapper.ToHttpResult( outcome, httpContext );
		}

		string statusUrl = $"/api/v1/operations/{handle.OperationId}";
		string eventsUrl = $"{statusUrl}/events";
		httpContext.Response.Headers.Location = statusUrl;
		return TypedResults.Accepted(
			statusUrl,
			new RestAcceptedOperationDto(
				handle.OperationId,
				operationName,
				OperationJobStatus.Running,
				statusUrl,
				eventsUrl ) );
	}

	private static async Task<IResult> RunVoidJobAsync(
		string operationName,
		PdmCallContext callContext,
		bool waitForCompletion,
		HttpContext httpContext,
		OperationJobRegistry jobs,
		Func<IProgress<PdmProgressEvent>, OperationPauseController, CancellationToken, Task<PdmResult>> run,
		CancellationToken ct )
	{
		OperationJobHandle<PdmResult> handle = jobs.Start<PdmResult>(
			operationName,
			callContext,
			async ( progress, pause, jobCt ) =>
			{
				PdmResult inner = await run( progress, pause, jobCt ).ConfigureAwait( false );
				return inner.IsSuccess
					? PdmResult<PdmResult>.Success( inner, inner.Warnings )
					: PdmResult<PdmResult>.Failure( inner.Error! );
			} );

		if( waitForCompletion )
		{
			PdmResult<PdmResult> outcome = await handle.Completion.WaitAsync( ct ).ConfigureAwait( false );
			return outcome.IsSuccess
				? TypedResults.Ok( outcome.Value )
				: PdmHttpResultMapper.ToProblemResult( outcome.Error, httpContext );
		}

		string statusUrl = $"/api/v1/operations/{handle.OperationId}";
		string eventsUrl = $"{statusUrl}/events";
		httpContext.Response.Headers.Location = statusUrl;
		return TypedResults.Accepted(
			statusUrl,
			new RestAcceptedOperationDto(
				handle.OperationId,
				operationName,
				OperationJobStatus.Running,
				statusUrl,
				eventsUrl ) );
	}

	private static PdmError? ValidatePlanDigest(
		OperationDescriptor descriptor,
		PdmExecutionPolicy effectivePolicy,
		string? expectedPlanDigest )
	{
		if( effectivePolicy.RequirePlanConfirmationToken
			&& descriptor.Capabilities.HasFlag( PdmOperationCapabilities.RequiresPlanDigest )
			&& string.IsNullOrWhiteSpace( expectedPlanDigest ) )
		{
			return new PdmError(
				PdmErrorCode.PreconditionFailed,
				$"Operation '{descriptor.Name}' requires 'expectedPlanDigest' under the active execution policy." );
		}
		return null;
	}

	private static async Task<T?> ReadBodyAsync<T>( HttpRequest request, JsonTypeInfo<T> typeInfo, CancellationToken ct )
	{
		if( request.ContentLength is 0 )
			return default;
		return await JsonSerializer.DeserializeAsync( request.Body, typeInfo, ct ).ConfigureAwait( false );
	}

	private static async Task<T> ReadBodyOrDefaultAsync<T>(
		HttpRequest request,
		JsonTypeInfo<T> typeInfo,
		Func<T> fallback,
		CancellationToken ct )
	{
		if( request.ContentLength is 0 )
			return fallback();

		if( request.ContentLength is null && !request.Body.CanSeek )
		{
			using MemoryStream buffer = new();
			await request.Body.CopyToAsync( buffer, ct ).ConfigureAwait( false );
			if( buffer.Length == 0 )
				return fallback();
			buffer.Position = 0;
			return await JsonSerializer.DeserializeAsync( buffer, typeInfo, ct ).ConfigureAwait( false ) ?? fallback();
		}

		return await JsonSerializer.DeserializeAsync( request.Body, typeInfo, ct ).ConfigureAwait( false ) ?? fallback();
	}

	private static string NormalizeSlug( string raw )
	{
		string trimmed = raw.Trim().ToLowerInvariant();
		if( trimmed.StartsWith( "pdm.", StringComparison.Ordinal ) )
			trimmed = trimmed[ 4.. ];
		return trimmed.Replace( '_', '-' );
	}
}
