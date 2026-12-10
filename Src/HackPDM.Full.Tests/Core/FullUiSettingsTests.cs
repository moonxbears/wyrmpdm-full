using System.Text.Json.Serialization.Metadata;

namespace HackPDM.Tests.Core;

public sealed class UiSettingsTests
{
	private sealed class RecordingSchemaRegistry : ISchemaRegistry
	{
		public List<IJsonTypeInfoResolver> Resolvers { get; } = [];
		public Dictionary<string, Action<AppUiConfig, JsonElement>> Recoverers { get; } = new( StringComparer.OrdinalIgnoreCase );
		public ISettingsSchemaRegistry SettingsSchemas { get; } = new SettingsSchemaRegistry();
		public IWindowPresetRegistry WindowPresets { get; } = new WindowPresetRegistry();

		public void RegisterJsonTypeInfoResolver( IJsonTypeInfoResolver resolver )
		{
			this.Resolvers.Add( resolver );
		}

		public void RegisterUiConfigSectionRecoverer( string sectionName, Action<AppUiConfig, JsonElement> recover )
		{
			this.Recoverers[ sectionName ] = recover;
		}
	}

	private static AppUiConfig Deserialize( string json )
	{
		return JsonSerializer.Deserialize<AppUiConfig>( json, AppUiConfig.JsonOptions )!;
	}

	private static AppUiConfig RoundTrip( AppUiConfig config )
	{
		return Deserialize( JsonSerializer.Serialize( config, AppUiConfig.JsonOptions ) );
	}

	[Fact]
	public void WindowPresetKeys_MatchKernelDefaults_AndExposeFullPresetKeys()
	{
		WindowSettingsData defaults = new();
		string[] expectedKernelKeys =
		[
			WindowPresetKeys.MainWindow, WindowPresetKeys.ProfileManager, WindowPresetKeys.OdooSettings, WindowPresetKeys.OdooSettingsView,
			WindowPresetKeys.HackSettings, WindowPresetKeys.HackSettingsView, WindowPresetKeys.ConfigSettings, WindowPresetKeys.HackFileManager,
			WindowPresetKeys.NotLoggedIn, WindowPresetKeys.MessageBox, WindowPresetKeys.StatusDialogView,
			WindowPresetKeys.StatusDialogViewMinimal, WindowPresetKeys.SearchOdooView, WindowPresetKeys.SearchOdooViewMinimal,
			WindowPresetKeys.ApplicationSettingsView, WindowPresetKeys.AppSettings,
		];

		Assert.All( expectedKernelKeys, key => Assert.True( defaults.PresetWindowConfig.ContainsKey( key ), $"Missing kernel preset '{key}'" ) );
		Assert.Equal( expectedKernelKeys.Length, defaults.PresetWindowConfig.Count );
		Assert.Equal( "DependencyGraph", FullWindowPresetKeys.DependencyGraph );
		Assert.Equal( "OdooFileTypeManagerView", FullWindowPresetKeys.OdooFileTypeManagerView );
		Assert.Equal( "PipWindow", FullWindowPresetKeys.PipWindow );
		Assert.Equal( "OdooSettings", WindowPresetKeys.OdooSettings );
		Assert.Equal( "OdooSettingsView", WindowPresetKeys.OdooSettingsView );
		Assert.Equal( "HackSettings", WindowPresetKeys.HackSettings );
		Assert.Equal( "HackSettingsView", WindowPresetKeys.HackSettingsView );
	}

