using System.Xml.Linq;

namespace HackPDM.Full.Tests.Client;

/// <summary>Verifies combined Kernel + Full SVG assets, strict Kernel/Full icon partitioning, and Full bundled fonts.</summary>
public sealed class FullIconAssetsTests
{
	private static readonly string[] Direct2DHazards = [ "transform-box", "bx:", "<image", "<filter", "<text" ];
	private static readonly string[] ExpectedStatuses = [ "cm", "co", "ds", "dt", "ft", "if", "lm", "lo", "nv", "ro" ];

	private static readonly string[] LiteDatabaseExtensions =
	[
		"3mf", "ai", "asmdot", "asmprp", "avi", "bas", "bat", "bmp", "btl", "cnc",
		"cs", "csproj", "csv", "cwr", "dat", "db", "dic", "doc", "docx", "dot",
		"drwdot", "dwg", "dxf", "edrw", "eps", "gcode", "gif", "gz", "htm", "igs",
		"indd", "index", "jpg", "ldb", "log", "m", "mdb", "ods", "odt", "pdf",
		"png", "propdesc", "prtdot", "prtprp", "ps", "resx", "rpt", "settings", "sla", "sldasm",
		"sldblk", "sldbomtbt", "slddrt", "slddrw", "sldedb", "sldedbold", "sldgtolfvt", "sldholtbt", "sldlfp", "sldmtnfvt",
		"sldprt", "sldpuntbt", "sldrevtbt", "sldsffvt", "sldtbt", "sldweldfvt", "sldwldtbt", "sln", "sqy", "suo",
		"svg", "swp", "sym", "tbox", "tif", "ttf", "txt", "wxm", "wxmx", "x_b",
		"x_t", "xls", "xlsx", "xml", "zip",
	];

	private static readonly string[] VaultDatabaseExtensions =
	[
		"3mf", "ai", "asmdot", "asmprp", "avi", "bak", "bas", "bat", "bd2", "bdf",
		"bmp", "btl", "cnc", "cs", "csproj", "csv", "cwr", "dat", "db", "dic",
		"doc", "docx", "dot", "drwdot", "dwg", "dxf", "eps", "gcode", "gif", "gz",
		"htm", "igs", "indd", "index", "jpg", "log", "m", "mdb", "mfc", "ods",
		"odt", "pdf", "png", "propdesc", "prtdot", "prtprp", "resx", "rpt", "settings", "sl3",
		"sla", "sldasm", "sldblk", "sldbomtbt", "slddrt", "slddrw", "sldedb", "sldedbold", "sldgtolfvt", "sldholtbt",
		"sldlfp", "sldmtnfvt", "sldprt", "sldpuntbt", "sldrevtbt", "sldsffvt", "sldtbt", "sldweldfvt", "sldwldtbt", "sln",
		"sqy", "stl", "stp", "suo", "svg", "swj", "swp", "sym", "tbox", "tif",
		"ttf", "txt", "wxm", "wxmx", "x_b", "x_t", "xls", "xlsx", "xml", "zip",
	];

	private static readonly string[] EcosystemAndGeneralExtensions =
	[
		"def_fi", "default_file",
		"drwprp", "edrw", "eprt", "easm", "swb", "step", "iges", "sat", "obj", "fbx", "gltf", "scad",
		"py", "po", "pot", "mo", "rst", "sql", "pgsql", "conf", "yaml", "yml", "json", "toml",
		"cls", "trigger", "apex", "page", "component", "cmp", "soql", "sosl",
		"hubl", "eml", "msg", "ics", "vcf",
		"ppt", "pptx", "vsd", "rtf", "md", "html", "css", "scss", "js", "ts", "ps1", "sh",
		"mp4", "mov", "mp3", "wav", "webp", "ico", "psd", "7z", "rar", "tar", "iso", "exe", "dll", "msi", "crt",
	];

