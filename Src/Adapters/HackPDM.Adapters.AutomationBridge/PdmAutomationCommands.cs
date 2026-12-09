using System.Text.Json.Nodes;

using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Pdm;
using HackPDM.Core.Primitives;
using HackPDM.Core.Queries;
using HackPDM.Core.Services;
using HackPDM.Presentation.Contracts;

namespace HackPDM.Adapters.AutomationBridge;

public sealed record OperationOutcome( bool CompletedWithoutErrors, bool HadErrors, bool WasCancelled );

public sealed class PdmAutomationServices
{
	public required Func<IPdmWorkflowService> Workflow { get; init; }
	public required IPdmReadClient Reads { get; init; }
	public required IPdmSessionContext Session { get; init; }
	public IQueryEntryDetails EntryDetails { get; init; } = new QueryEntryDetails();
	public IQuerySearch Search { get; init; } = new QuerySearch();
	public IEntryFileService EntryFiles { get; init; } = new EntryFileService();
	public IDesktopShellService? DesktopShell { get; init; }
	public ISettingsProvider? Settings { get; init; }
	public LoginSession? LoginSession { get; init; }

	public Func<Func<Task>, Task<OperationOutcome>> TrackOperation { get; init; } = static async op =>
	{
		await op().ConfigureAwait( false );
		return new OperationOutcome( true, false, false );
	};

	public Action? CancelOperation { get; init; }
	public Action? AfterStateChange { get; init; }
}

/// <summary>
/// Registers PDM workflow, directory, entry, search, graph, path, config, settings, and log commands
/// strictly against sealed Core ports (<see cref="IPdmWorkflowService"/>, <see cref="IPdmReadClient"/>,
/// <see cref="IPdmSessionContext"/>, <see cref="IOdooReadOnlyGateway"/>).
/// </summary>
public static partial class PdmAutomationCommands
{
	private const AutomationHints Read = AutomationHints.ReadOnly | AutomationHints.Idempotent;
	private const AutomationHints OdooRead = Read | AutomationHints.OpenWorld | AutomationHints.RequiresLogin;
	private const AutomationHints OdooWrite = AutomationHints.OpenWorld | AutomationHints.RequiresLogin;

	private const string DialogsArgDescription =
		"How dialogs raised by the operation are handled: 'auto_ok' (default; OK-only notices are answered, questions are shown and must be answered with dialogs.respond), "
		+ "'auto_accept' (answer Yes/OK to everything), 'auto_decline' (answer No/Cancel to everything), 'show' (show all; answer each with dialogs.respond).";

	public static void Register( AutomationRegistry registry, PdmAutomationServices services )
	{
		RegisterSession( registry, services );
		RegisterPdm( registry, services );
		RegisterDirectoriesAndEntries( registry, services );
		RegisterSearchAndGraph( registry, services );
		RegisterPathsSettingsLogs( registry, services );
	}

	public static async Task<object> RunOperationAsync(
		AutomationArgs a, AutomationContext ctx, PdmAutomationServices services,
		Func<Task> operation, object? subject, CancellationToken token = default, string? operationName = null )
	{
		token.ThrowIfCancellationRequested();
		using IDisposable operationLease = services.Workflow().OperationLock.AcquireOrThrow( operationName ?? "PDM operation" );
		DialogCaptureRun capture = new( a, ctx.Registry.Events, maxLog: 500 );
		ctx.Emit( "operation.started", subject );
		OperationOutcome outcome = new( false, false, false );
		string? error = null;
		bool cancelledByToken = false;
		int cancelInvoked = 0;

		void TriggerCancel()
		{
			if( Interlocked.Exchange( ref cancelInvoked, 1 ) == 0 )
				services.CancelOperation?.Invoke();
		}

		try
		{
			using( capture.Begin() )
			{
				try
				{
					using CancellationTokenRegistration cancelReg = token.Register( static cb => ( (Action)cb! )(), (Action)TriggerCancel );
					outcome = await services.TrackOperation( operation ).WaitAsync( token ).ConfigureAwait( false );
				}
				catch( OperationCanceledException ) when( token.IsCancellationRequested )
				{
					TriggerCancel();
					cancelledByToken = true;
					outcome = new OperationOutcome( false, false, true );
					throw;
				}
				catch( OperationCanceledException )
				{
					outcome = new OperationOutcome( false, false, true );
				}
				catch( PdmOperationInProgressException )
				{
					throw;
				}
				catch( Exception e )
				{
					error = e.Message;
					outcome = new OperationOutcome( false, true, false );
				}
			}
			AutomationSafe.RunQuiet( services.AfterStateChange );
			return new
			{
				completedWithoutErrors = outcome.CompletedWithoutErrors && error is null,
				hadErrors = outcome.HadErrors || error is not null,
				cancelled = outcome.WasCancelled,
				error,
				subject,
				dialogs = capture.DialogSummaries(),
				log = capture.StatusLog(),
			};
		}
		finally
		{
			ctx.Emit( "operation.completed", new
			{
				completedWithoutErrors = !cancelledByToken && outcome.CompletedWithoutErrors && error is null,
				WasCancelled = cancelledByToken || outcome.WasCancelled,
				error,
			} );
		}
	}

