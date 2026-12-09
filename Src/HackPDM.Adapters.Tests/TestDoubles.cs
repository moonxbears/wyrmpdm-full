using System.Collections.Concurrent;
using System.Text.Json;

namespace HackPDM.Adapters.Tests;

internal sealed class InMemorySettingsProvider : ISettingsProvider
{
	private readonly ConcurrentDictionary<string, object?> _values = new( StringComparer.Ordinal );

	public T? Get<T>( string key, T? defaultValue = default )
		=> _values.TryGetValue( key, out object? v ) && v is T t ? t : defaultValue;

	public void Set<T>( string key, T value )
	{
		if( value is null )
			_values.TryRemove( key, out _ );
		else
			_values[ key ] = value;
	}

	public bool Contains( string key ) => _values.ContainsKey( key );
	public void Remove( string key ) => _values.TryRemove( key, out _ );
}

internal sealed class FakeSessionContext : IPdmSessionContext
{
	public FakeSessionContext(
		PdmExecutionPolicy? policy = null,
		bool isAuthenticated = true,
		IPdmOperationLock? operationLock = null )
	{
		Policy = policy ?? PdmExecutionPolicy.DesktopDefault;
		OperationLock = operationLock ?? new PdmOperationLock();
		Current = new PdmSessionSnapshot(
			SessionId: "test-session",
			AccountKey: "https://odoo.test|pdm|tester",
			OdooUrl: "https://odoo.test",
			Database: "pdm",
			Username: "tester",
			UserId: isAuthenticated ? 42 : 0,
			NodeId: 7,
			NodeName: "TEST-NODE",
			RootDirectoryId: 1,
			VaultRootPath: Path.GetTempPath(),
			TempRootPath: Path.GetTempPath(),
			IsAuthenticated: isAuthenticated,
			VersionMismatchMessage: null,
			PersistDownloadResume: true );
	}

	public PdmSessionSnapshot Current { get; set; }
	public IPdmOperationLock OperationLock { get; }
	public PdmExecutionPolicy Policy { get; set; }
	public event Action<PdmSessionSnapshot>? Changed;

	public void RaiseChanged() => Changed?.Invoke( Current );
}

internal sealed class FakeReadOnlyGateway : IOdooReadOnlyGateway
{
	public Task<PdmResult<JsonElement>> ExecuteReadOnlyAsync(
		string model,
		string method,
		IReadOnlyList<object?> args,
		int? timeoutMs = null,
		CancellationToken ct = default )
	{
		using JsonDocument doc = JsonDocument.Parse( "{}" );
		return Task.FromResult( PdmResult<JsonElement>.Success( doc.RootElement.Clone() ) );
	}
}

internal sealed class FakeReadClient : IPdmReadClient
{
	public IOdooReadOnlyGateway ReadOnlyGateway { get; } = new FakeReadOnlyGateway();

