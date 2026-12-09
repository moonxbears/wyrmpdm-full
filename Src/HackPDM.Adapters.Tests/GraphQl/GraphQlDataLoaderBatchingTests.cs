using System.Text.Json;

using HackPDM.Adapters.GraphQl;

using HotChocolate;
using HotChocolate.Execution;

using Microsoft.Extensions.DependencyInjection;

namespace HackPDM.Adapters.Tests.GraphQl;

public sealed class GraphQlDataLoaderBatchingTests
{
	[Fact]
	public async Task EntryResolvers_BatchAcrossEntries_EliminatingNPlusOneRpcs()
	{
		CountingBatchReadClient reads = new( entryCount: 5 );
		CountingBatchGraphService graph = new();

		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithSessionContext( new FakeSessionContext() )
			.WithReadClient( reads )
			.WithWorkflowService( new FakeWorkflowService() )
			.WithGraphService( graph )
			.Build();

		ServiceCollection services = new();
		IRequestExecutor executor = await services.AddWyrmPdmGraphQl( host ).BuildRequestExecutorAsync();

		IExecutionResult result = await executor.ExecuteAsync(
			"""
			query {
			  entries(directoryId: 1) {
			    entries {
			      id
			      name
			      size
			      history { versionId revision }
			      parents { entryId }
			      children { entryId }
			      properties { name value }
			      latestVersion { versionId revision }
			      dependencyGraph(direction: CHILDREN) {
			        roots
			        nodes { id name }
			        edges { parent child }
			      }
			    }
			  }
			}
			""" );

		IOperationResult opResult = Assert.IsAssignableFrom<IOperationResult>( result );
		Assert.Empty( opResult.Errors ?? [] );

		// Zero per-entry single-item detail calls
		Assert.Equal( 0, reads.SingleDetailCallCount );

		// Exactly ONE batch call for all 5 entries across history/parents/children/properties
		Assert.Equal( 1, reads.BatchDetailsCallCount );
		Assert.Equal( 5, reads.LastBatchEntryIds.Count );

		// Exactly ONE batch call for all 5 latestVersionIds
		Assert.Equal( 1, reads.BatchVersionsCallCount );
		Assert.Equal( 5, reads.LastBatchVersionIds.Count );

		// Exactly ONE batched graph call for all 5 entries, and each entry receives its sliced subgraph
		Assert.Equal( 1, graph.LoadCallCount );
		Assert.Equal( 5, graph.LastBatchEntryIds.Count );

		using JsonDocument doc = JsonDocument.Parse( opResult.ToJson() );
		string json = JsonSerializer.Serialize( doc.RootElement );
		Assert.Contains( "\"roots\":[1]", json, StringComparison.Ordinal );
		Assert.Contains( "\"roots\":[5]", json, StringComparison.Ordinal );
	}

	private sealed class CountingBatchReadClient( int entryCount ) : IPdmReadClient
	{
		private readonly FakeReadClient _inner = new();

		public int SingleDetailCallCount { get; private set; }
		public int BatchDetailsCallCount { get; private set; }
		public int BatchVersionsCallCount { get; private set; }
		public IReadOnlyList<int> LastBatchEntryIds { get; private set; } = [];
		public IReadOnlyList<int> LastBatchVersionIds { get; private set; } = [];

