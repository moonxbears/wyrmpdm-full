using System.Collections.Concurrent;
using System.Text.Json;

namespace HackPDM.Full.Tests.Mocks;

internal static class TestKit
{
	public static CancellationToken Canceled { get; } = CreateCanceled();

	private static CancellationToken CreateCanceled()
	{
		CancellationTokenSource cts = new();
		cts.Cancel();
		return cts.Token;
	}
}

/// <summary>An ISettingsProvider kept in memory; setting null removes the key.</summary>
internal sealed class InMemorySettingsProvider : ISettingsProvider
{
	private readonly ConcurrentDictionary<string, object?> _values = new();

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

internal sealed class FakeReadOnlyGateway : IOdooReadOnlyGateway
{
	public List<(string Model, string Method, IReadOnlyList<object?> Args, int? TimeoutMs)> Calls { get; } = [];
	public Func<string, string, IReadOnlyList<object?>, int?, CancellationToken, Task<PdmResult<JsonElement>>>? Handler { get; set; }

	public Task<PdmResult<JsonElement>> ExecuteReadOnlyAsync(
		string model,
		string method,
		IReadOnlyList<object?> args,
		int? timeoutMs = null,
		CancellationToken ct = default )
	{
		Calls.Add( (model, method, args, timeoutMs) );
		if( Handler is not null )
			return Handler( model, method, args, timeoutMs, ct );
		using JsonDocument emptyDoc = JsonDocument.Parse( "{}" );
		return Task.FromResult( PdmResult<JsonElement>.Success( emptyDoc.RootElement.Clone() ) );
	}
}

internal sealed class FakeReadClient( IOdooReadOnlyGateway gateway ) : IPdmReadClient
{
	public IOdooReadOnlyGateway ReadOnlyGateway { get; } = gateway;

	public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyList<DirectorySummaryDto>>> FindDirectoriesAsync( FindDirectoriesQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyList<int>>> GetDirectoryEntryIdsAsync( DirectoryEntryIdsQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<EntryListPageDto>> ListDirectoryEntriesAsync( ListEntriesQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<EntryDto?>> RefreshEntryStatusAsync( RefreshEntryQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyList<VersionHistoryDto>>> GetEntryHistoryAsync( EntryDetailQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryParentsAsync( EntryDetailQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryChildrenAsync( EntryDetailQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyList<VersionPropertyDto>>> GetEntryPropertiesAsync( EntryDetailQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>> GetVersionsBatchAsync( IReadOnlyList<int> versionIds, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>> GetEntryDetailsBatchAsync( BatchEntryDetailsQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<SearchResultsDto>> SearchEntriesAsync( SearchEntriesQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<IReadOnlyList<SearchablePropertyDto>>> GetSearchablePropertiesAsync( CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<PreviewImageDto?>> GetPreviewImageAsync( PreviewImageQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default )
		=> throw new NotImplementedException();

	public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default )
		=> throw new NotImplementedException();
}
