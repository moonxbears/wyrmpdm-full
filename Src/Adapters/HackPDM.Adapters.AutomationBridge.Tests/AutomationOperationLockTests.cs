using HackPDM.Core.Contracts;

namespace HackPDM.Adapters.AutomationBridge.Tests;

[Collection( SharedStateCollection.Name )]
public sealed class AutomationOperationLockTests
{
	private static readonly (string Command, string Args)[] PdmBusyCalls =
	[
		( "pdm.restore", """{"directory_id":1}""" ),
		( "pdm.permanent_delete", """{"entry_ids":[1]}""" ),
		( "pdm.download_versions", """{"version_ids":[1]}""" ),
		( "pdm.resume_download", "{}" ),
		( "pdm.get_latest", """{"entry_ids":[1]}""" ),
		( "pdm.checkout", """{"entry_ids":[1]}""" ),
		( "pdm.undo_checkout", """{"entry_ids":[1]}""" ),
		( "pdm.delete", """{"entry_ids":[1]}""" ),
	];

	private static (PdmOperationLock Lock, Func<int> Changes) TrackedLock()
	{
		PdmOperationLock opLock = new();
		int changes = 0;
		opLock.StateChanged += () => Interlocked.Increment( ref changes );
		return ( opLock, () => Volatile.Read( ref changes ) );
	}

	private static AutomationRegistry CreateRegistry(
		PdmOperationLock opLock,
		JsonFileSettingsProvider? settings = null,
		FakeReadClient? reads = null,
		Func<Func<Task>, Task<OperationOutcome>>? trackOperation = null,
		IQuerySearch? search = null )
	{
		FakeWorkflowService workflow = new( operationLock: opLock );
		EntryFileService entryFiles = new( opLock );
		PdmAutomationServices services = trackOperation is null
			? new()
			{
				Workflow = () => workflow.Service,
				Reads = ( reads ?? new FakeReadClient() ).Service,
				Session = new DefaultPdmSessionContext(),
				EntryFiles = entryFiles,
				Settings = settings,
				Search = search ?? new QuerySearch(),
			}
			: new()
			{
				Workflow = () => workflow.Service,
				Reads = ( reads ?? new FakeReadClient() ).Service,
				Session = new DefaultPdmSessionContext(),
				EntryFiles = entryFiles,
				Settings = settings,
				Search = search ?? new QuerySearch(),
				TrackOperation = trackOperation,
			};
		return AutomationTestKit.CreatePdmRegistry( services );
	}

	private static async Task AssertAllBusyAsync( AutomationRegistry registry, params (string Command, string Args)[] calls )
	{
		foreach( var (command, args) in calls )
			await registry.InvokeErrorAsync(
				command, args, AutomationErrorCodes.Busy, message: $"Expected '{command}' to be blocked while locked." );
	}

	[Fact]
	public async Task AutomationRegistry_ReturnsBusyError_ForMutatingAndOpenCommands_WhenLocked()
	{
		using PwaScope pwa = new( create: true );
		using TempDir temp = new( "lock" );
		string localFile = temp.WriteText( "auto.txt", "auto" );
		PdmOperationLock opLock = new();
		JsonFileSettingsProvider settings = new( temp.Combine( "settings.json" ) );
		settings.Set( "SampleKey", "before" );
		AutomationRegistry registry = CreateRegistry( opLock, settings );

		await using( await TestKit.HoldLockAsync( opLock, "Commit" ) )
		{
			await AssertAllBusyAsync( registry,
			[
				.. PdmBusyCalls,
				( "pdm.commit", $$"""{"paths":[{{JsonSerializer.Serialize( localFile )}}]}""" ),
				( "pdm.clear_resumable_download", "{}" ),
				( "files.open", $$"""{"path":{{JsonSerializer.Serialize( localFile )}}}""" ),
				( "files.open", """{"entry_id":1}""" ),
				( "files.open_folder", $$"""{"path":{{JsonSerializer.Serialize( temp.Path )}}}""" ),
				( "entries.upload_preview", """{"version_id":1,"base64":"AAAA"}""" ),
				( "settings.set", """{"key":"SampleKey","value":"mutated"}""" ),
			] );
			Assert.Equal( "before", settings.Get<string>( "SampleKey" ) );

			foreach( var (cmd, args) in new (string, string)[]
			{
				( "entries.history", """{"entry_id":1}""" ),
				( "entries.properties", """{"entry_id":1}""" ),
				( "settings.get", """{"key":"SampleKey"}""" ),
			} )
				await registry.InvokeOkAsync( cmd, args );
		}

		await registry.InvokeOkAsync( "settings.set", """{"key":"SampleKey","value":"after"}""" );
		Assert.Equal( "after", settings.Get<string>( "SampleKey" ) );
		Assert.False( opLock.IsLocked );
	}