	public static object EntryToJson( EntryRow e ) => new
	{
		id = e.Id,
		name = e.Name,
		status = e.StatusText,
		checkout = e.Checkout?.name,
		size = e.Size,
		type = e.Type,
		category = e.Category?.name,
		localDate = e.LocalDate,
		remoteDate = e.RemoteDate,
		latestVersionId = e.LatestId,
		fullName = e.FullName,
	};

	public static object EntryDtoToJson( EntryDto e ) => new
	{
		id = e.EntryId,
		name = e.Name,
		status = Enum.GetName( e.Status ) ?? e.Status.ToString(),
		checkout = e.CheckoutUserName,
		size = e.SizeBytes,
		type = e.FileTypeName,
		category = e.CategoryName,
		localDate = e.LocalDate,
		remoteDate = e.RemoteDate,
		latestVersionId = e.LatestVersionId,
		fullName = e.FullName,
		checkoutNodeId = e.CheckoutNodeId,
		checkoutNodeName = e.CheckoutNodeName,
	};

	private static Exception MapPdmError( PdmError? error )
	{
		string msg = error?.Message ?? "Operation failed.";
		return error?.Code switch
		{
			PdmErrorCode.Cancelled => new OperationCanceledException( msg ),
			PdmErrorCode.OperationInProgress => AutomationException.Busy( msg ),
			PdmErrorCode.NotFound => AutomationException.NotFound( msg ),
			PdmErrorCode.InvalidInput or PdmErrorCode.ValidationFailed => AutomationException.Invalid( msg ),
			PdmErrorCode.Unauthenticated => AutomationException.NotLoggedIn( msg ),
			PdmErrorCode.Timeout => AutomationException.Timeout( msg ),
			_ => AutomationException.ServerError( msg ),
		};
	}

	private static void UnwrapPdm( PdmResult result )
	{
		if( !result.IsSuccess )
			throw MapPdmError( result.Error );
	}

	private static T UnwrapPdm<T>( PdmResult<T> result )
		=> result.IsSuccess ? result.Value! : throw MapPdmError( result.Error );

	private static async Task UnwrapPdmAsync<T>( Task<PdmResult<T>> task )
		=> _ = UnwrapPdm( await task.ConfigureAwait( false ) );

	private static async Task UnwrapPdmVoidAsync( Task<PdmResult> task )
		=> UnwrapPdm( await task.ConfigureAwait( false ) );

	private static async Task<T> UnwrapPdmValueAsync<T>( Task<PdmResult<T>> task )
		=> UnwrapPdm( await task.ConfigureAwait( false ) );