	[Fact]
	public void RegisterSchema_RegistersJsonContextSchemasAndSectionRecoverers()
	{
		RecordingSchemaRegistry schema = new();

		FullUiConfigExtensions.RegisterSchema( schema );

		Assert.Contains( FullUiConfigJsonContext.Default, schema.Resolvers );
		Assert.True( schema.SettingsSchemas.TryGet( FullUiConfigExtensions.ThemeSectionKey, out ISettingsSectionDescriptor? themeDesc ) );
		Assert.Equal( typeof( ThemeSettings ), themeDesc!.ValueType );
		Assert.True( schema.SettingsSchemas.TryGet( FullUiConfigExtensions.AccessibilitySectionKey, out ISettingsSectionDescriptor? a11yDesc ) );
		Assert.Equal( typeof( AccessibilitySettings ), a11yDesc!.ValueType );
		Assert.True( schema.Recoverers.ContainsKey( FullUiConfigExtensions.ThemeSectionKey ) );
		Assert.True( schema.Recoverers.ContainsKey( FullUiConfigExtensions.AccessibilitySectionKey ) );

		AppUiConfig recovered = new();
		using JsonDocument themeDoc = JsonDocument.Parse( """{"Palette":"NavyBlue","Form":"Fancy"}""" );
		schema.Recoverers[ FullUiConfigExtensions.ThemeSectionKey ]( recovered, themeDoc.RootElement );
		Assert.Equal( PaletteName.NavyBlue, recovered.GetTheme().Palette );
		Assert.Equal( FormName.Fancy, recovered.GetTheme().Form );

		using JsonDocument a11yDoc = JsonDocument.Parse( """{"TextSize":"Large","FontFamily":"Barlow","HighContrastText":true}""" );
		schema.Recoverers[ FullUiConfigExtensions.AccessibilitySectionKey ]( recovered, a11yDoc.RootElement );
		Assert.Equal( TextSize.Large, recovered.GetAccessibility().TextSize );
		Assert.Equal( UiFontFamily.Barlow, recovered.GetAccessibility().FontFamily );
		Assert.True( recovered.GetAccessibility().HighContrastText );
	}

	[Fact]
	public void AppUiConfig_RoundTripsViaSourceGeneratedOptions()
	{
		AppUiConfig config = new();
		config.GetTheme().Palette = PaletteName.NavyBlue;
		config.GetTheme().Form = FormName.Fancy;
		config.GetTheme().Mode = AppThemeMode.Dark;
		config.GetTheme().Dark[ "AccentFillColorDefaultBrush" ] = "#FFF2B134";
		config.WorkspaceLayout.ApplyPreset( WorkspaceLayoutPreset.RightInspector );
		config.GetAccessibility().HighContrastText = true;
		config.GetAccessibility().ComfortableRowSpacing = true;
		config.GetAccessibility().TextSize = TextSize.ExtraLarge;

		AppUiConfig parsed = RoundTrip( config );
		Assert.Equal( PaletteName.NavyBlue, parsed.GetTheme().Palette );
		Assert.Equal( FormName.Fancy, parsed.GetTheme().Form );
		Assert.Equal( "#FFF2B134", parsed.GetTheme().Dark[ "AccentFillColorDefaultBrush" ] );
		Assert.Equal( DetailsDockPosition.Right, parsed.WorkspaceLayout.DetailsDock );
		Assert.Equal( PreviewDockPlacement.BeforeDetails, parsed.WorkspaceLayout.PreviewPlacement );
		Assert.True( parsed.GetAccessibility().HighContrastText );
		Assert.True( parsed.GetAccessibility().ComfortableRowSpacing );
		Assert.Equal( TextSize.ExtraLarge, parsed.GetAccessibility().TextSize );
		Assert.Equal( TextSize.Medium, new AccessibilitySettings().TextSize );
		Assert.Equal( config.EColors.OrangeEntry, parsed.EColors.OrangeEntry );
		Assert.Equal( config.Win.PresetWindowConfig[ WindowPresetKeys.HackFileManager ].PositionAndSize,
			parsed.Win.PresetWindowConfig[ WindowPresetKeys.HackFileManager ].PositionAndSize );
	}