	public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<ServerProbeDto>.Success( new ServerProbeDto( query.Url, true, "16.0", 1 ) ) );
	public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default )
		=> Task.FromResult( PdmResult<SessionStatusDto>.Failure( PdmErrorCode.NotFound, "unused" ) );
	public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<LookupTablesDto>.Success( new LookupTablesDto( [], [], [], [] ) ) );
	public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default )
		=> Task.FromResult( PdmResult<bool>.Success( false ) );
	public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<DirectoryTreeNodeDto>.Success( new DirectoryTreeNodeDto( 1, "root", "root", null, 0, [] ) ) );
	public Task<PdmResult<IReadOnlyList<DirectorySummaryDto>>> FindDirectoriesAsync( FindDirectoriesQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyList<DirectorySummaryDto>>.Success( [] ) );
	public Task<PdmResult<IReadOnlyList<int>>> GetDirectoryEntryIdsAsync( DirectoryEntryIdsQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyList<int>>.Success( [] ) );
	public Task<PdmResult<EntryListPageDto>> ListDirectoryEntriesAsync( ListEntriesQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<EntryListPageDto>.Success( new EntryListPageDto( [], 0, 0, 0 ) ) );
	public Task<PdmResult<EntryDto?>> RefreshEntryStatusAsync( RefreshEntryQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<EntryDto?>.Success( null ) );
	public Task<PdmResult<IReadOnlyList<VersionHistoryDto>>> GetEntryHistoryAsync( EntryDetailQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyList<VersionHistoryDto>>.Success( [] ) );
	public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryParentsAsync( EntryDetailQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyList<VersionRelationDto>>.Success( [] ) );
	public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryChildrenAsync( EntryDetailQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyList<VersionRelationDto>>.Success( [] ) );
	public Task<PdmResult<IReadOnlyList<VersionPropertyDto>>> GetEntryPropertiesAsync( EntryDetailQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyList<VersionPropertyDto>>.Success( [] ) );
	public Task<PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>> GetVersionsBatchAsync( IReadOnlyList<int> versionIds, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>.Success( new Dictionary<int, VersionDetailDto>() ) );
	public Task<PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>> GetEntryDetailsBatchAsync( BatchEntryDetailsQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>.Success( new Dictionary<int, EntryDetailsBundleDto>() ) );
	public Task<PdmResult<SearchResultsDto>> SearchEntriesAsync( SearchEntriesQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<SearchResultsDto>.Success( new SearchResultsDto( [], 0, false ) ) );
	public Task<PdmResult<IReadOnlyList<SearchablePropertyDto>>> GetSearchablePropertiesAsync( CancellationToken ct = default )
		=> Task.FromResult( PdmResult<IReadOnlyList<SearchablePropertyDto>>.Success( [] ) );
	public Task<PdmResult<PreviewImageDto?>> GetPreviewImageAsync( PreviewImageQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<PreviewImageDto?>.Success( null ) );
	public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default )
		=> Task.FromResult( PdmResult<VersionContentStream>.Failure( PdmErrorCode.NotFound, "missing" ) );
	public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default )
		=> Task.FromResult( PdmResult<DownloadResumeDto?>.Success( null ) );
}

internal sealed class FakeWorkflowService : IPdmWorkflowService
{
	public List<string> InvokedOperations { get; } = [];
	public IPdmOperationLock OperationLock { get; } = new PdmOperationLock();
	public bool HasActiveCommit { get; set; }
	public bool PrepareForShutdownCalled { get; private set; }

	public Task<PdmResult<SessionStatusDto>> SignInAsync( SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.sign_in" );
		return Task.FromResult( PdmResult<SessionStatusDto>.Success(
			new SessionStatusDto( true, 42, command.Username ?? "tester", command.Database ?? "pdm", command.OdooUrl, 7, "NODE", 1, ".", "." ) ) );
	}

	public Task<PdmResult> SignOutAsync( CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.sign_out" );
		return Task.FromResult( PdmResult.Success() );
	}

	public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync( PlanGetLatestRequest request, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_get_latest" );
		return Task.FromResult( PdmResult<GetLatestPlanDto>.Success( new GetLatestPlanDto( "digest-get-latest", request.DirectoryId, request.Recursive, request.EntryIds ?? [], [], [], [], 0 ) ) );
	}

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync( ExecuteGetLatestCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_get_latest" );
		return Task.FromResult( PdmResult<DownloadOutcomeDto>.Success( new DownloadOutcomeDto( 1, 0, 0, 128, false, [] ) ) );
	}

	public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync( PlanCheckoutRequest request, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_checkout" );
		return Task.FromResult( PdmResult<CheckoutPlanDto>.Success( new CheckoutPlanDto( "digest-checkout", request.EntryIds ?? [], request.EntryIds ?? [], [], [], [] ) ) );
	}

	public Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync( ExecuteCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_checkout" );
		return Task.FromResult( PdmResult<CheckoutOutcomeDto>.Success( new CheckoutOutcomeDto( command.EntryIds ?? [], 0, 0, 0 ) ) );
	}

	public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync( PlanUnCheckoutRequest request, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_uncheckout" );
		return Task.FromResult( PdmResult<UnCheckoutPlanDto>.Success( new UnCheckoutPlanDto( "digest-uncheckout", request.EntryIds, [], [] ) ) );
	}

	public Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync( ExecuteUnCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_uncheckout" );
		return Task.FromResult( PdmResult<UnCheckoutOutcomeDto>.Success( new UnCheckoutOutcomeDto( command.EntryIds, 0, 0 ) ) );
	}

