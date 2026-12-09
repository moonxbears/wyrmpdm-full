using System.Security.Cryptography;
using System.Text;

using Google.Protobuf;

using Grpc.Core;

using HackPDM.Adapters.Grpc.V1;
using ProtoV1 = HackPDM.Adapters.Grpc.V1;

namespace HackPDM.Adapters.Tests.Grpc;

public sealed class GrpcServicesIntegrationTests
{
	[Fact]
	public async Task DownloadVersionContent_StreamsBoundedArrayPoolChunks_AndMatchesSha1()
	{
		byte[] payload = new byte[ ( 200 * 1024 ) + 137 ];
		Random.Shared.NextBytes( payload );
		string expectedSha1 = Convert.ToHexStringLower( SHA1.HashData( payload ) );

		StubReadClient reads = new()
		{
			OnOpenVersionContent = query => PdmResult<VersionContentStream>.Success(
				new VersionContentStream(
					query.VersionId,
					"assembly.sldasm",
					payload.LongLength,
					expectedSha1,
					new MemoryStream( payload, writable: false ) ) ),
		};

		await using GrpcTestHost host = await GrpcTestHost.StartAsync(
			new FakeSessionContext( PdmExecutionPolicy.DesktopDefault ),
			reads,
			new FakeWorkflowService() );

		PdmQueryService.PdmQueryServiceClient client = new( host.Channel );
		using AsyncServerStreamingCall<FileChunk> call = client.DownloadVersionContent( new VersionContentRequest
		{
			VersionId = 101,
			ChunkSizeBytes = 64 * 1024,
		} );

		using MemoryStream received = new();
		List<FileChunk> chunks = [];
		while( await call.ResponseStream.MoveNext( CancellationToken.None ) )
		{
			FileChunk chunk = call.ResponseStream.Current;
			chunks.Add( chunk );
			Assert.True( chunk.Data.Length <= 64 * 1024 );
			Assert.Equal( received.Position, chunk.Offset );
			Assert.Equal( payload.LongLength, chunk.TotalBytes );
			chunk.Data.WriteTo( received );
		}

		Assert.True( chunks.Count >= 4 );
		Assert.Equal( payload, received.ToArray() );
		Assert.Equal( expectedSha1, chunks[ ^1 ].Sha1WhenComplete );
		Assert.All( chunks.SkipLast( 1 ), static c => Assert.Equal( string.Empty, c.Sha1WhenComplete ) );
	}

	[Fact]
	public async Task PlanCheckout_ThenExecuteCheckout_StreamsProgressEventsAndFinalOutcome()
	{
		StreamingWorkflowDouble workflow = new();
		await using GrpcTestHost host = await GrpcTestHost.StartAsync(
			new FakeSessionContext( PdmExecutionPolicy.DesktopDefault ),
			new FakeReadClient(),
			workflow );

		ProtoV1.PdmWorkflowService.PdmWorkflowServiceClient client = new( host.Channel );

		ProtoV1.CheckoutPlan plan = await client.PlanCheckoutAsync( new ProtoV1.PlanCheckoutRequest
		{
			EntryIds = { 10, 20 },
			IncludeDependencies = true,
		} );
		Assert.Equal( "digest-checkout", plan.PlanDigest );
		Assert.Equal( new[] { 10, 20 }, plan.TargetEntryIds );

		using AsyncServerStreamingCall<CheckoutOperationEvent> execCall = client.ExecuteCheckout( new ExecuteCheckoutRequest
		{
			EntryIds = { 10, 20 },
			DownloadLatestFirst = true,
			IncludeDependencies = true,
			ExpectedPlanDigest = plan.PlanDigest,
		} );

		List<ProgressEvent> progress = [];
		CheckoutOutcome? outcome = null;
		while( await execCall.ResponseStream.MoveNext( CancellationToken.None ) )
		{
			CheckoutOperationEvent msg = execCall.ResponseStream.Current;
			if( msg.PayloadCase == CheckoutOperationEvent.PayloadOneofCase.Progress )
				progress.Add( msg.Progress );
			else if( msg.PayloadCase == CheckoutOperationEvent.PayloadOneofCase.Outcome )
				outcome = msg.Outcome;
		}

		Assert.True( progress.Count >= 2 );
		Assert.NotNull( outcome );
		Assert.Equal( new[] { 10, 20 }, outcome!.CheckedOutEntryIds );
		Assert.Equal( 2, outcome.DownloadedCount );
	}