		public IOdooReadOnlyGateway ReadOnlyGateway => _inner.ReadOnlyGateway;
		public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default ) => _inner.ProbeServerAsync( query, ct );
		public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default ) => _inner.GetSessionStatusAsync( ct );
		public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default ) => _inner.GetLookupTablesAsync( query, ct );
		public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default ) => _inner.IsCurrentUserPdmAdminAsync( ct );
		public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.GetDirectoryTreeAsync( query, progress, ct );
		public Task<PdmResult<IReadOnlyList<DirectorySummaryDto>>> FindDirectoriesAsync( FindDirectoriesQuery query, CancellationToken ct = default ) => _inner.FindDirectoriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<int>>> GetDirectoryEntryIdsAsync( DirectoryEntryIdsQuery query, CancellationToken ct = default ) => _inner.GetDirectoryEntryIdsAsync( query, ct );

		public Task<PdmResult<EntryListPageDto>> ListDirectoryEntriesAsync( ListEntriesQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			EntryDto[] items = Enumerable.Range( 1, entryCount )
				.Select( i => new EntryDto(
					Name: $"part_{i}.sldprt",
					FullName: $"root\\part_{i}.sldprt",
					Extension: "sldprt",
					FileTypeName: "SolidWorks Part",
					CategoryName: "Parts",
					CheckoutUserName: null,
					LocalPath: null,
					EntryId: i,
					DirectoryId: 1,
					LatestVersionId: 100 + i,
					Revision: 1,
					SizeBytes: 1024 * i,
					Checksum: "abc",
					LocalDate: null,
					RemoteDate: null,
					Status: FileStatus.Ok,
					Deleted: false,
					LocalOnly: false,
					CheckedOutToCurrentUser: false ) )
				.ToArray();

			return Task.FromResult( PdmResult<EntryListPageDto>.Success( new EntryListPageDto( items, items.Length, 0, 0 ) ) );
		}

		public Task<PdmResult<EntryDto?>> RefreshEntryStatusAsync( RefreshEntryQuery query, CancellationToken ct = default ) => _inner.RefreshEntryStatusAsync( query, ct );

		public Task<PdmResult<IReadOnlyList<VersionHistoryDto>>> GetEntryHistoryAsync( EntryDetailQuery query, CancellationToken ct = default )
		{
			SingleDetailCallCount++;
			return _inner.GetEntryHistoryAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryParentsAsync( EntryDetailQuery query, CancellationToken ct = default )
		{
			SingleDetailCallCount++;
			return _inner.GetEntryParentsAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryChildrenAsync( EntryDetailQuery query, CancellationToken ct = default )
		{
			SingleDetailCallCount++;
			return _inner.GetEntryChildrenAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyList<VersionPropertyDto>>> GetEntryPropertiesAsync( EntryDetailQuery query, CancellationToken ct = default )
		{
			SingleDetailCallCount++;
			return _inner.GetEntryPropertiesAsync( query, ct );
		}

		public Task<PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>> GetVersionsBatchAsync( IReadOnlyList<int> versionIds, CancellationToken ct = default )
		{
			BatchVersionsCallCount++;
			LastBatchVersionIds = [ .. versionIds ];
			Dictionary<int, VersionDetailDto> dict = versionIds.ToDictionary(
				id => id,
				id => new VersionDetailDto( id, id - 100, $"part_{id - 100}.sldprt", 1, 1024, "abc", null, null, "root", false, null ) );
			return Task.FromResult( PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>.Success( dict ) );
		}

		public Task<PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>> GetEntryDetailsBatchAsync( BatchEntryDetailsQuery query, CancellationToken ct = default )
		{
			BatchDetailsCallCount++;
			LastBatchEntryIds = [ .. query.EntryIds ];
			Dictionary<int, EntryDetailsBundleDto> dict = query.EntryIds.ToDictionary(
				id => id,
				id => new EntryDetailsBundleDto(
					id,
					[ new VersionHistoryDto( 100 + id, id, $"part_{id}.sldprt", 1, id, 1024, "abc", null, "alice", null, $"root\\part_{id}.sldprt", "root", false ) ],
					[],
					[],
					[ new VersionPropertyDto( id, "Material", "Steel", PropertyType.Text ) ] ) );
			return Task.FromResult( PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>.Success( dict ) );
		}

		public Task<PdmResult<SearchResultsDto>> SearchEntriesAsync( SearchEntriesQuery query, CancellationToken ct = default ) => _inner.SearchEntriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<SearchablePropertyDto>>> GetSearchablePropertiesAsync( CancellationToken ct = default ) => _inner.GetSearchablePropertiesAsync( ct );
		public Task<PdmResult<PreviewImageDto?>> GetPreviewImageAsync( PreviewImageQuery query, CancellationToken ct = default ) => _inner.GetPreviewImageAsync( query, ct );
		public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default ) => _inner.OpenVersionContentStreamAsync( query, ct );
		public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default ) => _inner.GetResumableDownloadAsync( ct );
	}

	private sealed class CountingBatchGraphService : IDependencyGraphService
	{
		public int LoadCallCount { get; private set; }
		public IReadOnlyList<int> LastBatchEntryIds { get; private set; } = [];

		public Task<PdmResult<DependencyGraph>> LoadAsync( IReadOnlyList<int> entryIds, GraphDirection direction, CancellationToken ct = default )
		{
			LoadCallCount++;
			LastBatchEntryIds = [ .. entryIds ];
			List<GraphNode> nodes = [];
			List<GraphEdge> edges = [];
			foreach( int id in entryIds )
			{
				nodes.Add( new GraphNode( id, $"part_{id}.sldprt", "sldprt", 1024, "Parts", 100 + id, false, false, $"root\\part_{id}.sldprt" ) );
				int childId = 1000 + id;
				nodes.Add( new GraphNode( childId, $"sub_{id}.sldprt", "sldprt", 512, "Parts", 200 + id, false, false, $"root\\sub_{id}.sldprt" ) );
				edges.Add( new GraphEdge( id, childId ) );
			}
			return Task.FromResult( PdmResult<DependencyGraph>.Success( new DependencyGraph( entryIds, nodes, edges, false ) ) );
		}
	}
}