	private static (string LiteSrc, string FullSrc) SrcRoots()
	{
		for( DirectoryInfo? dir = new( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
		{
			string fullSrc = Path.Combine( dir.FullName, "Src" );
			if( !Directory.Exists( Path.Combine( fullSrc, "HackPDM.Full" ) ) )
				continue;

			string submoduleLiteSrc = Path.Combine( dir.FullName, "deps", "lite", "Src" );
			if( Directory.Exists( Path.Combine( submoduleLiteSrc, "HackPDM.UI.Kernel" ) ) )
				return (submoduleLiteSrc, fullSrc);

			if( Directory.Exists( Path.Combine( fullSrc, "HackPDM.UI.Kernel" ) ) )
				return (fullSrc, fullSrc);
		}
		throw new DirectoryNotFoundException( $"Could not locate deps/lite/Src/HackPDM.UI.Kernel and Src/HackPDM.Full above {AppContext.BaseDirectory}" );
	}

	[Fact]
	public void KernelPlusFullSvgs_AreConsistent24x24WellFormedAndDirect2DSafe()
	{
		var (liteSrc, fullSrc) = SrcRoots();
		string kernelAssets = Path.Combine( liteSrc, "HackPDM.UI.Kernel", "Assets" );
		string fullAssets = Path.Combine( fullSrc, "HackPDM.Full", "Assets" );

		string[] kernelIcons = Directory.GetFiles( Path.Combine( kernelAssets, "Icons" ), "*.svg" );
		string[] fullIcons = Directory.GetFiles( Path.Combine( fullAssets, "Icons" ), "*.svg" );
		string[] statusIcons = Directory.GetFiles( Path.Combine( kernelAssets, "StatusIcons" ), "*.svg" );

		Assert.Equal( 86, kernelIcons.Length );
		Assert.Equal( 138, fullIcons.Length );
		Assert.Equal( 10, statusIcons.Length );

		HashSet<string> kernelNames = kernelIcons.Select( Path.GetFileName ).ToHashSet( StringComparer.OrdinalIgnoreCase )!;
		HashSet<string> fullNames = fullIcons.Select( Path.GetFileName ).ToHashSet( StringComparer.OrdinalIgnoreCase )!;
		Assert.Empty( kernelNames.Intersect( fullNames, StringComparer.OrdinalIgnoreCase ) );

		foreach( string file in kernelIcons.Concat( fullIcons ) )
		{
			string xml = File.ReadAllText( file );
			XDocument doc = XDocument.Parse( xml );
			Assert.Equal( "svg", doc.Root?.Name.LocalName );
			Assert.Equal( "0 0 24 24", doc.Root?.Attribute( "viewBox" )?.Value );
			foreach( string hazard in Direct2DHazards )
				Assert.DoesNotContain( hazard, xml, StringComparison.OrdinalIgnoreCase );
		}

		foreach( string file in statusIcons )
		{
			string xml = File.ReadAllText( file );
			XDocument doc = XDocument.Parse( xml );
			Assert.Equal( "svg", doc.Root?.Name.LocalName );
			Assert.Equal( "0 0 16 16", doc.Root?.Attribute( "viewBox" )?.Value );
			foreach( string hazard in Direct2DHazards )
				Assert.DoesNotContain( hazard, xml, StringComparison.OrdinalIgnoreCase );
			Assert.DoesNotContain( "fill-opacity", xml, StringComparison.OrdinalIgnoreCase );
		}

		foreach( string code in ExpectedStatuses )
			Assert.True( File.Exists( Path.Combine( kernelAssets, "StatusIcons", $"{code}.svg" ) ), $"Missing status icon {code}.svg" );
	}

	[Fact]
	public void KernelCoversLiteExtensions_AndCombinedCoversAllVaultAndEcosystemExtensions()
	{
		var (liteSrc, fullSrc) = SrcRoots();
		string kernelIconsDir = Path.Combine( liteSrc, "HackPDM.UI.Kernel", "Assets", "Icons" );
		string fullIconsDir = Path.Combine( fullSrc, "HackPDM.Full", "Assets", "Icons" );

		foreach( string ext in LiteDatabaseExtensions.Append( "def_fi" ) )
			Assert.True( File.Exists( Path.Combine( kernelIconsDir, $"{ext}.svg" ) ), $"Missing Kernel SVG {ext}.svg" );

		foreach( string ext in VaultDatabaseExtensions.Concat( EcosystemAndGeneralExtensions ) )
		{
			bool inKernel = File.Exists( Path.Combine( kernelIconsDir, $"{ext}.svg" ) );
			bool inFull = File.Exists( Path.Combine( fullIconsDir, $"{ext}.svg" ) );
			Assert.True( inKernel || inFull, $"Missing vector icon {ext}.svg in Kernel or Full" );
		}
	}

	[Fact]
	public void LiteAssetsContainZeroBundledFontsAndZeroFullIcons_WhileFullHasFonts()
	{
		var (liteSrc, fullSrc) = SrcRoots();
		string liteAssets = Path.Combine( liteSrc, "HackPDM.Lite", "Assets" );
		string fullFonts = Path.Combine( fullSrc, "HackPDM.Full", "Assets", "Fonts" );

		Assert.False( Directory.Exists( Path.Combine( liteAssets, "Fonts" ) ) );
		Assert.False( Directory.Exists( Path.Combine( liteAssets, "Icons" ) ) );
		Assert.Equal( 20, Directory.GetFiles( fullFonts ).Length );
	}
}
