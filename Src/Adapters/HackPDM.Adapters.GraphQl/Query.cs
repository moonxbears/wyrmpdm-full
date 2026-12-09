using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

using HotChocolate;

namespace HackPDM.Adapters.GraphQl;

public sealed class Query
{
	public async Task<SessionStatusDto> GetSessionStatusAsync(
		[Service] IPdmReadClient reads,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		EnsureAuthorized( authorizer, "pdm.session_status" );
		PdmResult<SessionStatusDto> result = await reads.GetSessionStatusAsync( ct ).ConfigureAwait( false );
		return UnwrapOrThrow( result );
	}

	public async Task<DirectoryTreeNodeDto> GetDirectoryTreeAsync(
		[Service] IPdmReadClient reads,
		[Service] GraphQlPolicyAuthorizer authorizer,
		string? path = null,
		int maxDepth = 3,
		bool includeEntryCounts = false,
		bool includeDeleted = false,
		CancellationToken ct = default )
	{
		EnsureAuthorized( authorizer, "pdm.directory_tree" );
		PdmResult<DirectoryTreeNodeDto> result = await reads.GetDirectoryTreeAsync(
			new DirectoryTreeQuery( includeEntryCounts, includeDeleted ),
			progress: null,
			ct ).ConfigureAwait( false );

		DirectoryTreeNodeDto root = UnwrapOrThrow( result );
		DirectoryTreeNodeDto? selected = string.IsNullOrWhiteSpace( path )
			? root
			: FindNodeByPath( root, path.Trim() );

		if( selected is null )
			throw new PdmGraphQlException( new PdmError( PdmErrorCode.NotFound, $"Directory '{path}' not found.", Target: path ) );

		return maxDepth >= 0 ? TruncateDepth( selected, maxDepth ) : selected;
	}

	public async Task<EntryListPageDto> GetEntriesAsync(
		[Service] IPdmReadClient reads,
		[Service] GraphQlPolicyAuthorizer authorizer,
		int? directoryId = null,
		string? path = null,
		bool includeDeleted = false,
		int limit = 500,
		CancellationToken ct = default )
	{
		EnsureAuthorized( authorizer, "pdm.list_entries" );
		PdmResult<EntryListPageDto> result = await reads.ListDirectoryEntriesAsync(
			new ListEntriesQuery(
				DirectoryId: directoryId,
				DirectoryCompleteName: string.IsNullOrWhiteSpace( path ) ? null : path,
				IncludeDeleted: includeDeleted ),
			progress: null,
			ct ).ConfigureAwait( false );

		EntryListPageDto page = UnwrapOrThrow( result );
		if( limit > 0 && page.Entries.Count > limit )
		{
			return page with { Entries = page.Entries.Take( limit ).ToArray() };
		}
		return page;
	}

	public async Task<SearchResultsDto> SearchEntriesAsync(
		SearchEntriesInput input,
		[Service] IPdmReadClient reads,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		ArgumentNullException.ThrowIfNull( input );
		EnsureAuthorized( authorizer, "pdm.search_entries" );

		SearchEntriesQuery query = new(
			NamePattern: input.NamePattern,
			PathPattern: input.PathPattern,
			Extension: input.Extension,
			FileTypeId: input.FileTypeId,
			CategoryId: input.CategoryId,
			PropertyName: input.PropertyName,
			PropertyValue: input.PropertyValue,
			PropertyOperator: input.PropertyOperator,
			LatestOnly: input.LatestOnly,
			IncludeDeleted: input.IncludeDeleted,
			Limit: input.Limit > 0 ? input.Limit : 500,
			Offset: Math.Max( 0, input.Offset ),
			PresentLocally: input.PresentLocally,
			AllVersions: input.AllVersions );

		PdmResult<SearchResultsDto> result = await reads.SearchEntriesAsync( query, ct ).ConfigureAwait( false );
		return UnwrapOrThrow( result );
	}

	public async Task<VersionDetailDto?> GetVersionAsync(
		int id,
		VersionBatchDataLoader loader,
		[Service] GraphQlPolicyAuthorizer authorizer,
		CancellationToken ct )
	{
		EnsureAuthorized( authorizer, "pdm.entry_details" );
		if( id <= 0 )
			throw new PdmGraphQlException( new PdmError( PdmErrorCode.InvalidInput, "Version id must be positive." ) );

		return await loader.LoadAsync( id, ct ).ConfigureAwait( false );
	}

	public async Task<DependencyGraph> GetDependencyGraphAsync(
		IReadOnlyList<int> entryIds,
		[Service] IDependencyGraphService graph,
		[Service] GraphQlPolicyAuthorizer authorizer,
		GraphDirection direction = GraphDirection.Both,
		CancellationToken ct = default )
	{
		EnsureAuthorized( authorizer, "pdm.dependency_graph" );
		if( entryIds is null || entryIds.Count == 0 )
			throw new PdmGraphQlException( new PdmError( PdmErrorCode.InvalidInput, "At least one entryId is required." ) );

		PdmResult<DependencyGraph> result = await graph.LoadAsync( entryIds, direction, ct ).ConfigureAwait( false );
		return UnwrapOrThrow( result );
	}

	private static void EnsureAuthorized( GraphQlPolicyAuthorizer authorizer, string operationName )
	{
		PdmResult auth = authorizer.Authorize( operationName );
		if( !auth.IsSuccess )
			throw new PdmGraphQlException( auth.Error! );
	}

	private static T UnwrapOrThrow<T>( PdmResult<T> result )
	{
		if( result.IsSuccess && result.Value is not null )
			return result.Value;

		throw new PdmGraphQlException( result.Error ?? new PdmError( PdmErrorCode.InternalError, "Query failed." ) );
	}

	private static DirectoryTreeNodeDto? FindNodeByPath( DirectoryTreeNodeDto node, string targetPath )
	{
		string normalizedTarget = targetPath.Replace( '/', '\\' ).Trim( '\\' );
		string normalizedComplete = ( node.CompleteName ?? string.Empty ).Replace( '/', '\\' ).Trim( '\\' );
		if( string.Equals( normalizedComplete, normalizedTarget, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( node.Name, normalizedTarget, StringComparison.OrdinalIgnoreCase ) )
		{
			return node;
		}

		foreach( DirectoryTreeNodeDto child in node.Children )
		{
			DirectoryTreeNodeDto? hit = FindNodeByPath( child, targetPath );
			if( hit is not null )
				return hit;
		}
		return null;
	}

	private static DirectoryTreeNodeDto TruncateDepth( DirectoryTreeNodeDto node, int remainingDepth )
	{
		if( remainingDepth <= 0 || node.Children.Count == 0 )
			return node with { Children = [] };

		DirectoryTreeNodeDto[] trimmedChildren = node.Children
			.Select( c => TruncateDepth( c, remainingDepth - 1 ) )
			.ToArray();
		return node with { Children = trimmedChildren };
	}
}
