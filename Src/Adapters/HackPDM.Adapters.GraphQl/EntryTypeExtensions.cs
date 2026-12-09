using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

using HotChocolate;
using HotChocolate.Types;

namespace HackPDM.Adapters.GraphQl;

[ExtendObjectType( typeof( EntryDto ) )]
public sealed class EntryTypeExtensions
{
	public int? GetId( [Parent] EntryDto entry ) => entry.EntryId;

	public long? GetSize( [Parent] EntryDto entry ) => entry.SizeBytes;

	public async Task<IReadOnlyList<VersionHistoryDto>> GetHistoryAsync(
		[Parent] EntryDto entry,
		EntryDetailsBatchDataLoader loader,
		CancellationToken ct )
	{
		if( entry.EntryId is not int entryId || entryId <= 0 )
			return [];
		EntryDetailsBundleDto? bundle = await loader.LoadAsync( entryId, ct ).ConfigureAwait( false );
		return bundle?.History ?? [];
	}

	public async Task<IReadOnlyList<VersionRelationDto>> GetParentsAsync(
		[Parent] EntryDto entry,
		EntryDetailsBatchDataLoader loader,
		CancellationToken ct )
	{
		if( entry.EntryId is not int entryId || entryId <= 0 )
			return [];
		EntryDetailsBundleDto? bundle = await loader.LoadAsync( entryId, ct ).ConfigureAwait( false );
		return bundle?.Parents ?? [];
	}

	public async Task<IReadOnlyList<VersionRelationDto>> GetChildrenAsync(
		[Parent] EntryDto entry,
		EntryDetailsBatchDataLoader loader,
		CancellationToken ct )
	{
		if( entry.EntryId is not int entryId || entryId <= 0 )
			return [];
		EntryDetailsBundleDto? bundle = await loader.LoadAsync( entryId, ct ).ConfigureAwait( false );
		return bundle?.Children ?? [];
	}

	public async Task<IReadOnlyList<VersionPropertyDto>> GetPropertiesAsync(
		[Parent] EntryDto entry,
		EntryDetailsBatchDataLoader loader,
		CancellationToken ct )
	{
		if( entry.EntryId is not int entryId || entryId <= 0 )
			return [];
		EntryDetailsBundleDto? bundle = await loader.LoadAsync( entryId, ct ).ConfigureAwait( false );
		return bundle?.Properties ?? [];
	}

	public async Task<VersionDetailDto?> GetLatestVersionAsync(
		[Parent] EntryDto entry,
		VersionBatchDataLoader loader,
		CancellationToken ct )
	{
		if( entry.LatestVersionId is not int versionId || versionId <= 0 )
			return null;
		return await loader.LoadAsync( versionId, ct ).ConfigureAwait( false );
	}

	public async Task<DependencyGraph> GetDependencyGraphAsync(
		[Parent] EntryDto entry,
		DependencyGraphDataLoader loader,
		GraphDirection direction = GraphDirection.Children,
		CancellationToken ct = default )
	{
		if( entry.EntryId is not int entryId || entryId <= 0 )
			return DependencyGraph.Empty;
		DependencyGraph? graph = await loader.LoadAsync( new DependencyGraphKey( entryId, direction ), ct ).ConfigureAwait( false );
		return graph ?? DependencyGraph.Empty;
	}
}
