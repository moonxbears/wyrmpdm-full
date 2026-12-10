using System.IO.Pipelines;
using System.Text.Json;

using HackPDM.Adapters.Mcp;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HackPDM.Adapters.Tests.Policy;

public sealed class Order2AdapterParityTests
{
	[Fact]
	public async Task P0_3_PolicyGuard_RejectsDeleteUnmodifiedLocalFiles_AndForceOtherMachine_AcrossActiveAdapterHosts()
	{
		PdmExecutionPolicy denyDestructive = PdmExecutionPolicy.HeadlessSafeDefault with { RequirePlanConfirmationToken = false };
		PdmExecutionPolicy allowDestructive = PdmExecutionPolicy.HeadlessSafeDefault with { AllowDestructive = true, RequirePlanConfirmationToken = false };

		// 1. PolicyGuardedWorkflowService (Core / WyrmPdmClient)
		{
			FakeSessionContext session = new( denyDestructive );
			SpyWorkflowService wf = new();
			PolicyGuardedWorkflowService guarded = new( wf, session, new PdmPolicyGate(), new CompositeOperationCatalog() );

			PdmResult<DeleteOutcomeDto> delDenied = await guarded.ExecuteLogicalDeleteAsync(
				new ExecuteLogicalDeleteCommand( [ 1 ], ExpectedPlanDigest: "digest-del", DeleteUnmodifiedLocalFiles: true ) );
			Assert.False( delDenied.IsSuccess );
			Assert.Equal( PdmErrorCode.PolicyDenied, delDenied.Error?.Code );

			PdmResult<UnCheckoutOutcomeDto> uncoDenied = await guarded.ExecuteUnCheckoutAsync(
				new ExecuteUnCheckoutCommand( [ 2 ], ExpectedPlanDigest: "digest-unco", ForceOtherMachine: true ) );
			Assert.False( uncoDenied.IsSuccess );
			Assert.Equal( PdmErrorCode.PolicyDenied, uncoDenied.Error?.Code );
			Assert.Empty( wf.InvokedOperations );

			session.Policy = allowDestructive;
			PdmResult<DeleteOutcomeDto> delOk = await guarded.ExecuteLogicalDeleteAsync(
				new ExecuteLogicalDeleteCommand( [ 1 ], ExpectedPlanDigest: "digest-del", DeleteUnmodifiedLocalFiles: true ) );
			Assert.True( delOk.IsSuccess );
			Assert.True( wf.LastLogicalDelete?.DeleteUnmodifiedLocalFiles );

			PdmResult<UnCheckoutOutcomeDto> uncoOk = await guarded.ExecuteUnCheckoutAsync(
				new ExecuteUnCheckoutCommand( [ 2 ], ExpectedPlanDigest: "digest-unco", ForceOtherMachine: true ) );
			Assert.True( uncoOk.IsSuccess );
			Assert.True( wf.LastUnCheckout?.ForceOtherMachine );
		}

		// 2. MCP (McpToolExecutor)
		{
			FakeSessionContext session = new( allowDestructive );
			SpyWorkflowService wf = new();
			await using McpHarness mcp = await McpHarness.StartAsync( session, new SpyReadClient(), wf, denyDestructive );

			CallToolResult delDenied = await mcp.Client.CallToolAsync(
				"pdm_execute_logical_delete",
				new Dictionary<string, object?> {
					[ "entryIds" ] = new[] { 1 },
					[ "expectedPlanDigest" ] = "digest-del",
					[ "deleteUnmodifiedLocalFiles" ] = true,
				} );
			Assert.True( delDenied.IsError );
			McpErrorPayload? delErr = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( delDenied.Content ) ).Text,
				McpJsonContext.Default.McpErrorPayload );
			Assert.Equal( "policy_denied", delErr?.Code );