	[Fact]
	public async Task UploadPreviewImage_ClientStreaming_ReconstructsBytesAndCallsWorkflow()
	{
		StreamingWorkflowDouble workflow = new();
		await using GrpcTestHost host = await GrpcTestHost.StartAsync(
			new FakeSessionContext( PdmExecutionPolicy.DesktopDefault ),
			new FakeReadClient(),
			workflow );

		ProtoV1.PdmWorkflowService.PdmWorkflowServiceClient client = new( host.Channel );
		byte[] imageBytes = Encoding.UTF8.GetBytes( "FAKE-PNG-HEADER-0123456789ABCDEF" );

		using AsyncClientStreamingCall<PreviewChunk, PreviewUploadOutcome> call = client.UploadPreviewImage();
		await call.RequestStream.WriteAsync( new PreviewChunk { VersionId = 55, Data = ByteString.CopyFrom( imageBytes, 0, 12 ) } );
		await call.RequestStream.WriteAsync( new PreviewChunk { VersionId = 55, Data = ByteString.CopyFrom( imageBytes, 12, imageBytes.Length - 12 ) } );
		await call.RequestStream.CompleteAsync();

		PreviewUploadOutcome outcome = await call.ResponseAsync;
		Assert.True( outcome.Uploaded );
		Assert.Equal( 55, outcome.VersionId );
		Assert.Equal( imageBytes.Length, outcome.ByteLength );
		Assert.Equal( imageBytes, workflow.LastUploadedPreviewBytes );
	}

	[Fact]
	public async Task PdmGraphService_ReturnsReadOnlyDependencyGraph()
	{
		DependencyGraph expected = new(
			Roots: [ 1 ],
			Nodes:
			[
				new GraphNode( 1, "asm.sldasm", "sldasm", 2048, "Assemblies", 11, false, true, "root\\asm.sldasm" ) { CheckoutUser = "alice", Versions = 3 },
				new GraphNode( 2, "part.sldprt", "sldprt", 1024, "Parts", 22, false, false, "root\\part.sldprt" ) { Versions = 1 },
			],
			Edges: [ new GraphEdge( 1, 2 ) ],
			Truncated: false );

		StubGraphService graph = new( expected );
		await using GrpcTestHost host = await GrpcTestHost.StartAsync(
			new FakeSessionContext( PdmExecutionPolicy.ReadOnlyDefault ),
			new FakeReadClient(),
			new FakeWorkflowService(),
			graph: graph );

		PdmGraphService.PdmGraphServiceClient client = new( host.Channel );
		DependencyGraphReply reply = await client.GetDependencyGraphAsync( new DependencyGraphRequest
		{
			EntryIds = { 1 },
			Direction = GraphDirectionProto.GraphDirectionChildren,
		} );

		Assert.Equal( new[] { 1 }, reply.Roots );
		Assert.Equal( 2, reply.Nodes.Count );
		GraphEdgeMsg edge = Assert.Single( reply.Edges );
		Assert.Equal( 1, edge.Parent );
		Assert.Equal( 2, edge.Child );
		Assert.Equal( GraphDirection.Children, graph.LastDirection );
	}

