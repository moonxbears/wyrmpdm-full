using HackPDM.Core.Contracts;

namespace HackPDM.Tests.Client;

public sealed class M3_2OdooFileTypeLogicTests
{
	[Fact]
	public void BuildRows_AndFilterRows_SortMapResolveCategoriesDescriptionsAndFilterCaseInsensitively()
	{
		LookupTablesDto dto = new(
			EntryFilters:
			[
				new( Id: 2, Name: "~$*", Regex: @"^~\$", Ignored: true, Description: "Office lock file" ),
				new( Id: 1, Name: "*.tmp", Regex: @"\.tmp$", Ignored: true, Description: "Temp file" ),
			],
			FileTypes:
			[
				new( Id: 101, Name: "SolidWorks Part", Extension: "SLDPRT", IconName: "sldprt", CategoryId: 20, Ignored: false, TypeRegex: @"\.sldprt$" ),
				new( Id: 102, Name: "Assembly", Extension: ".sldasm", IconName: "sldasm", CategoryId: 10, Ignored: false, TypeRegex: @"\.sldasm$" ),
			],
			Properties: [],
			Categories: [ new( 10, "CAD Assembly" ), new( 20, "CAD Part" ) ],
			RestrictTypes: true,
			RestrictProperties: false,
			IsComplete: true );

		(List<FileTypeRow> types, List<FileTypeEntryFilterRow> filters, string policy) = OdooFileTypeRules.BuildRows( dto );
		Assert.Equal( [ (".sldasm", "CAD Assembly"), (".sldprt", "CAD Part") ], types.Select( static t => (t.Extension, t.Category) ) );
		Assert.Equal( [ ("*.tmp", "Temp file"), ("~$*", "Office lock file") ], filters.Select( static f => (f.Proto, f.Description) ) );
		Assert.Equal( "Unknown extensions: Restricted to registered types · Custom properties: Unrestricted", policy );

		(List<FileTypeRow> allT, List<FileTypeEntryFilterRow> allF) = OdooFileTypeRules.FilterRows( types, filters, "   " );
		Assert.Equal( 2, allT.Count );
		Assert.Equal( 2, allF.Count );

		(List<FileTypeRow> matchedT, List<FileTypeEntryFilterRow> matchedF) = OdooFileTypeRules.FilterRows( types, filters, "solidworks" );
		Assert.Equal( ".sldprt", Assert.Single( matchedT ).Extension );
		Assert.Empty( matchedF );

		(List<FileTypeRow> matchedT2, List<FileTypeEntryFilterRow> matchedF2) = OdooFileTypeRules.FilterRows( types, filters, "lock" );
		Assert.Empty( matchedT2 );
		Assert.Equal( "~$*", Assert.Single( matchedF2 ).Proto );
	}

	[Fact]
	public void BuildRows_LookupTablesDto_PreservesTypeRegex_AndFormatsCompleteIncompleteAndUnloadedPolicy()
	{
		LookupTablesDto dto = new(
			EntryFilters:
			[
				new( Id: 2, Name: "~$*", Regex: @"^~\$", Ignored: true, Description: "Lock" ),
				new( Id: 1, Name: "*.tmp", Regex: @"\.tmp$", Ignored: false, Description: null ),
			],
			FileTypes:
			[
				new( Id: 101, Name: "SolidWorks Part", Extension: "SLDPRT", IconName: "sldprt", CategoryId: 20, Ignored: false, TypeRegex: @"\.sldprt$" ),
				new( Id: 102, Name: "Spec Sheet", Extension: null, IconName: "doc", CategoryId: 10, Ignored: false, TypeRegex: @"^spec_.*\.dat$" ),
			],
			Properties: [],
			Categories: [ new( 10, "Docs" ), new( 20, "CAD" ) ],
			RestrictTypes: true,
			RestrictProperties: false,
			IsComplete: true );

		(List<FileTypeRow> types, List<FileTypeEntryFilterRow> filters, string policy) = OdooFileTypeRules.BuildRows( dto );

		Assert.Equal( 2, types.Count );
		FileTypeRow specRow = Assert.Single( types, static t => t.Description == "Spec Sheet" );
		Assert.Equal( string.Empty, specRow.Extension );
		Assert.Equal( "Docs", specRow.Category );
		Assert.Equal( @"^spec_.*\.dat$", specRow.RegEx );

		FileTypeRow prtRow = Assert.Single( types, static t => t.Description == "SolidWorks Part" );
		Assert.Equal( ".sldprt", prtRow.Extension );
		Assert.Equal( "CAD", prtRow.Category );
		Assert.Equal( @"\.sldprt$", prtRow.RegEx );

		Assert.Equal( [ "*.tmp", "~$*" ], filters.Select( static f => f.Proto ) );
		Assert.Equal( string.Empty, filters[ 0 ].Description );
		Assert.Equal( "Lock", filters[ 1 ].Description );
		Assert.Equal( "Unknown extensions: Restricted to registered types · Custom properties: Unrestricted", policy );

		(_, _, string partialPolicy) = OdooFileTypeRules.BuildRows( dto with { IsComplete = false } );
		Assert.Contains( "Partial server cache", partialPolicy );

		LookupTablesDto unloaded = new( [], [], [], [], RestrictTypes: null, RestrictProperties: null, IsComplete: false );
		(_, _, string unloadedPolicy) = OdooFileTypeRules.BuildRows( unloaded );
		Assert.Equal( "Server policy not loaded (sign in to view live server rules)", unloadedPolicy );
	}