	private static void RegisterPdm( AutomationRegistry r, PdmAutomationServices services )
	{
		const AutomationHints Op = AutomationHints.OpenWorld | AutomationHints.RequiresLogin;
		CommandGroup pdm = r.Group( "pdm", Op );

		void EntryOp(
			string name, string title, string description, string verb, string lockName,
			Func<IPdmWorkflowService, AutomationArgs, IReadOnlyList<int>, CancellationToken, Task> op,
			Action<SchemaBuilder>? extraSchema = null, AutomationHints? hints = null,
			Action<AutomationArgs, AutomationContext>? preCheck = null )
			=> pdm.Add( name, title, description,
				s =>
				{
					s.EntryIds( $"hp.entry ids to {verb}" )
						.DirectoryId( $"Instead of entry_ids: {verb} every entry in this hp.directory" )
						.Boolean( "recursive", "With directory_id: include subfolders", @default: true )
						.CoreDialogs();
					extraSchema?.Invoke( s );
				},
				async ( a, ctx, token ) =>
				{
					token.ThrowIfCancellationRequested();
					preCheck?.Invoke( a, ctx );
					IPdmWorkflowService wf = LockWorkflow( services, lockName );
					IReadOnlyList<int> ids = await ResolveEntryIdsAsync( a, services, token ).ConfigureAwait( false );
					return await RunOperationAsync(
						a, ctx, services, () => op( wf, a, ids, token ),
						new { entryCount = ids.Count }, token, lockName ).ConfigureAwait( false );
				}, hints );

		EntryOp( "get_latest", "Get latest",
			"Downloads the latest committed version of the given entries (and the files they depend on) into the vault.",
			"download", "Get Latest",
			static async ( wf, _, ids, token ) =>
			{
				GetLatestPlanDto plan = UnwrapPdm( await wf.PlanGetLatestAsync(
					new PlanGetLatestRequest( EntryIds: ids ), token ).ConfigureAwait( false ) );
				await UnwrapPdmAsync( wf.ExecuteGetLatestAsync(
					new ExecuteGetLatestCommand( EntryIds: ids, ExpectedPlanDigest: plan.PlanDigest ), ct: token ) )
					.ConfigureAwait( false );
			} );

		EntryOp( "checkout", "Check out",
			"Checks out the given entries to this user and workstation (locks them for editing).",
			"check out", "Checkout",
			static async ( wf, a, ids, token ) =>
			{
				bool latest = a.Bool( "latest", true );
				bool deps = a.Bool( "include_dependencies", false );
				CheckoutPlanDto plan = UnwrapPdm( await wf.PlanCheckoutAsync(
					new PlanCheckoutRequest( EntryIds: ids, IncludeDependencies: deps ), token ).ConfigureAwait( false ) );
				await UnwrapPdmAsync( wf.ExecuteCheckoutAsync(
					new ExecuteCheckoutCommand(
						EntryIds: ids,
						DownloadLatestFirst: latest,
						IncludeDependencies: deps,
						ExpectedPlanDigest: plan.PlanDigest ),
					ct: token ) ).ConfigureAwait( false );
			},
			static s => s.Booleans(
				("latest", "Get the latest version before checking out", true),
				("include_dependencies", "Also check out referenced dependency entries", false) ) );

		EntryOp( "undo_checkout", "Undo check out",
			"Releases this user's checkout of the given entries without committing.",
			"release", "Undo Checkout",
			static async ( wf, a, ids, token ) =>
			{
				bool deps = a.Bool( "include_dependencies", false );
				bool revert = a.Bool( "revert_local_changes", false );
				bool forceOther = a.Bool( "force_other_machine", false );
				UnCheckoutPlanDto plan = UnwrapPdm( await wf.PlanUnCheckoutAsync(
					new PlanUnCheckoutRequest( EntryIds: ids, IncludeDependencies: deps, ForceOtherMachine: forceOther ), token ).ConfigureAwait( false ) );
				await UnwrapPdmAsync( wf.ExecuteUnCheckoutAsync(
					new ExecuteUnCheckoutCommand(
						EntryIds: ids,
						IncludeDependencies: deps,
						RevertLocalChanges: revert,
						ExpectedPlanDigest: plan.PlanDigest,
						ForceOtherMachine: forceOther ),
					ct: token ) ).ConfigureAwait( false );
			},
			static s => s.Booleans(
				("include_dependencies", "Also release referenced dependency entries", false),
				("revert_local_changes", "Overwrite uncommitted local changes with the server version", false),
				("force_other_machine", "Allow undoing a checkout held on another workstation", false) ),
			preCheck: static ( a, ctx ) =>
			{
				if( !ctx.Registry.Policy.AllowDestructive && a.Bool( "revert_local_changes", false ) )
					throw AutomationException.Disabled( "Reverting local uncommitted changes is denied under non-destructive policy." );
				if( !ctx.Registry.Policy.AllowDestructive && a.Bool( "force_other_machine", false ) )
					throw AutomationException.Disabled( "Force-releasing a checkout held on another machine is denied under non-destructive policy." );
			} );

		pdm.Add( "commit", "Commit (check in)",
			"Commits local files to the server as new versions.",
			static s => s.VaultPaths().CoreDialogs(),
			async ( a, ctx, token ) =>
			{
				token.ThrowIfCancellationRequested();
				IPdmWorkflowService wf = LockWorkflow( services, "Commit" );
				string[] validatedPaths = ValidateCommitPaths( a, token );
				CommitPlanDto plan = UnwrapPdm( await wf.PlanCommitAsync(
					new PlanCommitRequest( LocalPaths: validatedPaths ), ct: token ).ConfigureAwait( false ) );
				return plan.LocalPaths.Count == 0
					? new { committed = false, reason = "nothing to commit (no new or changed files at those paths)" }
					: await RunOperationAsync(
						a, ctx, services,
						() => UnwrapPdmAsync( wf.ExecuteCommitAsync(
							new ExecuteCommitCommand( LocalPaths: validatedPaths, ExpectedPlanDigest: plan.PlanDigest ),
							ct: token ) ),
						new { fileCount = plan.LocalPaths.Count, files = plan.LocalPaths },
						token, "Commit" ).ConfigureAwait( false );
			} );

		pdm.Add<object?>( "commit_preview", "Preview a commit",
			"Lists the files pdm.commit would send for 'paths' (including scanned dependencies) without committing anything.",
			static s => s.VaultPaths(),
			async ( a, _, token ) =>
			{
				token.ThrowIfCancellationRequested();
				IPdmWorkflowService wf = WorkflowFor( services, token );
				string[] validatedPaths = ValidateCommitPaths( a, token );
				CommitPlanDto plan = UnwrapPdm( await wf.PlanCommitAsync(
					new PlanCommitRequest( LocalPaths: validatedPaths ), ct: token ).ConfigureAwait( false ) );
				return new
				{
					count = plan.LocalPaths.Count,
					planDigest = plan.PlanDigest,
					estimatedBytes = plan.EstimatedUploadBytes,
					files = plan.LocalPaths.Select( static p => new
					{
						FullPath = p,
						Name = Path.GetFileName( p ),
						FileSize = File.Exists( p ) ? new FileInfo( p ).Length : (long?)null,
					} ).ToList(),
				};
			}, OdooRead & ~AutomationHints.Idempotent );

		EntryOp( "delete", "Delete (logical)",
			"Marks the given entries deleted on the server (restorable with pdm.restore).",
			"delete", "Delete",
			static async ( wf, a, ids, token ) =>
			{
				bool deleteLocal = a.Bool( "delete_unmodified_local_files", false );
				DeletePlanDto plan = UnwrapPdm( await wf.PlanLogicalDeleteAsync(
					new PlanLogicalDeleteRequest( ids, deleteLocal ), token ).ConfigureAwait( false ) );
				await UnwrapPdmAsync( wf.ExecuteLogicalDeleteAsync(
					new ExecuteLogicalDeleteCommand( ids, ExpectedPlanDigest: plan.PlanDigest, DeleteUnmodifiedLocalFiles: deleteLocal ), ct: token ) )
					.ConfigureAwait( false );
			},
			static s => s.Boolean( "delete_unmodified_local_files", "Also delete unmodified local files", @default: false ),
			hints: Op | AutomationHints.Destructive );

		pdm.Add( "restore", "Restore deleted entries",
			"Restores logically deleted entries in a directory (optionally including subfolders).",
			static s => s.DirectoryId( required: true )
				.Boolean( "recursive", "Include subfolders", @default: false )
				.CoreDialogs( withEnum: false ),
			( a, ctx, token ) => RunLockedAsync( a, ctx, services, "Restore",
				async wf =>
				{
					int dirId = a.RequiredInt( "directory_id" );
					bool recursive = a.Bool( "recursive", false );
					RestorePlanDto plan = UnwrapPdm( await wf.PlanRestoreDeletedAsync(
						new PlanRestoreRequest( DirectoryId: dirId, Recursive: recursive ), token ).ConfigureAwait( false ) );
					await UnwrapPdmAsync( wf.ExecuteRestoreDeletedAsync(
						new ExecuteRestoreCommand(
							DirectoryId: dirId,
							Recursive: recursive,
							ExpectedPlanDigest: plan.PlanDigest ),
						ct: token ) ).ConfigureAwait( false );
				},
				null, token ) );

		pdm.Add( "permanent_delete", "Delete permanently",
			"Permanently removes the given entries and all their versions from the server. Irreversible; PDM administrators only.",
			static s => s.EntryIds( "hp.entry ids", required: true ).CoreDialogs( withEnum: false ),
			( a, ctx, token ) =>
			{
				IReadOnlyList<int> ids = a.IntList( "entry_ids", required: true );
				return RunLockedResultAsync<object?>( a, ctx, services, "Permanent Delete", "deleted",
					async wf =>
					{
						PermanentDeletePlanDto plan = UnwrapPdm( await wf.PlanPermanentDeleteAsync(
							new PlanPermanentDeleteRequest( ids ), token ).ConfigureAwait( false ) );
						return await UnwrapPdmValueAsync( wf.ExecutePermanentDeleteAsync(
							new ExecutePermanentDeleteCommand(
								EntryIds: ids,
								ConfirmPermanentDeletion: true,
								ExpectedPlanDigest: plan.PlanDigest ),
							ct: token ) ).ConfigureAwait( false );
					},
					new { entryCount = ids.Count }, token );
			}, Op | AutomationHints.Destructive );

		pdm.Add( "is_admin", "Is PDM admin",
			"Whether the signed-in user is a HackPDM administrator.",
			async ( _, _, token ) =>
			{
				token.ThrowIfCancellationRequested();
				bool isAdmin = UnwrapPdm( await services.Reads.IsCurrentUserPdmAdminAsync( token ).ConfigureAwait( false ) );
				return new { isAdmin };
			}, OdooRead );

		pdm.Add( "plan_version_download", "Plan a version download",
			"For a version id: every version id (with dependencies) a download would fetch.",
			static s => s.VersionId( required: true ),
			async ( a, _, token ) =>
			{
				IPdmWorkflowService wf = WorkflowFor( services, token );
				int versionId = a.RequiredInt( "version_id" );
				return UnwrapPdm( await wf.PlanVersionDownloadAsync(
					new PlanVersionDownloadRequest( [ versionId ] ), token ).ConfigureAwait( false ) );
			},
			OdooRead );

		pdm.Add( "download_versions", "Download specific versions",
			"Downloads the given hp.version ids into the vault (overwriting the local copies).",
			static s => s.IntegerArray( "version_ids", "hp.version ids", required: true, minItems: 1 ).CoreDialogs(),
			( a, ctx, token ) =>
			{
				IReadOnlyList<int> ids = a.IntList( "version_ids", required: true );
				return RunLockedResultAsync<object?>( a, ctx, services, "Download Versions", "downloaded",
					async wf =>
					{
						VersionDownloadPlanDto plan = UnwrapPdm( await wf.PlanVersionDownloadAsync(
							new PlanVersionDownloadRequest( ids, DownloadTargetKind.WorkingFolder ), token )
							.ConfigureAwait( false ) );
						return await UnwrapPdmValueAsync( wf.ExecuteDownloadVersionsAsync(
							new ExecuteDownloadVersionsCommand(
								VersionIds: ids,
								Target: DownloadTargetKind.WorkingFolder,
								ConflictResolution: FileConflictResolution.Overwrite,
								ExpectedPlanDigest: plan.PlanDigest ),
							ct: token ) ).ConfigureAwait( false );
					},
					null, token );
			}, Op | AutomationHints.Destructive );

		pdm.Add( "resumable_download", "Interrupted download",
			"The saved state of an interrupted Get Latest that can be resumed, or null.",
			async ( _, _, token ) => UnwrapPdm( await services.Reads.GetResumableDownloadAsync( token ).ConfigureAwait( false ) ),
			Read );

		pdm.Add( "resume_download", "Resume interrupted download",
			"Resumes the interrupted Get Latest saved in pdm.resumable_download.",
			static s => s.CoreDialogs( withEnum: false ),
			( a, ctx, token ) => RunLockedResultAsync<object?>( a, ctx, services, "Resume Download", "resumed",
				async wf => await UnwrapPdmValueAsync( wf.ExecuteResumeDownloadAsync( ct: token ) ).ConfigureAwait( false ),
				null, token ) );

		pdm.Add( "clear_resumable_download", "Forget interrupted download",
			"Discards the saved interrupted-download state.",
			async ( _, _, token ) =>
			{
				token.ThrowIfCancellationRequested();
				IPdmWorkflowService wf = LockWorkflow( services, "Clear Saved Download" );
				await UnwrapPdmVoidAsync( wf.ClearResumableDownloadAsync( token ) ).ConfigureAwait( false );
				return new { cleared = true };
			}, AutomationHints.Idempotent );

		pdm.Add( "has_active_commit", "Commit in progress?",
			"Whether a commit is running or paused right now.",
			( _, _ ) => new { active = services.Workflow().HasActiveCommit }, Read );
	}

