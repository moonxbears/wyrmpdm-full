using System.Text.Json;

using HackPDM.Adapters.GraphQl;

using HotChocolate;
using HotChocolate.Execution;

using Microsoft.Extensions.DependencyInjection;

namespace HackPDM.Adapters.Tests.GraphQl;

public sealed class GraphQlSchemaAndQueryTests
{
	[Fact]
	public async Task BuildSchemaAsync_ExposesExpectedQueryMutationSubscriptionAndEntryTypes()
	{
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithSessionContext( new FakeSessionContext() )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( new FakeWorkflowService() )
			.Build();

		ServiceCollection services = new();
		ISchema schema = await services.AddWyrmPdmGraphQl( host ).BuildSchemaAsync();
		string sdl = schema.ToString();

		Assert.Contains( "sessionStatus:", sdl, StringComparison.Ordinal );
		Assert.Contains( "directoryTree(", sdl, StringComparison.Ordinal );
		Assert.Contains( "entries(", sdl, StringComparison.Ordinal );
		Assert.Contains( "searchEntries(", sdl, StringComparison.Ordinal );
		Assert.Contains( "version(", sdl, StringComparison.Ordinal );
		Assert.Contains( "dependencyGraph(", sdl, StringComparison.Ordinal );
		Assert.Contains( "planCheckout(", sdl, StringComparison.Ordinal );
		Assert.Contains( "executeCheckout(", sdl, StringComparison.Ordinal );
		Assert.Contains( "uploadPreviewImage(", sdl, StringComparison.Ordinal );
		Assert.Contains( "operationProgress(", sdl, StringComparison.Ordinal );
		Assert.Contains( "vaultEvents(", sdl, StringComparison.Ordinal );
	}

	[Fact]
	public async Task Queries_ReturnExpectedDtos_AndSliceDirectoryTree()
	{
		DirectoryTreeNodeDto tree = new(
			1,
			"root",
			"root",
			null,
			1,
			[
				new DirectoryTreeNodeDto(
					2,
					"assemblies",
					"root\\assemblies",
					1,
					2,
					[
						new DirectoryTreeNodeDto( 3, "sub", "root\\assemblies\\sub", 2, 0, [] ),
					] ),
			] );

		SessionStatusDto sessionDto = new( true, 42, "alice", "pdm", "https://odoo.test", 7, "NODE", 1, "C:\\vault", "C:\\temp", IsPdmAdmin: true );
		DependencyGraph graphDto = new(
			[ 10 ],
			[ new GraphNode( 10, "a.sldasm", "sldasm", 100, "Asm", 100, false, false, "root\\a.sldasm" ) ],
			[],
			false );

		QueryStubReadClient reads = new( sessionDto, tree );
		QueryStubGraphService graph = new( graphDto );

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
			  sessionStatus { username isAuthenticated isPdmAdmin }
			  directoryTree(path: "root\\assemblies", maxDepth: 0) { id name children { id } }
			  dependencyGraph(entryIds: [10], direction: BOTH) { roots nodes { id name } }
			}
			""" );

		IOperationResult opResult = Assert.IsAssignableFrom<IOperationResult>( result );
		Assert.Empty( opResult.Errors ?? [] );
		using JsonDocument doc = JsonDocument.Parse( opResult.ToJson() );
		string json = JsonSerializer.Serialize( doc.RootElement );
		Assert.Contains( "\"username\":\"alice\"", json, StringComparison.Ordinal );
		Assert.Contains( "\"name\":\"assemblies\"", json, StringComparison.Ordinal );
		Assert.Contains( "\"children\":[]", json, StringComparison.Ordinal );
		Assert.Contains( "\"a.sldasm\"", json, StringComparison.Ordinal );
	}

	[Fact]
	public async Task ErrorFilter_MapsPdmErrorsToCanonicalExtensionCodes_AndSanitizesInternalErrors()
	{
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithSessionContext( new FakeSessionContext( PdmExecutionPolicy.DesktopDefault, isAuthenticated: false ) )
			.WithReadClient( new FailingReadClient( new PdmError( PdmErrorCode.InternalError, "C:\\secret\\stack" ) ) )
			.WithWorkflowService( new FakeWorkflowService() )
			.Build();

		ServiceCollection services = new();
		IRequestExecutor executor = await services.AddWyrmPdmGraphQl( host ).BuildRequestExecutorAsync();

		// Unauthenticated query -> PDM_UNAUTHENTICATED
		IOperationResult unauth = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync( "{ directoryTree { id } }" ) );
		IError unauthErr = Assert.Single( unauth.Errors! );
		Assert.Equal( "PDM_UNAUTHENTICATED", unauthErr.Code );
		Assert.Equal( "PDM_UNAUTHENTICATED", unauthErr.Extensions![ "code" ] );
		Assert.Equal( false, unauthErr.Extensions[ "retryable" ] );

		// Internal error -> PDM_INTERNAL_ERROR with sanitized message
		IOperationResult internalFail = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync( "{ sessionStatus { username } }" ) );
		IError internalErr = Assert.Single( internalFail.Errors! );
		Assert.Equal( "PDM_INTERNAL_ERROR", internalErr.Code );
		Assert.Equal( "An internal PDM error occurred.", internalErr.Message );
		Assert.DoesNotContain( "secret", internalErr.Message, StringComparison.OrdinalIgnoreCase );
	}

	private sealed class QueryStubGraphService( DependencyGraph graph ) : IDependencyGraphService
	{
		public Task<PdmResult<DependencyGraph>> LoadAsync( IReadOnlyList<int> entryIds, GraphDirection direction, CancellationToken ct = default )
			=> Task.FromResult( PdmResult<DependencyGraph>.Success( graph ) );
	}

	private sealed class QueryStubReadClient( SessionStatusDto session, DirectoryTreeNodeDto tree ) : IPdmReadClient
	{
		private readonly FakeReadClient _inner = new();
		public IOdooReadOnlyGateway ReadOnlyGateway => _inner.ReadOnlyGateway;
		public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default ) => _inner.ProbeServerAsync( query, ct );
		public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default ) => Task.FromResult( PdmResult<SessionStatusDto>.Success( session ) );
		public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default ) => _inner.GetLookupTablesAsync( query, ct );
		public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default ) => _inner.IsCurrentUserPdmAdminAsync( ct );
		public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
			=> Task.FromResult( PdmResult<DirectoryTreeNodeDto>.Success( tree ) );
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
		public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default ) => _inner.OpenVersionContentStreamAsync( query, ct );
		public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default ) => _inner.GetResumableDownloadAsync( ct );
	}

	private sealed class FailingReadClient( PdmError error ) : IPdmReadClient
	{
		private readonly FakeReadClient _inner = new();
		public IOdooReadOnlyGateway ReadOnlyGateway => _inner.ReadOnlyGateway;
		public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default ) => _inner.ProbeServerAsync( query, ct );
		public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default ) => Task.FromResult( PdmResult<SessionStatusDto>.Failure( error ) );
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
		public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default ) => _inner.OpenVersionContentStreamAsync( query, ct );
		public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default ) => _inner.GetResumableDownloadAsync( ct );
	}
}