	[Fact]
	public void MatchesSession_RejectsLogoutAccountSwitchEndpointOrUserChange()
	{
		SessionStatusDto before = new(
			IsAuthenticated: true,
			UserId: 42,
			Username: "alice",
			Database: "odoopdm",
			OdooUrl: "https://pdm.example.com",
			NodeId: 7,
			NodeName: "WS-01",
			RootDirectoryId: 1,
			VaultRootPath: @"C:\vault",
			TempRootPath: @"C:\temp" );

		string account = "https://pdm.example.com|odoopdm|alice|C:\\vault";

		Assert.True( OdooFileTypeRules.MatchesSession( before, before with { OdooUrl = "HTTPS://PDM.EXAMPLE.COM" }, account, true, account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, null, account, true, account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, before with { IsAuthenticated = false }, account, true, account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, before with { UserId = 0 }, account, true, account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, before with { UserId = 99 }, account, true, account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, before with { Username = "bob" }, account, true, account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, before with { Database = "other_db" }, account, true, account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, before with { OdooUrl = "https://other.example.com" }, account, true, account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, before, account, afterIsLoggedIn: false, afterAccount: account ) );
		Assert.False( OdooFileTypeRules.MatchesSession( before, before, account, afterIsLoggedIn: true, afterAccount: "https://pdm.example.com|odoopdm|bob|C:\\vault" ) );
	}

	[Fact]
	public void EvaluatePostRefreshScanState_MarksPreviousVaultScanStale_AndPreservesUnscannedState()
	{
		UnknownScanInvalidation unscanned = OdooFileTypeRules.EvaluatePostRefreshScanState(
			hasScannedVault: false,
			currentStatusText: OdooFileTypeRules.InitialUnknownScanStatus,
			filteredUnknownCount: 0 );
		Assert.False( unscanned.IsStale );
		Assert.Equal( OdooFileTypeRules.InitialUnknownScanStatus, unscanned.StatusText );
		Assert.Equal( "Unknown Local Extensions", unscanned.TabHeader );

		UnknownScanInvalidation scanned = OdooFileTypeRules.EvaluatePostRefreshScanState(
			hasScannedVault: true,
			currentStatusText: "Scanned vault: found 3 unknown extension(s).",
			filteredUnknownCount: 3 );
		Assert.True( scanned.IsStale );
		Assert.Equal( OdooFileTypeRules.StaleUnknownScanStatus, scanned.StatusText );
		Assert.Equal( "Unknown Local Extensions (3, stale)", scanned.TabHeader );
	}

