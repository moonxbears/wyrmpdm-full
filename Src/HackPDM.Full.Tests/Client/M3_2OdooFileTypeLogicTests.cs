
using System.Text.RegularExpressions;
using HackPDM.Core.Contracts;

namespace HackPDM.Tests.Client;

public sealed class M3_2OdooFileTypeLogicTests
{
	[Fact]
	public void BuildRows_AndFilterRows_SortMapResolveCategoriesAndFilterCaseInsensitively()
	{
		OdooLookupCache cache = new()
		{
			HpCategories = [ new() { id = 10, name = "CAD Assembly" }, new() { id = 20, name = "CAD Part" } ],
			HpTypes =
			[
				new() { file_ext = "SLDPRT", cat_id = 20, type_regex = @"\.sldprt$", description = "SolidWorks Part" },
				new()
				{
					file_ext = ".sldasm", cat_id = new Many2One { id = 10, name = "Fallback" },
					type_regex = @"\.sldasm$", description = "Assembly",
				},
			],
			HpEntryNameFilters =
			[
				new() { id = 2, name_proto = "~$*", name_regex = @"^~\$", description = "Office lock file" },
				new() { id = 1, name_proto = "*.tmp", name_regex = @"\.tmp$", description = "Temp file" },
			],
			HpSettings = [], RestrictTypes = true, RestrictProperties = false,
		};

		var (types, filters, policy) = OdooFileTypeRules.BuildRows( cache );
		Assert.Equal( [ ( ".sldasm", "CAD Assembly" ), ( ".sldprt", "CAD Part" ) ], types.Select( t => ( t.Extension, t.Category ) ) );
		Assert.Equal( [ "*.tmp", "~$*" ], filters.Select( f => f.Proto ) );
		Assert.Equal( "Unknown extensions: Restricted to registered types · Custom properties: Unrestricted", policy );

		var (allT, allF) = OdooFileTypeRules.FilterRows( types, filters, "   " );
		Assert.Equal( 2, allT.Count );
		Assert.Equal( 2, allF.Count );

		var (matchedT, matchedF) = OdooFileTypeRules.FilterRows( types, filters, "solidworks" );
		Assert.Equal( ".sldprt", Assert.Single( matchedT ).Extension );
		Assert.Empty( matchedF );

		var (matchedT2, matchedF2) = OdooFileTypeRules.FilterRows( types, filters, "lock" );
		Assert.Empty( matchedT2 );
		Assert.Equal( "~$*", Assert.Single( matchedF2 ).Proto );
	}

	[Fact]
	public void IsCompleteLookupCache_RejectsPartialCachesWithNullCollections_AndAcceptsEmptyArrays()
	{
		OdooLookupCache completeEmpty = new() { HpSettings = [], HpTypes = [], HpCategories = [], HpEntryNameFilters = [] };
		Assert.True( OdooFileTypeRules.IsCompleteLookupCache( completeEmpty ) );
		Assert.All( new OdooLookupCache?[]
		{
			null, OdooLookupCache.Empty, completeEmpty with { HpSettings = null },
			completeEmpty with { HpTypes = null }, completeEmpty with { HpCategories = null },
			completeEmpty with { HpEntryNameFilters = null },
		}, c => Assert.False( OdooFileTypeRules.IsCompleteLookupCache( c ) ) );
	}

	[Fact]
	public void OdooSessionEpoch_RejectsLogoutAccountSwitchEndpointChangeAndAbaLookupReplacement()
	{
		OdooDefaults defaults = new()
		{
			Settings = new InMemorySettingsProvider(), OdooAddress = "pdm.example.com", OdooPort = "443",
			OdooUseHttps = true, OdooDb = "odoopdm", OdooUser = "alice", OdooId = 42, Lookups = OdooLookupCache.Empty,
		};
		LoginSession session = new();
		session.LoggedInAs( "https://pdm.example.com|odoopdm|alice|C:\\vault" );

		OdooSessionEpoch epoch = OdooFileTypeRules.CaptureEpoch( defaults, session );
		Assert.True( OdooFileTypeRules.IsStillValid( epoch, defaults, session ) );

		void AssertInvalidated( Action mutate, Action restore )
		{
			mutate();
			Assert.False( OdooFileTypeRules.IsStillValid( epoch, defaults, session ) );
			restore();
		}

		// ABA lookup replacement, OdooId changes, user/db/address mutations, and logout/switch must all invalidate.
		OdooLookupCache otherCache = new() { HpSettings = [], HpTypes = [], HpCategories = [], HpEntryNameFilters = [] };
		AssertInvalidated( () => defaults.Lookups = otherCache, () => defaults.Lookups = epoch.LookupsSnapshot );
		AssertInvalidated( () => defaults.OdooId = 0, () => defaults.OdooId = 42 );
		AssertInvalidated( () => defaults.OdooId = 99, () => defaults.OdooId = 42 );
		AssertInvalidated( () => defaults.OdooUser = "bob", () => defaults.OdooUser = "alice" );
		AssertInvalidated( () => defaults.OdooDb = "other_db", () => defaults.OdooDb = "odoopdm" );
		AssertInvalidated( () => defaults.OdooAddress = "other.example.com", () => defaults.OdooAddress = "pdm.example.com" );

		session.IsLoggedIn = false;
		Assert.False( OdooFileTypeRules.IsStillValid( epoch, defaults, session ) );
		session.LoggedInAs( "https://pdm.example.com|odoopdm|bob|C:\\vault" );
		Assert.False( OdooFileTypeRules.IsStillValid( epoch, defaults, session ) );
	}