	[Fact]
	public async Task PdmEventService_StreamsFilteredDomainEvents()
	{
		PdmEventStream eventStream = new();
		eventStream.Publish( PdmDomainEventKind.VaultFilesChanged, changedPaths: [ "part.sldprt" ] );
		eventStream.Publish( PdmDomainEventKind.OperationStarted, operationId: "op-1", operationName: "pdm.execute_checkout" );

		await using GrpcTestHost host = await GrpcTestHost.StartAsync(
			new FakeSessionContext( PdmExecutionPolicy.ReadOnlyDefault ),
			new FakeReadClient(),
			new FakeWorkflowService(),
			events: eventStream );

		PdmEventService.PdmEventServiceClient client = new( host.Channel );
		using CancellationTokenSource cts = new( TimeSpan.FromSeconds( 5 ) );
		using AsyncServerStreamingCall<DomainEvent> call = client.SubscribeEvents(
			new EventFilter
			{
				Kinds = { nameof( PdmDomainEventKind.OperationStarted ) },
				AfterSequence = 0,
			},
			cancellationToken: cts.Token );

		Assert.True( await call.ResponseStream.MoveNext( cts.Token ) );
		DomainEvent ev = call.ResponseStream.Current;
		Assert.Equal( nameof( PdmDomainEventKind.OperationStarted ), ev.Kind );
		Assert.Equal( "op-1", ev.OperationId );
		cts.Cancel();
	}