	[Fact]
	public void OutOfRangeEnumNumbersAndUnknownNames_FallBackSafelyOnDeserialization()
	{
		AppUiConfig parsed = Deserialize( """
			{"Theme":{"Mode":99,"Palette":99,"Form":99},
			 "ColumnSettings":{"GroupBy":{"FieldName":"Status","SortDirection":99}},
			 "WindowSettings":{"Windows":{"Custom":{"Title":"X","WindowKind":99}}},
			 "WorkspaceLayout":{"FoldersDock":99,"DetailsDock":"NotAValue","PreviewPlacement":"99","SearchDock":99}}
			""" );

		Assert.Equal( AppThemeMode.System, parsed.GetTheme().Mode );
		Assert.Null( parsed.GetTheme().Palette );
		Assert.Equal( FormName.Default, parsed.GetTheme().Form );
		Assert.Equal( EntrySortDirection.Ascending, parsed.ColumnsSettings.GroupBy.SortDirection );
		Assert.Equal( WindowKind.Overlapped, parsed.Win.PresetWindowConfig[ "Custom" ].WindowKind );
		Assert.Equal( FolderDockSide.Left, parsed.WorkspaceLayout.FoldersDock );
		Assert.Equal( DetailsDockPosition.Bottom, parsed.WorkspaceLayout.DetailsDock );
		Assert.Equal( PreviewDockPlacement.AfterDetails, parsed.WorkspaceLayout.PreviewPlacement );
		Assert.Equal( FolderDockSide.Left, parsed.WorkspaceLayout.SearchDock );
		Assert.NotNull( ThemePresets.Palette( parsed.GetTheme().ResolvePalette( systemIsDark: false ) ) );
		Assert.NotNull( ThemePresets.Form( parsed.GetTheme().Form ) );
		Assert.NotNull( GraphThemes.From( parsed.GetTheme().ResolvePalette( systemIsDark: false ), parsed.GetTheme().Form ) );
	}

	[Fact]
	public void ExplicitJsonNulls_CoalesceToNonNullDefaults()
	{
		AppUiConfig parsed = Deserialize( """
			{"WindowSettings":null,"OdooEntryColors":null,"ColumnSettings":null,
			 "Theme":{"Light":null,"Dark":null},"WorkspaceLayout":null}
			""" );

		Assert.NotEmpty( parsed.Win.PresetWindowConfig );
		Assert.NotNull( parsed.EColors );
		Assert.NotNull( parsed.ColumnsSettings.Columns );
		Assert.NotNull( parsed.ColumnsSettings.GroupBy );
		Assert.NotNull( parsed.GetTheme().Light );
		Assert.NotNull( parsed.GetTheme().Dark );
		Assert.NotNull( parsed.WorkspaceLayout );
	}

	[Fact]
	public void ProgrammaticOutOfRangeEnums_CoalesceInThemeSettingsSetters()
	{
		ThemeSettings ts = new() { Mode = (AppThemeMode)123, Palette = (PaletteName)123, Form = (FormName)123, Light = null!, Dark = null! };
		Assert.Equal( AppThemeMode.System, ts.Mode );
		Assert.Null( ts.Palette );
		Assert.Equal( FormName.Default, ts.Form );
		Assert.True( ts.FollowsSystem );
		Assert.Equal( PaletteName.Dark, ts.ResolvePalette( systemIsDark: true ) );
		Assert.Equal( PaletteName.Light, ts.ResolvePalette( systemIsDark: false ) );
		Assert.NotNull( ts.Light );
		Assert.NotNull( ts.Dark );
	}

	[Fact]
	public void WorkspaceLayoutPresets_UpdateDockingAndDimensions()
	{
		WorkspaceLayoutSettings layout = new();
		layout.ApplyPreset( WorkspaceLayoutPreset.FocusEntries );
		Assert.False( layout.ShowFoldersPane );
		Assert.False( layout.ShowPreviewPane );
		Assert.Equal( 220, layout.DetailsPaneHeight );

		layout.ApplyPreset( WorkspaceLayoutPreset.RightSidebar );
		Assert.True( layout.ShowFoldersPane );
		Assert.Equal( FolderDockSide.Right, layout.FoldersDock );

		layout.ApplyPreset( WorkspaceLayoutPreset.Balanced );
		Assert.Equal( FolderDockSide.Left, layout.FoldersDock );
		Assert.Equal( DetailsDockPosition.Bottom, layout.DetailsDock );
	}