	[Fact]
	public void BuildRows_LookupTablesDto_PreservesTypeRegex_AndFormatsPolicy()
	{
		LookupTablesDto dto = new(
			EntryFilters:
			[
				new( Id: 2, Name: "~$*", Regex: @"^~\$", Ignored: true ),
				new( Id: 1, Name: "*.tmp", Regex: @"\.tmp$", Ignored: false ),
			],
			FileTypes:
			[
				new( Id: 101, Name: "SolidWorks Part", Extension: "SLDPRT", IconName: "sldprt", CategoryId: 20, Ignored: false, TypeRegex: @"\.sldprt$" ),
				new( Id: 102, Name: "Spec Sheet", Extension: null, IconName: "doc", CategoryId: 10, Ignored: false, TypeRegex: @"^spec_.*\.dat$" ),
			],
			Properties: [],
			Categories: [ new( 10, "Docs" ), new( 20, "CAD" ) ] );

		var (types, filters, policy) = OdooFileTypeRules.BuildRows( dto, restrictTypesSetting: true, restrictPropertiesSetting: false );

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
		Assert.Equal( "Unknown extensions: Restricted to registered types · Custom properties: Unrestricted", policy );
	}

	[Fact]
	public void ScanLocalUnknownExtensions_SkipsFilteredMatchesExtensionsAndTypeRegex_AndGroupsSamples()
	{
		string root = Path.Combine( Path.GetTempPath(), $"hackpdm_unknown_scan_{Guid.NewGuid():N}" );
		Directory.CreateDirectory( root );
		try
		{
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
			for( int i = 1; i <= 7; i++ )
				File.WriteAllText( Path.Combine( i % 2 == 0 ? sub : root, $"u{i}.XYZ" ), "x" );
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
				new( Id: 1, Name: "*.tmp", Regex: @"\.tmp$", Ignored: true ),
				new( Id: 2, Name: "~$*", Regex: @"^~\$", Ignored: true ),
			];

			List<UnknownExtensionRow> rows = OdooFileTypeRules.ScanLocalUnknownExtensions( root, fileTypes, entryFilters );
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

			// OdooLookupCache overload
			OdooLookupCache cache = new()
			{
				HpTypes = [ new() { file_ext = "sldprt" } ],
				HpEntryNameFilters = [ new() { name_regex = @"\.tmp$" }, new() { name_regex = @"^~\$" } ],
				EntryFilterRegex = new Regex( @"\.tmp$|^~\$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant ),
			};
			List<UnknownExtensionRow> cacheRows = OdooFileTypeRules.ScanLocalUnknownExtensions( root, cache );
			Assert.Contains( cacheRows, static r => r.Extension == ".dat" && r.FileCount == 2 );
			Assert.DoesNotContain( cacheRows, static r => r.Extension == ".sldprt" || r.Extension == ".tmp" );
		}
		finally
		{
			if( Directory.Exists( root ) )
				Directory.Delete( root, recursive: true );
		}
	}

	[Fact]
	public void ScanLocalUnknownExtensions_DoesNotInheritGlobalOdooDefaultsEntryFilterRegex()
	{
		string root = Path.Combine( Path.GetTempPath(), $"hackpdm_unknown_pure_{Guid.NewGuid():N}" );
		Directory.CreateDirectory( root );
		OdooLookupCache previousLookups = OdooDefaults.Instance.Lookups;
		try
		{
			File.WriteAllText( Path.Combine( root, "secret.ignoredext" ), "x" );
			File.WriteAllText( Path.Combine( root, "normal.xyz" ), "x" );

			OdooDefaults.Instance.Lookups = new()
			{
				EntryFilterRegex = new Regex( @"\.ignoredext$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant ),
			};

			List<UnknownExtensionRow> dtoRows = OdooFileTypeRules.ScanLocalUnknownExtensions(
				root,
				fileTypes: [],
				entryFilters: [] );
			Assert.Contains( dtoRows, static r => r.Extension == ".ignoredext" && r.FileCount == 1 );
			Assert.Contains( dtoRows, static r => r.Extension == ".xyz" && r.FileCount == 1 );

			List<UnknownExtensionRow> nullCacheRows = OdooFileTypeRules.ScanLocalUnknownExtensions( root, cache: null );
			Assert.Contains( nullCacheRows, static r => r.Extension == ".ignoredext" && r.FileCount == 1 );
			Assert.Contains( nullCacheRows, static r => r.Extension == ".xyz" && r.FileCount == 1 );
		}
		finally
		{
			OdooDefaults.Instance.Lookups = previousLookups;
			if( Directory.Exists( root ) )
				Directory.Delete( root, recursive: true );
		}
	}
}