	[Fact]
	public async Task AutomationRegistry_BlockedPdmCommands_DoNotEmitOperationEventsOrInvokeTracker()
	{
		using TempDir temp = new( "blocked" );
		temp.WriteText( "blocked.txt", "blocked" );

		PdmOperationLock opLock = new();
		int trackCalls = 0;
		AutomationRegistry registry = CreateRegistry( opLock, trackOperation: async op =>
		{
			Interlocked.Increment( ref trackCalls );
			await op().ConfigureAwait( false );
			return new OperationOutcome( true, false, false );
		} );

		long seqBefore = registry.Events.LastSequence;
		await using( await TestKit.HoldLockAsync( opLock, "Get Latest" ) )
		{
			await AssertAllBusyAsync( registry, PdmBusyCalls );
			Assert.Equal( 0, Volatile.Read( ref trackCalls ) );
			Assert.DoesNotContain( registry.Events.Since( seqBefore, 200 ),
				e => e.Kind is "operation.started" or "operation.completed" );
		}
	}

	[Fact]
	public async Task AutomationRegistry_SettingsSet_InvalidArgs_DoesNotAcquireOrLeakLock()
	{
		using TempDir temp = new( "settings-lock" );
		var (opLock, changes) = TrackedLock();
		JsonFileSettingsProvider settings = new( temp.Combine( "settings.json" ) );
		AutomationRegistry registry = CreateRegistry( opLock, settings );

		await registry.InvokeErrorAsync( "settings.set", """{"key":"OnlyKey"}""", AutomationErrorCodes.InvalidArguments );
		Assert.Equal( 0, changes() );
		Assert.False( opLock.IsLocked );
	}

	[Fact]
	public async Task SearchEntries_ForwardsIncludeDeletedFilter_AndMapsTreeSegments()
	{
		List<SearchEntriesQuery> queries = [];
		FakeReadClient reads = new()
		{
			SearchHandler = q =>
			{
				queries.Add( q );
				return q.IncludeDeleted
					? new SearchResultsDto(
						[ new SearchResultItemDto( 901, 1, "retired_part.txt", "root / Projects / Archive / retired_part.txt", 1, 0, "root / Projects / Archive", null, null, true ) ], 1, false )
					: new SearchResultsDto(
						[ new SearchResultItemDto( 1, 1, "active.txt", "root / active.txt", 1, 0, "root", null, null, false ) ], 1, false );
			},
		};
		AutomationRegistry registry = CreateRegistry( new PdmOperationLock(), reads: reads );

		JsonNode activeOnly = await registry.InvokeOkAsync( "search.entries", """{"file_name":"","deleted":false}""" );
		Assert.Single( activeOnly.AsArray() );
		Assert.False( Assert.Single( queries ).IncludeDeleted );

		queries.Clear();
		JsonNode deletedRes = await registry.InvokeOkAsync( "search.entries", """{"file_name":"retired_part","deleted":true}""" );
		var hit = Assert.Single( deletedRes.AsArray() )!.AsObject();
		Assert.Equal( 901L, hit[ "id" ]!.GetValue<long>() );
		Assert.Equal( "retired_part.txt", hit[ "name" ]!.GetValue<string>() );
		Assert.Equal( "root / Projects / Archive", hit[ "directory" ]!.GetValue<string>() );
		Assert.Equal( [ "Projects", "Archive" ], hit[ "treeSegments" ]!.AsArray().Select( n => n!.GetValue<string>() ).ToArray() );
		SearchEntriesQuery deletedQuery = Assert.Single( queries );
		Assert.True( deletedQuery.IncludeDeleted );
		Assert.Equal( "retired_part", deletedQuery.NamePattern );
	}

	[Theory]
	[InlineData( nameof( Operators.Equal ), "=" )]
	[InlineData( nameof( Operators.NotILike ), "not ilike" )]
	[InlineData( nameof( Operators.GreaterThanOrEqual ), ">=" )]
	[InlineData( nameof( Operators.ILike ), "ilike" )]
	public async Task SearchEntries_PropertyFilter_ForwardsOdooOperatorsViaToOdoo( string operatorName, string expectedOdooOperator )
	{
		List<SearchEntriesQuery> queries = [];
		FakeReadClient reads = new()
		{
			SearchHandler = q =>
			{
				queries.Add( q );
				return new SearchResultsDto(
					[ new SearchResultItemDto( 101, 1, "bracket.sldprt", "root / bracket.sldprt", 1, 0, "root", null, null, false ) ],
					1,
					false );
			},
		};
		FakeQuerySearch search = new( new SearchPropertiesRow
		{
			ID = 10,
			Name = "Material",
			IsTextOrDate = true,
		} );
		AutomationRegistry registry = CreateRegistry( new PdmOperationLock(), reads: reads, search: search );

		JsonNode result = await registry.InvokeOkAsync(
			"search.entries",
			$$"""{"properties":[{"property_id":10,"operator":"{{operatorName}}","value":"Steel"}]}""" );

		Assert.Single( result.AsArray() );
		SearchEntriesQuery query = Assert.Single( queries );
		Assert.Equal( "Material", query.PropertyName );
		Assert.Equal( "Steel", query.PropertyValue );
		Assert.Equal( expectedOdooOperator, query.PropertyOperator );
	}

	private sealed class FakeQuerySearch( params SearchPropertiesRow[] properties ) : IQuerySearch
	{
		public Task<List<SearchRow>> SearchAsync( EntrySearchQuery query, CancellationToken token = default )
			=> Task.FromResult<List<SearchRow>>( [] );
		public IEnumerable<SearchPropertiesRow> GetSearchableProperties() => properties;
		public IReadOnlyList<string> TreeSegmentsBelowRoot( SearchRow row ) => [];
	}
}