	[Fact]
	public void ScanLocalUnknownExtensions_SkipsFilteredMatchesExtensionsAndTypeRegex_AndGroupsSamples()
	{
		string root = Path.Combine( Path.GetTempPath(), $"hackpdm_unknown_scan_{Guid.NewGuid():N}" );
		Directory.CreateDirectory( root );
		try {
			string sub = Path.Combine( root, "Sub" );
			Directory.CreateDirectory( sub );

			// Known by extension
			File.WriteAllText( Path.Combine( root, "part.SLDPRT" ), "x" );
			// Known by type_regex (extension .dat is not registered directly; other.dat remains unknown)
			File.WriteAllText( Path.Combine( root, "spec_v1.dat" ), "x" );
			File.WriteAllText( Path.Combine( root, "other.dat" ), "x" );
			// Filtered by EntryFilterDto regex
			File.WriteAllText( Path.Combine( root, "scratch.tmp" ), "x" );
			File.WriteAllText( Path.Combine( sub, "~$lock.xyz" ), "x" );

			// Unknown extensions (7 .xyz files to verify sample cap of 5, 2 .abc, 1 .dat, 1 no-ext)
			for( int i = 1; i <= 7; i++ ) {
				File.WriteAllText( Path.Combine( i % 2 == 0 ? sub : root, $"u{i}.XYZ" ), "x" );
			}

			File.WriteAllText( Path.Combine( root, "first.abc" ), "x" );
			File.WriteAllText( Path.Combine( sub, "second.ABC" ), "x" );
			File.WriteAllText( Path.Combine( root, "README" ), "x" );

			List<FileTypeDto> fileTypes =
			[
				new( Id: 1, Name: "Part", Extension: ".sldprt", IconName: null, CategoryId: 1, Ignored: false, TypeRegex: null ),
				new( Id: 2, Name: "Spec", Extension: "", IconName: null, CategoryId: 1, Ignored: false, TypeRegex: @"^spec_.*\.dat$" ),
			];
			List<EntryFilterDto> entryFilters =
			[
				new( Id: 1, Name: "*.tmp", Regex: @"\.tmp$", Ignored: true, Description: "Temp" ),
				new( Id: 2, Name: "~$*", Regex: @"^~\$", Ignored: true, Description: "Lock" ),
			];
			LookupTablesDto lookups = new( entryFilters, fileTypes, [], [] );

			List<UnknownExtensionRow> rows = OdooFileTypeRules.ScanLocalUnknownExtensions( root, lookups );
			Assert.Equal( 4, rows.Count );

			// Sorted by count desc, then extension asc: .xyz (7), .abc (2), (no extension) (1), .dat (1)
			Assert.Equal( ".xyz", rows[ 0 ].Extension );
			Assert.Equal( 7, rows[ 0 ].FileCount );
			Assert.Equal( 5, rows[ 0 ].SamplePaths.Split( Environment.NewLine, StringSplitOptions.RemoveEmptyEntries ).Length );
			Assert.False( string.IsNullOrWhiteSpace( rows[ 0 ].SamplePath ) );

			Assert.Equal( ".abc", rows[ 1 ].Extension );
			Assert.Equal( 2, rows[ 1 ].FileCount );
			Assert.Contains( "first.abc", rows[ 1 ].SamplePaths );
			Assert.Contains( Path.Combine( "Sub", "second.ABC" ), rows[ 1 ].SamplePaths );

			Assert.Equal( "(no extension)", rows[ 2 ].Extension );
			Assert.Equal( 1, rows[ 2 ].FileCount );
			Assert.Equal( ".dat", rows[ 3 ].Extension );
			Assert.Equal( 1, rows[ 3 ].FileCount );
			Assert.Equal( "other.dat", rows[ 3 ].SamplePath );

			// FilterUnknownExtensions
			Assert.Equal( 4, OdooFileTypeRules.FilterUnknownExtensions( rows, "  " ).Count );
			UnknownExtensionRow byExt = Assert.Single( OdooFileTypeRules.FilterUnknownExtensions( rows, "ABC" ) );
			Assert.Equal( ".abc", byExt.Extension );
			UnknownExtensionRow bySample = Assert.Single( OdooFileTypeRules.FilterUnknownExtensions( rows, "second.abc" ) );
			Assert.Equal( ".abc", bySample.Extension );

			// Empty rules report all files as unknown without consulting any global state
			List<UnknownExtensionRow> emptyRuleRows = OdooFileTypeRules.ScanLocalUnknownExtensions( root, fileTypes: [], entryFilters: [] );
			Assert.Contains( emptyRuleRows, static r => r.Extension == ".sldprt" && r.FileCount == 1 );
			Assert.Contains( emptyRuleRows, static r => r.Extension == ".tmp" && r.FileCount == 1 );
		} finally {
			if( Directory.Exists( root ) ) {
				Directory.Delete( root, recursive: true );
			}
		}
	}
}