	private static async Task<IReadOnlyList<int>> ResolveEntryIdsAsync(
		AutomationArgs a, PdmAutomationServices services, CancellationToken token )
	{
		token.ThrowIfCancellationRequested();
		if( a.IntList( "entry_ids" ) is { Count: > 0 } ids )
			return ids;
		if( a.Int( "directory_id" ) is int dir )
		{
			return UnwrapPdm( await services.Reads.GetDirectoryEntryIdsAsync(
				new DirectoryEntryIdsQuery( dir, a.Bool( "recursive", true ) ), token ).ConfigureAwait( false ) );
		}
		throw AutomationException.Invalid( "pass 'entry_ids' or 'directory_id'" );
	}

	private static string[] ValidateCommitPaths( AutomationArgs a, CancellationToken token )
	{
		IReadOnlyList<string> rawPaths = a.StringList( "paths", required: true );
		List<string> valid = new( rawPaths.Count );
		foreach( string raw in rawPaths )
		{
			token.ThrowIfCancellationRequested();
			string path = Path.GetFullPath( raw );
			if( !PwaPaths.IsInside( path ) )
				throw AutomationException.Invalid( $"'{raw}' is not inside the vault '{PwaPaths.Vault}'" );
			if( !Directory.Exists( path ) && !File.Exists( path ) )
				throw AutomationException.NotFound( $"'{raw}' does not exist" );
			valid.Add( path );
		}
		return [ .. valid ];
	}