			CallToolResult uncoDenied = await mcp.Client.CallToolAsync(
				"pdm_execute_uncheckout",
				new Dictionary<string, object?> {
					[ "entryIds" ] = new[] { 2 },
					[ "expectedPlanDigest" ] = "digest-unco",
					[ "forceOtherMachine" ] = true,
				} );
			Assert.True( uncoDenied.IsError );
			McpErrorPayload? uncoErr = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( uncoDenied.Content ) ).Text,
				McpJsonContext.Default.McpErrorPayload );
			Assert.Equal( "policy_denied", uncoErr?.Code );
			Assert.Empty( wf.InvokedOperations );
		}
	}

	[Fact]
	public async Task TrailingOptionalDtoFields_PropagateAcrossWyrmPdmClient_AndMcp()
	{
		PdmExecutionPolicy fullPolicy = PdmExecutionPolicy.DesktopDefault with { RequirePlanConfirmationToken = false };
		FakeSessionContext session = new( fullPolicy );
		SpyReadClient reads = new();
		SpyWorkflowService wf = new();

		// 1. WyrmPdmClient
		{
			PdmAdapterHost host = CreateHost( session, reads, wf, fullPolicy );
			await using IWyrmPdmClient client = WyrmPdmClient.FromHost( host, "sdk-tester" );

			SessionStatusDto st = ( await client.Vault.GetSessionStatusAsync() ).GetValueOrThrow();
			Assert.True( st.IsPdmAdmin );
			Assert.True( st.CredentialStoreDegraded );

			DirectoryTreeNodeDto tree = ( await client.Vault.GetDirectoryTreeAsync( new DirectoryTreeQuery( IncludeDeleted: true ) ) ).GetValueOrThrow();
			Assert.True( reads.LastTreeQuery?.IncludeDeleted );
			Assert.True( tree.Children[ 0 ].IsDeleted );

			EntryListPageDto page = ( await client.Vault.ListDirectoryEntriesAsync( new ListEntriesQuery( DirectoryId: 10, IncludeDeleted: true ) ) ).GetValueOrThrow();
			Assert.Equal( 77, page.Entries[ 0 ].CheckoutNodeId );
			Assert.Equal( "WS-CAD-02", page.Entries[ 0 ].CheckoutNodeName );

			await client.Vault.SearchEntriesAsync( new SearchEntriesQuery( PresentLocally: true, AllVersions: true ) );
			Assert.True( reads.LastSearchQuery?.PresentLocally );
			Assert.True( reads.LastSearchQuery?.AllVersions );

			UnCheckoutOutcomeDto unco = ( await client.Workflows.ExecuteUnCheckoutAsync( new ExecuteUnCheckoutCommand( [ 5 ] ) ) ).GetValueOrThrow();
			Assert.Equal( 2, unco.FailedCount );

			RestoreOutcomeDto restore = ( await client.Workflows.ExecuteRestoreDeletedAsync( new ExecuteRestoreCommand( DirectoryIds: [ 201, 202 ] ) ) ).GetValueOrThrow();
			Assert.Equal( [ 201, 202 ], restore.RestoredDirectoryIds );
			Assert.Equal( 2, restore.RestoredDirectoryCount );
		}

		// 2. MCP
		{
			reads.ResetQueries();
			await using McpHarness mcp = await McpHarness.StartAsync( session, reads, wf, fullPolicy );

			CallToolResult stRes = await mcp.Client.CallToolAsync( "pdm_session_status" );
			SessionStatusDto? st = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( stRes.Content ) ).Text,
				PdmContractsJsonContext.Default.SessionStatusDto );
			Assert.True( st?.IsPdmAdmin );
			Assert.True( st?.CredentialStoreDegraded );

			CallToolResult treeRes = await mcp.Client.CallToolAsync(
				"pdm_directory_tree",
				new Dictionary<string, object?> { [ "includeDeleted" ] = true } );
			DirectoryTreeNodeDto? tree = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( treeRes.Content ) ).Text,
				PdmContractsJsonContext.Default.DirectoryTreeNodeDto );
			Assert.True( reads.LastTreeQuery?.IncludeDeleted );
			Assert.True( tree?.Children[ 0 ].IsDeleted );

			CallToolResult entriesRes = await mcp.Client.CallToolAsync(
				"pdm_list_entries",
				new Dictionary<string, object?> { [ "directoryId" ] = 10, [ "includeDeleted" ] = true } );
			EntryListPageDto? entries = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( entriesRes.Content ) ).Text,
				PdmContractsJsonContext.Default.EntryListPageDto );
			Assert.Equal( 77, entries?.Entries[ 0 ].CheckoutNodeId );
			Assert.Equal( "WS-CAD-02", entries?.Entries[ 0 ].CheckoutNodeName );

			await mcp.Client.CallToolAsync(
				"pdm_search_entries",
				new Dictionary<string, object?> { [ "presentLocally" ] = true, [ "allVersions" ] = true } );
			Assert.True( reads.LastSearchQuery?.PresentLocally );
			Assert.True( reads.LastSearchQuery?.AllVersions );

			CallToolResult uncoRes = await mcp.Client.CallToolAsync(
				"pdm_execute_uncheckout",
				new Dictionary<string, object?> { [ "entryIds" ] = new[] { 5 } } );
			UnCheckoutOutcomeDto? unco = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( uncoRes.Content ) ).Text,
				PdmContractsJsonContext.Default.UnCheckoutOutcomeDto );
			Assert.Equal( 2, unco?.FailedCount );

			CallToolResult restoreRes = await mcp.Client.CallToolAsync(
				"pdm_execute_restore_deleted",
				new Dictionary<string, object?> { [ "directoryIds" ] = new[] { 201, 202 } } );
			RestoreOutcomeDto? restore = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( restoreRes.Content ) ).Text,
				PdmContractsJsonContext.Default.RestoreOutcomeDto );
			Assert.Equal( [ 201, 202 ], restore?.RestoredDirectoryIds );
			Assert.Equal( 2, restore?.RestoredDirectoryCount );
		}
	}

	private static PdmAdapterHost CreateHost(
		FakeSessionContext session,
		SpyReadClient reads,
		SpyWorkflowService wf,
		PdmExecutionPolicy policy )
	{
		return new PdmAdapterHostBuilder()
			.WithPolicy( policy )
			.WithSessionContext( session )
			.WithReadClient( reads )
			.WithWorkflowService( wf )
			.Build();
	}

	private sealed class SpyReadClient : IPdmReadClient
	{
		private readonly FakeReadClient _inner = new();
		public DirectoryTreeQuery? LastTreeQuery { get; private set; }
		public SearchEntriesQuery? LastSearchQuery { get; private set; }

		public void ResetQueries()
		{
			this.LastTreeQuery = null;
			this.LastSearchQuery = null;
		}

		public IOdooReadOnlyGateway ReadOnlyGateway => this._inner.ReadOnlyGateway;

		public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default )
		{
			return this._inner.ProbeServerAsync( query, ct );
		}

		public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default )
		{
			return Task.FromResult( PdmResult<SessionStatusDto>.Success(
				new SessionStatusDto( true, 42, "alice", "pdm", "https://odoo.test", 7, "NODE", 1, "C:\\vault", "C:\\temp",
					VersionMismatchMessage: null, IsPdmAdmin: true, CredentialStoreDegraded: true ) ) );
		}

		public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default )
		{
			return this._inner.GetLookupTablesAsync( query, ct );
		}

		public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default )
		{
			return Task.FromResult( PdmResult<bool>.Success( true ) );
		}

		public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			this.LastTreeQuery = query;
			DirectoryTreeNodeDto tree = new(
				1, "root", "root", null, 1,
				[ new DirectoryTreeNodeDto( 2, "deleted_dir", "root\\deleted_dir", 1, 0, [], IsDeleted: true ) ],
				IsDeleted: false );
			return Task.FromResult( PdmResult<DirectoryTreeNodeDto>.Success( tree ) );
		}

		public Task<PdmResult<IReadOnlyList<DirectorySummaryDto>>> FindDirectoriesAsync( FindDirectoriesQuery query, CancellationToken ct = default )
		{
			return this._inner.FindDirectoriesAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyList<int>>> GetDirectoryEntryIdsAsync( DirectoryEntryIdsQuery query, CancellationToken ct = default )
		{
			return this._inner.GetDirectoryEntryIdsAsync( query, ct );
		}

		public Task<PdmResult<EntryListPageDto>> ListDirectoryEntriesAsync( ListEntriesQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			EntryDto entry = new(
				"part.sldprt", "root\\part.sldprt", ".sldprt", "Part", "CAD", "bob", "C:\\vault\\part.sldprt",
				EntryId: 100, DirectoryId: 10, LatestVersionId: 200, Revision: 3, SizeBytes: 1024, Checksum: "abc",
				LocalDate: null, RemoteDate: null, Status: FileStatus.Co, Deleted: false, LocalOnly: false,
				CheckedOutToCurrentUser: false, CheckoutNodeId: 77, CheckoutNodeName: "WS-CAD-02" );
			return Task.FromResult( PdmResult<EntryListPageDto>.Success( new EntryListPageDto( [ entry ], 1, 0, 1 ) ) );
		}

		public Task<PdmResult<EntryDto?>> RefreshEntryStatusAsync( RefreshEntryQuery query, CancellationToken ct = default )
		{
			return this._inner.RefreshEntryStatusAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyList<VersionHistoryDto>>> GetEntryHistoryAsync( EntryDetailQuery query, CancellationToken ct = default )
		{
			return this._inner.GetEntryHistoryAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryParentsAsync( EntryDetailQuery query, CancellationToken ct = default )
		{
			return this._inner.GetEntryParentsAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryChildrenAsync( EntryDetailQuery query, CancellationToken ct = default )
		{
			return this._inner.GetEntryChildrenAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyList<VersionPropertyDto>>> GetEntryPropertiesAsync( EntryDetailQuery query, CancellationToken ct = default )
		{
			return this._inner.GetEntryPropertiesAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>> GetVersionsBatchAsync( IReadOnlyList<int> versionIds, CancellationToken ct = default )
		{
			return this._inner.GetVersionsBatchAsync( versionIds, ct );
		}

		public Task<PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>> GetEntryDetailsBatchAsync( BatchEntryDetailsQuery query, CancellationToken ct = default )
		{
			return this._inner.GetEntryDetailsBatchAsync( query, ct );
		}

		public Task<PdmResult<SearchResultsDto>> SearchEntriesAsync( SearchEntriesQuery query, CancellationToken ct = default )
		{
			this.LastSearchQuery = query;
			return Task.FromResult( PdmResult<SearchResultsDto>.Success( new SearchResultsDto( [], 0, false ) ) );
		}

		public Task<PdmResult<IReadOnlyList<SearchablePropertyDto>>> GetSearchablePropertiesAsync( CancellationToken ct = default )
		{
			return this._inner.GetSearchablePropertiesAsync( ct );
		}

		public Task<PdmResult<PreviewImageDto?>> GetPreviewImageAsync( PreviewImageQuery query, CancellationToken ct = default )
		{
			return this._inner.GetPreviewImageAsync( query, ct );
		}

		public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default )
		{
			return this._inner.OpenVersionContentStreamAsync( query, ct );
		}

		public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default )
		{
			return this._inner.GetResumableDownloadAsync( ct );
		}
	}

	private sealed class SpyWorkflowService : IPdmWorkflowService
	{
		private readonly FakeWorkflowService _inner = new();
		public IReadOnlyList<string> InvokedOperations => this._inner.InvokedOperations;
		public ExecuteLogicalDeleteCommand? LastLogicalDelete { get; private set; }
		public ExecuteUnCheckoutCommand? LastUnCheckout { get; private set; }
		public IPdmOperationLock OperationLock => this._inner.OperationLock;
		public bool HasActiveCommit => this._inner.HasActiveCommit;

		public Task<PdmResult<SessionStatusDto>> SignInAsync( SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.SignInAsync( command, progress, ct );
		}

		public Task<PdmResult> SignOutAsync( CancellationToken ct = default )
		{
			return this._inner.SignOutAsync( ct );
		}

		public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync( PlanGetLatestRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanGetLatestAsync( request, ct );
		}

		public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync( ExecuteGetLatestCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteGetLatestAsync( command, progress, pause, ct );
		}

		public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync( PlanCheckoutRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanCheckoutAsync( request, ct );
		}

		public Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync( ExecuteCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteCheckoutAsync( command, progress, pause, ct );
		}

		public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync( PlanUnCheckoutRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanUnCheckoutAsync( request, ct );
		}

		public async Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync( ExecuteUnCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			this.LastUnCheckout = command;
			await this._inner.ExecuteUnCheckoutAsync( command, progress, ct ).ConfigureAwait( false );
			return PdmResult<UnCheckoutOutcomeDto>.Success( new UnCheckoutOutcomeDto( command.EntryIds, 0, 0, FailedCount: 2 ) );
		}

		public Task<PdmResult<CommitPlanDto>> PlanCommitAsync( PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.PlanCommitAsync( request, progress, ct );
		}

		public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync( ExecuteCommitCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteCommitAsync( command, progress, pause, ct );
		}

		public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync( PlanLogicalDeleteRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanLogicalDeleteAsync( request, ct );
		}

		public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync( ExecuteLogicalDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			this.LastLogicalDelete = command;
			return this._inner.ExecuteLogicalDeleteAsync( command, progress, ct );
		}

		public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync( PlanRestoreRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanRestoreDeletedAsync( request, ct );
		}

		public async Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync( ExecuteRestoreCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			await this._inner.ExecuteRestoreDeletedAsync( command, progress, ct ).ConfigureAwait( false );
			IReadOnlyList<int> dirIds = command.DirectoryIds ?? [];
			return PdmResult<RestoreOutcomeDto>.Success(
				new RestoreOutcomeDto( command.EntryIds ?? [], 0, RestoredDirectoryIds: dirIds, RestoredDirectoryCount: dirIds.Count ) );
		}

		public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync( PlanPermanentDeleteRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanPermanentDeleteAsync( request, ct );
		}

		public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync( ExecutePermanentDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.ExecutePermanentDeleteAsync( command, progress, ct );
		}

		public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync( PlanVersionDownloadRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanVersionDownloadAsync( request, ct );
		}

		public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync( ExecuteDownloadVersionsCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteDownloadVersionsAsync( command, progress, pause, ct );
		}

		public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync( UploadPreviewImageCommand command, CancellationToken ct = default )
		{
			return this._inner.UploadPreviewImageAsync( command, ct );
		}

		public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync( PlanLocalDeleteRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanLocalDeleteAsync( request, ct );
		}

		public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync( ExecuteLocalDeleteCommand command, CancellationToken ct = default )
		{
			return this._inner.ExecuteLocalDeleteAsync( command, ct );
		}

		public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync( IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteResumeDownloadAsync( progress, pause, ct );
		}

		public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default )
		{
			return this._inner.ClearResumableDownloadAsync( ct );
		}

		public bool PrepareForShutdown()
		{
			return this._inner.PrepareForShutdown();
		}

		public Task WaitActiveCommitCleanupAsync( TimeSpan timeout )
		{
			return this._inner.WaitActiveCommitCleanupAsync( timeout );
		}
	}

	private sealed class McpHarness : IAsyncDisposable
	{
		private readonly PdmAdapterHost _host;
		private readonly ServiceProvider _sp;
		private readonly CancellationTokenSource _serverCts;
		private readonly Task _serverRunTask;
		public McpClient Client { get; }

		private McpHarness(
			PdmAdapterHost host,
			ServiceProvider sp,
			CancellationTokenSource serverCts,
			Task serverRunTask,
			McpClient client )
		{
			this._host = host;
			this._sp = sp;
			this._serverCts = serverCts;
			this._serverRunTask = serverRunTask;
			this.Client = client;
		}

		public static async Task<McpHarness> StartAsync(
			FakeSessionContext session,
			IPdmReadClient reads,
			IPdmWorkflowService workflow,
			PdmExecutionPolicy serverPolicy )
		{
			PdmAdapterHost host = new PdmAdapterHostBuilder()
				.WithPolicy( serverPolicy )
				.WithSessionContext( session )
				.WithReadClient( reads )
				.WithWorkflowService( workflow )
				.Build();

			Pipe clientToServer = new();
			Pipe serverToClient = new();

			ServiceCollection services = new();
			services
				.AddMcpServer()
				.WithStreamServerTransport( clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream() )
				.ConfigureWyrmPdmMcpServer( host, serverPolicy, "mcp-parity-test" );

			ServiceProvider sp = services.BuildServiceProvider();
			ModelContextProtocol.Server.McpServer server = sp.GetRequiredService<ModelContextProtocol.Server.McpServer>();

			CancellationTokenSource serverCts = new();
			Task serverRunTask = server.RunAsync( serverCts.Token );

			McpClient client = await McpClient.CreateAsync(
				new StreamClientTransport( clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream(), NullLoggerFactory.Instance ),
				loggerFactory: NullLoggerFactory.Instance,
				cancellationToken: CancellationToken.None );

			return new McpHarness( host, sp, serverCts, serverRunTask, client );
		}

		public async ValueTask DisposeAsync()
		{
			await this.Client.DisposeAsync().ConfigureAwait( false );
			await this._serverCts.CancelAsync().ConfigureAwait( false );
			try {
				await this._serverRunTask.ConfigureAwait( false );
			} catch( OperationCanceledException ) {
			}
			this._serverCts.Dispose();
			await this._sp.DisposeAsync().ConfigureAwait( false );
			await this._host.DisposeAsync().ConfigureAwait( false );
		}
	}
}