	[Fact]
	public void SanitizePresets_RepairsLegacyZeroDimensionsAndAddsMissingDefaults()
	{
		AppUiConfig parsed = Deserialize( """
			{"WindowSettings":{"Windows":{
			  "ProfileManager":{"Title":"Profile Manager","PositionAndSize":"(0, 0, 0, 0)","WindowKind":"Overlapped"},
			  "ConfigSettings":{"Title":"Configuration Settings","PositionAndSize":"(0, 0, 0, 0)","WindowKind":"Overlapped"},
			  "HackFileManager":{"Title":"Hack File Manager","PositionAndSize":"(0, 0, 0, 0)","WindowKind":"Overlapped"},
			  "NotLoggedIn":{"Title":"Not Logged In","PositionAndSize":"(0, 0, 0, 0)","WindowKind":"Overlapped"},
			  "MessageBox":{"Title":"Info","PositionAndSize":"(0, 0, 0, 0)","WindowKind":"CompactOverlay"},
			  "DynamicJsonForm":{"Title":"Json Editor","PositionAndSize":"(0, 0, 0, 0)","WindowKind":"Overlapped"}}}}
			""" );
		Dictionary<string, WindowConfigData> windows = parsed.Win.PresetWindowConfig;
		foreach( (string key, int w, int h) in new[]
		{
			(WindowPresetKeys.ProfileManager, 1000, 600),
			(WindowPresetKeys.HackFileManager, 1480, 880),
			(WindowPresetKeys.MessageBox, 520, 280),
			("DynamicJsonForm", 900, 620),
		} ) {
			Assert.Equal( w, windows[ key ].PositionAndSize.z );
			Assert.Equal( h, windows[ key ].PositionAndSize.w );
		}
		Assert.Equal( WindowKind.Overlapped, windows[ WindowPresetKeys.MessageBox ].WindowKind );
		Assert.False( windows[ WindowPresetKeys.HackFileManager ].HasSavedSize );
		Assert.False( windows[ WindowPresetKeys.HackFileManager ].HasSavedPosition );
		Assert.False( windows[ WindowPresetKeys.HackFileManager ].IsMaximized );

		foreach( string key in new[]
		{
			WindowPresetKeys.MainWindow, WindowPresetKeys.AppSettings,
			WindowPresetKeys.StatusDialogViewMinimal, WindowPresetKeys.SearchOdooViewMinimal,
		} ) {
			Assert.True( windows.ContainsKey( key ) );
		}
	}

	[Fact]
	public void WindowConfigData_NegativeMultiMonitorCoordinatesAndState_RoundTrip()
	{
		AppUiConfig config = new();
		WindowConfigData main = config.Win.PresetWindowConfig[ WindowPresetKeys.MainWindow ];
		main.PositionAndSize = (-1920, -349, 1600, 950);
		main.HasSavedPosition = main.HasSavedSize = main.IsMaximized = true;

		WindowConfigData restored = RoundTrip( config ).Win.PresetWindowConfig[ WindowPresetKeys.MainWindow ];
		Vector4<int> rect = restored.PositionAndSize;
		Assert.Equal( -1920, rect.x );
		Assert.Equal( -349, rect.y );
		Assert.Equal( 1600, rect.z );
		Assert.Equal( 950, rect.w );
		Assert.True( restored.HasSavedPosition );
		Assert.True( restored.HasSavedSize );
		Assert.True( restored.IsMaximized );
	}

	[Fact]
	public void WorkspaceLayoutSettings_GraphTogglesAndStatusSplits_ClampAndRoundTrip()
	{
		WorkspaceLayoutSettings defaults = new();
		Assert.True( defaults.GetGraphLayout().ShowGraphFoldersPane );
		Assert.True( defaults.GetGraphLayout().ShowGraphFilesPane );
		Assert.Equal( 0.6, defaults.StatusTopSplitRatio );
		Assert.Equal( 0.5, defaults.StatusLeftSplitRatio );

		foreach( (double input, double expected) in new[] { (0.01, 0.2), (0.99, 0.8), (double.NaN, 0.6) } ) {
			defaults.StatusTopSplitRatio = input;
			Assert.Equal( expected, defaults.StatusTopSplitRatio );
		}
		defaults.StatusLeftSplitRatio = double.PositiveInfinity;
		Assert.Equal( 0.5, defaults.StatusLeftSplitRatio );

		AppUiConfig config = new();
		config.WorkspaceLayout.GetGraphLayout().ShowGraphFoldersPane = false;
		config.WorkspaceLayout.GetGraphLayout().ShowGraphFilesPane = false;
		config.WorkspaceLayout.StatusTopSplitRatio = 0.72;
		config.WorkspaceLayout.StatusLeftSplitRatio = 0.38;

		AppUiConfig parsed = RoundTrip( config );
		Assert.False( parsed.WorkspaceLayout.GetGraphLayout().ShowGraphFoldersPane );
		Assert.False( parsed.WorkspaceLayout.GetGraphLayout().ShowGraphFilesPane );
		Assert.Equal( 0.72, parsed.WorkspaceLayout.StatusTopSplitRatio, 3 );
		Assert.Equal( 0.38, parsed.WorkspaceLayout.StatusLeftSplitRatio, 3 );
	}

