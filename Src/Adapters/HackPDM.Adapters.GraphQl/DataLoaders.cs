using GreenDonut;

using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

namespace HackPDM.Adapters.GraphQl;

public sealed class EntryDetailsBatchDataLoader(
	IPdmReadClient reads,
	IBatchScheduler batchScheduler,
	DataLoaderOptions? options = null )
	: BatchDataLoader<int, EntryDetailsBundleDto>( batchScheduler, options ?? new DataLoaderOptions() )
{
	private readonly IPdmReadClient _reads = reads ?? throw new ArgumentNullException( nameof( reads ) );

	protected override async Task<IReadOnlyDictionary<int, EntryDetailsBundleDto>> LoadBatchAsync(
		IReadOnlyList<int> keys,
		CancellationToken cancellationToken )
	{
		if( keys.Count == 0 )
			return new Dictionary<int, EntryDetailsBundleDto>();

		PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>> result = await _reads.GetEntryDetailsBatchAsync(
			new BatchEntryDetailsQuery( [ .. keys ] ),
			cancellationToken ).ConfigureAwait( false );

		if( !result.IsSuccess )
			throw new PdmGraphQlException( result.Error ?? new PdmError( PdmErrorCode.UpstreamError, "Failed to batch entry details." ) );

		IReadOnlyDictionary<int, EntryDetailsBundleDto> map = result.Value ?? new Dictionary<int, EntryDetailsBundleDto>();
		Dictionary<int, EntryDetailsBundleDto> resolved = new( keys.Count );
		foreach( int id in keys )
		{
			resolved[ id ] = map.TryGetValue( id, out EntryDetailsBundleDto? bundle )
				? bundle
				: new EntryDetailsBundleDto( id, [], [], [], [] );
		}
		return resolved;
	}
}

public sealed class VersionBatchDataLoader(
	IPdmReadClient reads,
	IBatchScheduler batchScheduler,
	DataLoaderOptions? options = null )
	: BatchDataLoader<int, VersionDetailDto>( batchScheduler, options ?? new DataLoaderOptions() )
{
	private readonly IPdmReadClient _reads = reads ?? throw new ArgumentNullException( nameof( reads ) );

	protected override async Task<IReadOnlyDictionary<int, VersionDetailDto>> LoadBatchAsync(
		IReadOnlyList<int> keys,
		CancellationToken cancellationToken )
	{
		if( keys.Count == 0 )
			return new Dictionary<int, VersionDetailDto>();

		PdmResult<IReadOnlyDictionary<int, VersionDetailDto>> result =
			await _reads.GetVersionsBatchAsync( [ .. keys ], cancellationToken ).ConfigureAwait( false );

		if( !result.IsSuccess )
			throw new PdmGraphQlException( result.Error ?? new PdmError( PdmErrorCode.UpstreamError, "Failed to batch version details." ) );

		return result.Value ?? new Dictionary<int, VersionDetailDto>();
	}
}

public readonly record struct DependencyGraphKey( int EntryId, GraphDirection Direction );

public sealed class DependencyGraphDataLoader(
	IDependencyGraphService graphService,
	IBatchScheduler batchScheduler,
	DataLoaderOptions? options = null )
	: BatchDataLoader<DependencyGraphKey, DependencyGraph>( batchScheduler, options ?? new DataLoaderOptions() )
{
	private readonly IDependencyGraphService _graphService = graphService ?? throw new ArgumentNullException( nameof( graphService ) );

	protected override async Task<IReadOnlyDictionary<DependencyGraphKey, DependencyGraph>> LoadBatchAsync(
		IReadOnlyList<DependencyGraphKey> keys,
		CancellationToken cancellationToken )
	{
		if( keys.Count == 0 )
			return new Dictionary<DependencyGraphKey, DependencyGraph>();

		Dictionary<DependencyGraphKey, DependencyGraph> resolved = new( keys.Count );
		foreach( IGrouping<GraphDirection, DependencyGraphKey> group in keys.GroupBy( static k => k.Direction ) )
		{
			int[] entryIds = group.Select( static k => k.EntryId ).Distinct().ToArray();
			PdmResult<DependencyGraph> batchResult = await _graphService.LoadAsync( entryIds, group.Key, cancellationToken ).ConfigureAwait( false );

			if( !batchResult.IsSuccess )
				throw new PdmGraphQlException( batchResult.Error ?? new PdmError( PdmErrorCode.UpstreamError, "Failed to batch dependency graphs." ) );

			DependencyGraph fullGraph = batchResult.Value ?? DependencyGraph.Empty;
			foreach( DependencyGraphKey key in group )
			{
				resolved[ key ] = SliceSubgraph( fullGraph, key.EntryId, group.Key );
			}
		}

		return resolved;
	}

	private static DependencyGraph SliceSubgraph( DependencyGraph graph, int rootEntryId, GraphDirection direction )
	{
		if( graph.Nodes.Count == 0 )
			return DependencyGraph.Empty;

		Dictionary<int, GraphNode> nodeById = graph.Nodes.ToDictionary( static n => n.Id );
		if( !nodeById.ContainsKey( rootEntryId ) )
			return DependencyGraph.Empty;

		HashSet<int> visited = [ rootEntryId ];
		Queue<int> queue = new();
		queue.Enqueue( rootEntryId );

		while( queue.Count > 0 )
		{
			int current = queue.Dequeue();
			foreach( GraphEdge edge in graph.Edges )
			{
				if( direction is GraphDirection.Children or GraphDirection.Both && edge.Parent == current )
				{
					if( nodeById.ContainsKey( edge.Child ) && visited.Add( edge.Child ) )
						queue.Enqueue( edge.Child );
				}
				if( direction is GraphDirection.Parents or GraphDirection.Both && edge.Child == current )
				{
					if( nodeById.ContainsKey( edge.Parent ) && visited.Add( edge.Parent ) )
						queue.Enqueue( edge.Parent );
				}
			}
		}

		List<GraphNode> subNodes = graph.Nodes.Where( n => visited.Contains( n.Id ) ).ToList();
		List<GraphEdge> subEdges = graph.Edges.Where( e => visited.Contains( e.Parent ) && visited.Contains( e.Child ) ).ToList();
		return new DependencyGraph( [ rootEntryId ], subNodes, subEdges, graph.Truncated );
	}
}