	private static IPdmWorkflowService WorkflowFor( PdmAutomationServices services, CancellationToken token )
	{
		token.ThrowIfCancellationRequested();
		return services.Workflow();
	}

	private static IPdmWorkflowService LockWorkflow( PdmAutomationServices services, string operationName )
	{
		IPdmWorkflowService wf = services.Workflow();
		wf.OperationLock.ThrowIfLockedByOther( operationName );
		return wf;
	}

	private static Task<object> RunLockedAsync(
		AutomationArgs a, AutomationContext ctx, PdmAutomationServices services,
		string operationName, Func<IPdmWorkflowService, Task> operation, object? subject, CancellationToken token )
	{
		token.ThrowIfCancellationRequested();
		IPdmWorkflowService wf = LockWorkflow( services, operationName );
		return RunOperationAsync( a, ctx, services, () => operation( wf ), subject, token, operationName );
	}

	private static async Task<JsonObject> RunLockedResultAsync<T>(
		AutomationArgs a, AutomationContext ctx, PdmAutomationServices services,
		string operationName, string resultKey, Func<IPdmWorkflowService, Task<T>> operation,
		object? subject, CancellationToken token )
	{
		token.ThrowIfCancellationRequested();
		IPdmWorkflowService wf = LockWorkflow( services, operationName );
		T result = default!;
		object outcome = await RunOperationAsync(
			a, ctx, services, async () => result = await operation( wf ).ConfigureAwait( false ),
			subject, token, operationName ).ConfigureAwait( false );
		return new JsonObject
		{
			[ resultKey ] = AutomationValueSerializer.ToNode( result ),
			[ "outcome" ] = AutomationValueSerializer.ToNode( outcome ),
		};
	}

	private static SchemaBuilder CoreDialogs( this SchemaBuilder s, bool withEnum = true )
		=> s.Dialogs( DialogsArgDescription, withEnum );
}