	[Fact]
	public void AccessibilitySettings_TextSizesScaleRowsAndText_MediumIsTheNormalSize()
	{
		AccessibilitySettings a = new();
		Assert.Equal( UiFontFamily.Inter, a.FontFamily );
		Assert.Equal( 36.0, a.RowHeight( 36 ) );
		Assert.Equal( 32.0, a.EffectiveTreeHeight() );
		Assert.Equal( AccessibilitySettings.DefaultListFont, a.EffectiveListFontSize );

		a.ComfortableRowSpacing = true;
		Assert.Equal( 36 + AccessibilitySettings.ComfortableRowExtra, a.RowHeight( 36 ) );

		double prevRow = 0, prevTree = 0, prevFont = 0, prevChrome = 0, prevPad = 0;
		foreach( TextSize size in new[] { TextSize.ExtraSmall, TextSize.Small, TextSize.Medium, TextSize.Large, TextSize.ExtraLarge } ) {
			a.ApplyPreset( size );
			Assert.True( a.RowHeight( 36 ) > prevRow, $"{size} rows should be taller than previous" );
			Assert.True( a.EffectiveTreeHeight() > prevTree, $"{size} tree rows should be taller than previous" );
			Assert.True( a.EffectiveListFontSize > prevFont, $"{size} list font should be larger than previous" );
			Assert.True( a.EffectiveChromeFontSize > prevChrome, $"{size} chrome font should be larger than previous" );
			Assert.True( a.EffectiveCellPadX > prevPad, $"{size} cell padding should be wider than previous" );
			prevRow = a.RowHeight( 36 );
			prevTree = a.EffectiveTreeHeight();
			prevFont = a.EffectiveListFontSize;
			prevChrome = a.EffectiveChromeFontSize;
			prevPad = a.EffectiveCellPadX;
		}

		// ExtraSmall and ExtraLarge sit on the exact ends of the size/spacing constraints
		TypographyPreset xs = AccessibilitySettings.PresetFor( TextSize.ExtraSmall );
		TypographyPreset xl = AccessibilitySettings.PresetFor( TextSize.ExtraLarge );
		Assert.Equal( (AccessibilitySettings.MinListFont, AccessibilitySettings.MinChromeFont, AccessibilitySettings.MinRowHeight, AccessibilitySettings.MinTreeRowHeight, AccessibilitySettings.MinCellPadX),
			(xs.ListFont, xs.ChromeFont, xs.RowHeight, xs.TreeRowHeight, xs.CellPadX) );
		Assert.Equal( (AccessibilitySettings.MaxListFont, AccessibilitySettings.MaxChromeFont, AccessibilitySettings.MaxRowHeight, AccessibilitySettings.MaxTreeRowHeight, AccessibilitySettings.MaxCellPadX),
			(xl.ListFont, xl.ChromeFont, xl.RowHeight, xl.TreeRowHeight, xl.CellPadX) );

		Assert.True( AccessibilitySettings.PresetFor( TextSize.ExtraLarge ).ListFont > AccessibilitySettings.PresetFor( TextSize.Large ).ListFont );
		Assert.True( AccessibilitySettings.PresetFor( TextSize.Small ).ListFont < AccessibilitySettings.DefaultListFont );
		Assert.True( AccessibilitySettings.PresetFor( TextSize.ExtraSmall ).ListFont < AccessibilitySettings.PresetFor( TextSize.Small ).ListFont );

		a.TextSize = ( TextSize )99;
		Assert.Equal( TextSize.Medium, a.TextSize );
		a.FontFamily = ( UiFontFamily )99;
		Assert.Equal( UiFontFamily.Inter, a.FontFamily );
	}