	private sealed class StubReadClient : IPdmReadClient
	{
		private readonly FakeReadClient _inner = new();
		public Func<ReadVersionContentQuery, PdmResult<VersionContentStream>>? OnOpenVersionContent { get; init; }
		public IOdooReadOnlyGateway ReadOnlyGateway => _inner.ReadOnlyGateway;
		public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default ) => _inner.ProbeServerAsync( query, ct );
		public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default ) => _inner.GetSessionStatusAsync( ct );
		public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default ) => _inner.GetLookupTablesAsync( query, ct );
		public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default ) => _inner.IsCurrentUserPdmAdminAsync( ct );
		public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.GetDirectoryTreeAsync( query, progress, ct );
		public Task<PdmResult<IReadOnlyList<DirectorySummaryDto>>> FindDirectoriesAsync( FindDirectoriesQuery query, CancellationToken ct = default ) => _inner.FindDirectoriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<int>>> GetDirectoryEntryIdsAsync( DirectoryEntryIdsQuery query, CancellationToken ct = default ) => _inner.GetDirectoryEntryIdsAsync( query, ct );
		public Task<PdmResult<EntryListPageDto>> ListDirectoryEntriesAsync( ListEntriesQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ListDirectoryEntriesAsync( query, progress, ct );
		public Task<PdmResult<EntryDto?>> RefreshEntryStatusAsync( RefreshEntryQuery query, CancellationToken ct = default ) => _inner.RefreshEntryStatusAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionHistoryDto>>> GetEntryHistoryAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryHistoryAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryParentsAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryParentsAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryChildrenAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryChildrenAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionPropertyDto>>> GetEntryPropertiesAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryPropertiesAsync( query, ct );
		public Task<PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>> GetVersionsBatchAsync( IReadOnlyList<int> versionIds, CancellationToken ct = default ) => _inner.GetVersionsBatchAsync( versionIds, ct );
		public Task<PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>> GetEntryDetailsBatchAsync( BatchEntryDetailsQuery query, CancellationToken ct = default ) => _inner.GetEntryDetailsBatchAsync( query, ct );
		public Task<PdmResult<SearchResultsDto>> SearchEntriesAsync( SearchEntriesQuery query, CancellationToken ct = default ) => _inner.SearchEntriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<SearchablePropertyDto>>> GetSearchablePropertiesAsync( CancellationToken ct = default ) => _inner.GetSearchablePropertiesAsync( ct );
		public Task<PdmResult<PreviewImageDto?>> GetPreviewImageAsync( PreviewImageQuery query, CancellationToken ct = default ) => _inner.GetPreviewImageAsync( query, ct );
		public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default )
			=> Task.FromResult( OnOpenVersionContent!( query ) );
		public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default ) => _inner.GetResumableDownloadAsync( ct );
	}

	private sealed class StreamingWorkflowDouble : IPdmWorkflowService
	{
		private readonly FakeWorkflowService _inner = new();
		public byte[]? LastUploadedPreviewBytes { get; private set; }
		public IPdmOperationLock OperationLock => _inner.OperationLock;
		public bool HasActiveCommit => _inner.HasActiveCommit;
		public Task<PdmResult<SessionStatusDto>> SignInAsync( SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.SignInAsync( command, progress, ct );
		public Task<PdmResult> SignOutAsync( CancellationToken ct = default ) => _inner.SignOutAsync( ct );
		public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync( Core.Contracts.PlanGetLatestRequest request, CancellationToken ct = default ) => _inner.PlanGetLatestAsync( request, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync( ExecuteGetLatestCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteGetLatestAsync( command, progress, pause, ct );
		public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync( Core.Contracts.PlanCheckoutRequest request, CancellationToken ct = default ) => _inner.PlanCheckoutAsync( request, ct );
		public async Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync( ExecuteCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			progress?.Report( new PdmProgressEvent( "op-co", "pdm.execute_checkout", PdmProgressKind.Started, Total: 2 ) );
			await Task.Delay( 10, ct ).ConfigureAwait( false );
			progress?.Report( new PdmProgressEvent( "op-co", "pdm.execute_checkout", PdmProgressKind.ItemProcessed, Processed: 2, Total: 2 ) );
			return PdmResult<CheckoutOutcomeDto>.Success( new CheckoutOutcomeDto( command.EntryIds ?? [], 2, 0, 0 ) );
		}
		public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync( Core.Contracts.PlanUnCheckoutRequest request, CancellationToken ct = default ) => _inner.PlanUnCheckoutAsync( request, ct );
		public Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync( ExecuteUnCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteUnCheckoutAsync( command, progress, ct );
		public Task<PdmResult<CommitPlanDto>> PlanCommitAsync( Core.Contracts.PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.PlanCommitAsync( request, progress, ct );
		public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync( ExecuteCommitCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteCommitAsync( command, progress, pause, ct );
		public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync( Core.Contracts.PlanLogicalDeleteRequest request, CancellationToken ct = default ) => _inner.PlanLogicalDeleteAsync( request, ct );
		public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync( ExecuteLogicalDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteLogicalDeleteAsync( command, progress, ct );
		public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync( Core.Contracts.PlanRestoreRequest request, CancellationToken ct = default ) => _inner.PlanRestoreDeletedAsync( request, ct );
		public Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync( ExecuteRestoreCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteRestoreDeletedAsync( command, progress, ct );
		public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync( Core.Contracts.PlanPermanentDeleteRequest request, CancellationToken ct = default ) => _inner.PlanPermanentDeleteAsync( request, ct );
		public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync( ExecutePermanentDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecutePermanentDeleteAsync( command, progress, ct );
		public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync( Core.Contracts.PlanVersionDownloadRequest request, CancellationToken ct = default ) => _inner.PlanVersionDownloadAsync( request, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync( ExecuteDownloadVersionsCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteDownloadVersionsAsync( command, progress, pause, ct );
		public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync( UploadPreviewImageCommand command, CancellationToken ct = default )
		{
			LastUploadedPreviewBytes = command.ImageBytes;
			return Task.FromResult( PdmResult<PreviewUploadOutcomeDto>.Success(
				new PreviewUploadOutcomeDto( command.VersionId, true, command.ImageBytes?.Length ?? 0 ) ) );
		}
		public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync( Core.Contracts.PlanLocalDeleteRequest request, CancellationToken ct = default ) => _inner.PlanLocalDeleteAsync( request, ct );
		public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync( ExecuteLocalDeleteCommand command, CancellationToken ct = default ) => _inner.ExecuteLocalDeleteAsync( command, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync( IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteResumeDownloadAsync( progress, pause, ct );
		public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default ) => _inner.ClearResumableDownloadAsync( ct );
		public bool PrepareForShutdown() => _inner.PrepareForShutdown();
		public Task WaitActiveCommitCleanupAsync( TimeSpan timeout ) => _inner.WaitActiveCommitCleanupAsync( timeout );
	}

	private sealed class StubGraphService( DependencyGraph graph ) : IDependencyGraphService
	{
		public GraphDirection LastDirection { get; private set; }
		public Task<PdmResult<DependencyGraph>> LoadAsync( IReadOnlyList<int> entryIds, GraphDirection direction, CancellationToken ct = default )
		{
			LastDirection = direction;
			return Task.FromResult( PdmResult<DependencyGraph>.Success( graph ) );
		}
	}
}