	public Task<PdmResult<CommitPlanDto>> PlanCommitAsync( PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_commit" );
		return Task.FromResult( PdmResult<CommitPlanDto>.Success( new CommitPlanDto( "digest-commit", request.LocalPaths ?? [], request.EntryIds ?? [], [], [], 0 ) ) );
	}

	public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync( ExecuteCommitCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_commit" );
		return Task.FromResult( PdmResult<CommitOutcomeDto>.Success( new CommitOutcomeDto( 1, 1, 0, 0, 64, command.LocalPaths ?? [] ) ) );
	}

	public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync( PlanLogicalDeleteRequest request, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_logical_delete" );
		return Task.FromResult( PdmResult<DeletePlanDto>.Success( new DeletePlanDto( "digest-logical-delete", request.EntryIds, [] ) ) );
	}

	public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync( ExecuteLogicalDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_logical_delete" );
		return Task.FromResult( PdmResult<DeleteOutcomeDto>.Success( new DeleteOutcomeDto( command.EntryIds, 0 ) ) );
	}

	public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync( PlanRestoreRequest request, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_restore_deleted" );
		return Task.FromResult( PdmResult<RestorePlanDto>.Success( new RestorePlanDto( "digest-restore", request.EntryIds ?? [], request.DirectoryId, request.Recursive ) ) );
	}

	public Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync( ExecuteRestoreCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_restore_deleted" );
		return Task.FromResult( PdmResult<RestoreOutcomeDto>.Success( new RestoreOutcomeDto( command.EntryIds ?? [], 0 ) ) );
	}

	public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync( PlanPermanentDeleteRequest request, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_permanent_delete" );
		return Task.FromResult( PdmResult<PermanentDeletePlanDto>.Success( new PermanentDeletePlanDto( "digest-perm-delete", request.EntryIds, true, true ) ) );
	}

	public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync( ExecutePermanentDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_permanent_delete" );
		return Task.FromResult( PdmResult<DeleteOutcomeDto>.Success( new DeleteOutcomeDto( command.EntryIds, 0, IsPermanent: true ) ) );
	}

	public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync( PlanVersionDownloadRequest request, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_version_download" );
		return Task.FromResult( PdmResult<VersionDownloadPlanDto>.Success( new VersionDownloadPlanDto( "digest-ver-dl", request.VersionIds, request.Target, [], [], 0 ) ) );
	}

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync( ExecuteDownloadVersionsCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_download_versions" );
		return Task.FromResult( PdmResult<DownloadOutcomeDto>.Success( new DownloadOutcomeDto( command.VersionIds.Count, 0, 0, 0, false, [] ) ) );
	}

	public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync( UploadPreviewImageCommand command, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.upload_preview" );
		return Task.FromResult( PdmResult<PreviewUploadOutcomeDto>.Success( new PreviewUploadOutcomeDto( command.VersionId, true, command.ImageBytes?.Length ?? 0 ) ) );
	}

	public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync( PlanLocalDeleteRequest request, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.plan_local_delete" );
		return Task.FromResult( PdmResult<LocalDeletePlanDto>.Success( new LocalDeletePlanDto( "digest-local-delete", request.LocalPaths, [] ) ) );
	}

	public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync( ExecuteLocalDeleteCommand command, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_local_delete" );
		return Task.FromResult( PdmResult<LocalDeleteOutcomeDto>.Success( new LocalDeleteOutcomeDto( command.LocalPaths, 0 ) ) );
	}

	public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync( IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.execute_resume_download" );
		return Task.FromResult( PdmResult<DownloadOutcomeDto>.Success( new DownloadOutcomeDto( 0, 0, 0, 0, false, [] ) ) );
	}

	public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default )
	{
		InvokedOperations.Add( "pdm.clear_resumable_download" );
		return Task.FromResult( PdmResult.Success() );
	}

	public bool PrepareForShutdown()
	{
		PrepareForShutdownCalled = true;
		return false;
	}

	public Task WaitActiveCommitCleanupAsync( TimeSpan timeout ) => Task.CompletedTask;
}