	[Fact]
	public void AccessibilitySettings_FontAndSliderOverrides_ClampRoundTripAndResetOnPreset()
	{
		AppUiConfig cfg = new();
		AccessibilitySettings a = cfg.GetAccessibility();
		a.FontFamily = UiFontFamily.IbmPlexSans;
		a.ListFontSize = 100;
		a.ChromeFontSize = 1;
		a.RowHeightOverride = 22;
		a.TreeRowHeight = 20;
		a.CellPadX = 99;
		a.Tracking = -0.5;

		Assert.Equal( AccessibilitySettings.MaxListFont, a.EffectiveListFontSize );
		Assert.Equal( AccessibilitySettings.MinChromeFont, a.EffectiveChromeFontSize );
		Assert.Equal( 22, a.EffectiveRowHeight );
		Assert.Equal( 20, a.EffectiveTreeRowHeight );
		Assert.Equal( AccessibilitySettings.MaxCellPadX, a.EffectiveCellPadX );
		Assert.Equal( AccessibilitySettings.MinTracking, a.EffectiveTracking );
		Assert.Equal( -20, a.CharacterSpacing );
		Assert.True( a.HasCustomOverrides );

		AccessibilitySettings parsed = RoundTrip( cfg ).GetAccessibility();
		Assert.Equal( UiFontFamily.IbmPlexSans, parsed.FontFamily );
		Assert.Equal( AccessibilitySettings.MaxListFont, parsed.EffectiveListFontSize );
		Assert.Equal( AccessibilitySettings.MinChromeFont, parsed.EffectiveChromeFontSize );
		Assert.Equal( 22, parsed.EffectiveRowHeight );
		Assert.Equal( 20, parsed.EffectiveTreeRowHeight );
		Assert.Equal( AccessibilitySettings.MaxCellPadX, parsed.EffectiveCellPadX );
		Assert.Equal( AccessibilitySettings.MinTracking, parsed.EffectiveTracking );

		parsed.ApplyPreset( TextSize.Small );
		Assert.False( parsed.HasCustomOverrides );
		Assert.Equal( 11.0, parsed.EffectiveListFontSize );
		Assert.Equal( 24, parsed.EffectiveRowHeight );
	}

	[Fact]
	public void JsonExtensionData_RoundTripsUnknownEditionAndModuleSectionsUnmodified()
	{
		const string inputJson = """
			{
			  "Theme": { "Mode": "Dark", "Palette": "NavyBlue", "Form": "Modern", "CustomKey": 42 },
			  "Accessibility": { "TextSize": "Large", "FontFamily": "Barlow" },
			  "CustomModuleSection": { "Flag": true, "Items": [ "a", "b" ], "Nested": { "Count": 7 } },
			  "WorkspaceLayout": {
			    "ShowFoldersPane": false,
			    "ShowGraphFoldersPane": false,
			    "GraphMaxDepth": 5,
			    "FutureLayoutFlag": "keep-me"
			  }
			}
			""";

		AppUiConfig config = Deserialize( inputJson );
		// Mutate only a Kernel property without touching Full extension wrappers
		config.WorkspaceLayout.FoldersPaneWidth = 312;

		string reserialized = JsonSerializer.Serialize( config, AppUiConfig.JsonOptions );
		using JsonDocument doc = JsonDocument.Parse( reserialized );
		JsonElement root = doc.RootElement;

		Assert.Equal( 42, root.GetProperty( "Theme" ).GetProperty( "CustomKey" ).GetInt32() );
		Assert.Equal( "Barlow", root.GetProperty( "Accessibility" ).GetProperty( "FontFamily" ).GetString() );
		Assert.True( root.GetProperty( "CustomModuleSection" ).GetProperty( "Flag" ).GetBoolean() );
		Assert.Equal( 7, root.GetProperty( "CustomModuleSection" ).GetProperty( "Nested" ).GetProperty( "Count" ).GetInt32() );
		Assert.Equal( 312, root.GetProperty( "WorkspaceLayout" ).GetProperty( "FoldersPaneWidth" ).GetDouble() );
		Assert.False( root.GetProperty( "WorkspaceLayout" ).GetProperty( "ShowGraphFoldersPane" ).GetBoolean() );
		Assert.Equal( 5, root.GetProperty( "WorkspaceLayout" ).GetProperty( "GraphMaxDepth" ).GetInt32() );
		Assert.Equal( "keep-me", root.GetProperty( "WorkspaceLayout" ).GetProperty( "FutureLayoutFlag" ).GetString() );
	}
}