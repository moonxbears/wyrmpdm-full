using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

using HackPDM.Core.Configuration;
using HackPDM.Core.Primitives;
using HackPDM.Full.Theming;
using HackPDM.Presentation.Configuration;
using HackPDM.Presentation.Contracts;

namespace HackPDM.Full.Presentation.Configuration;

/// <summary>Full-edition window preset keys registered via Phase 0 <see cref="ISchemaRegistry.WindowPresets"/>.</summary>
public static class FullWindowPresetKeys
{
	public const string DependencyGraph = nameof( DependencyGraph );
	public const string OdooFileTypeManagerView = nameof( OdooFileTypeManagerView );
	public const string PipWindow = nameof( PipWindow );
}

/// <summary>Settings → Accessibility → Text size presets spanning ExtraSmall (slider minimums) to ExtraLarge (slider maximums).</summary>
[JsonConverter( typeof( TextSizeJsonConverter ) )]
public enum TextSize { ExtraSmall, Small, Medium, Large, ExtraLarge }

internal sealed class TextSizeJsonConverter() : SafeEnumJsonConverter<TextSize>( TextSize.Medium );

/// <summary>Selectable UI typefaces (Inter is the default).</summary>
[JsonConverter( typeof( UiFontFamilyJsonConverter ) )]
public enum UiFontFamily { Inter, Barlow, OpenSans, SegoeUi, IbmPlexSans }

internal sealed class UiFontFamilyJsonConverter() : SafeEnumJsonConverter<UiFontFamily>( UiFontFamily.Inter );

/// <summary>Preset values for the six typography and density sliders.</summary>
public readonly record struct TypographyPreset(
	double ListFont, double ChromeFont, double RowHeight, double TreeRowHeight, double CellPadX, double Tracking );

/// <summary>Reading aids and typography controls from Settings → Accessibility; all apply live.</summary>
public sealed class AccessibilitySettings
{
	public const double DefaultListFont = 14;
	public const double DefaultChromeFont = 14;
	public const double DefaultRowHeight = 36;
	public const double DefaultTreeRowHeight = 32;
	public const double MinListFont = 9, MaxListFont = 18;
	public const double MinChromeFont = 10, MaxChromeFont = 18;
	public const double MinRowHeight = 18, MaxRowHeight = 50;
	public const double MinTreeRowHeight = 18, MaxTreeRowHeight = 45;
	public const double MinCellPadX = 2, MaxCellPadX = 12;
	public const double MinTracking = -0.02, MaxTracking = 0.05;

	/// <summary>Pixels a row grows by with <see cref="ComfortableRowSpacing"/> on.</summary>
	public const double ComfortableRowExtra = 8;

	public static readonly (UiFontFamily Value, string DisplayName)[] FontChoices =
	[
		( UiFontFamily.Inter, "Inter" ),
		( UiFontFamily.Barlow, "Barlow" ),
		( UiFontFamily.OpenSans, "Open Sans" ),
		( UiFontFamily.SegoeUi, "Segoe UI" ),
		( UiFontFamily.IbmPlexSans, "IBM Plex Sans" ),
	];

	/// <summary>Secondary text, icons and outlines drawn in stronger colors (sizes and layout unchanged).</summary>
	public bool HighContrastText { get; set; }

	/// <summary>Taller rows in the folder tree, entry lists and tables (<see cref="ComfortableRowExtra"/> more each).</summary>
	public bool ComfortableRowSpacing { get; set; }

	public UiFontFamily FontFamily {
		get;
		set => field = EnumPresets.ValidOr( value, UiFontFamily.Inter );
	} = UiFontFamily.Inter;

	public TextSize TextSize {
		get;
		set => field = EnumPresets.ValidOr( value, TextSize.Medium );
	} = TextSize.Medium;

	public double? ListFontSize { get; set => field = ClampOpt( value, MinListFont, MaxListFont ); }
	public double? ChromeFontSize { get; set => field = ClampOpt( value, MinChromeFont, MaxChromeFont ); }
	public double? RowHeightOverride { get; set => field = ClampOpt( value, MinRowHeight, MaxRowHeight ); }
	public double? TreeRowHeight { get; set => field = ClampOpt( value, MinTreeRowHeight, MaxTreeRowHeight ); }
	public double? CellPadX { get; set => field = ClampOpt( value, MinCellPadX, MaxCellPadX ); }
	public double? Tracking { get; set => field = ClampOpt( value, MinTracking, MaxTracking ); }

	public static TypographyPreset PresetFor( TextSize size ) => size switch {
		TextSize.ExtraSmall => new( MinListFont, MinChromeFont, MinRowHeight, MinTreeRowHeight, MinCellPadX, 0.015 ),
		TextSize.Small => new( 11.0, 11.5, 24, 22, 4, 0.005 ),
		TextSize.Large => new( 16.0, 16.0, 43, 38, 9, 0.0 ),
		TextSize.ExtraLarge => new( MaxListFont, MaxChromeFont, MaxRowHeight, MaxTreeRowHeight, MaxCellPadX, 0.0 ),
		_ => new( DefaultListFont, DefaultChromeFont, DefaultRowHeight, DefaultTreeRowHeight, 6, 0.0 ),
	};

	public void ApplyPreset( TextSize size )
	{
		this.TextSize = size;
		this.ListFontSize = this.ChromeFontSize = this.RowHeightOverride = this.TreeRowHeight = this.CellPadX = this.Tracking = null;
	}

	[JsonIgnore] public double EffectiveListFontSize => this.ListFontSize ?? PresetFor( this.TextSize ).ListFont;
	[JsonIgnore] public double EffectiveChromeFontSize => ChromeFontSize ?? PresetFor( TextSize ).ChromeFont;
	[JsonIgnore] public double EffectiveRowHeight => RowHeightOverride ?? PresetFor( TextSize ).RowHeight;
	[JsonIgnore] public double EffectiveTreeRowHeight => TreeRowHeight ?? PresetFor( TextSize ).TreeRowHeight;
	[JsonIgnore] public double EffectiveCellPadX => CellPadX ?? PresetFor( TextSize ).CellPadX;
	[JsonIgnore] public double EffectiveTracking => Tracking ?? PresetFor( TextSize ).Tracking;
	[JsonIgnore] public int CharacterSpacing => ( int )Math.Round( EffectiveTracking * 1000.0 );
	[JsonIgnore] public double ColumnScale => Math.Clamp( EffectiveListFontSize / DefaultListFont, 0.72, 1.35 );
	[JsonIgnore]
	public bool HasCustomOverrides
		=> ListFontSize is not null || ChromeFontSize is not null || RowHeightOverride is not null
		|| TreeRowHeight is not null || CellPadX is not null || Tracking is not null;

	/// <summary>A table or list row's height for its normal (Medium, not comfortable) base height under current settings.</summary>
	public double RowHeight( double baseHeight )
		=> Math.Round( baseHeight * ( EffectiveRowHeight / DefaultRowHeight ) ) + ( ComfortableRowSpacing ? ComfortableRowExtra : 0 );

	/// <summary>Effective folder tree row height including optional comfortable spacing.</summary>
	public double EffectiveTreeHeight()
		=> Math.Round( EffectiveTreeRowHeight ) + ( ComfortableRowSpacing ? ComfortableRowExtra : 0 );

	private static double? ClampOpt( double? value, double min, double max )
		=> value is double v && double.IsFinite( v ) ? Math.Clamp( v, min, max ) : null;
}

/// <summary>Dependency graph pane sizing and cutoff settings stored in <see cref="WorkspaceLayoutSettings.ExtensionData"/>.</summary>
public sealed class GraphWorkspaceLayoutSettings
{
	public bool ShowGraphFoldersPane { get; set; } = true;
	public bool ShowGraphFilesPane { get; set; } = true;
	public double GraphFoldersWidth { get; set; } = 264;
	public double GraphFilesWidth { get; set; } = 260;
	public int GraphMaxDepth { get; set => field = Math.Clamp( value, 0, 99 ); }
	public int GraphMaxBreadth { get; set => field = Math.Clamp( value, 0, 999 ); }
	public int GraphMaxBranchDepth { get; set => field = Math.Clamp( value, 0, 99 ); }
}

[JsonSourceGenerationOptions( PropertyNameCaseInsensitive = true )]
[JsonSerializable( typeof( ThemeSettings ) )]
[JsonSerializable( typeof( AccessibilitySettings ) )]
[JsonSerializable( typeof( GraphWorkspaceLayoutSettings ) )]
[JsonSerializable( typeof( bool ) )]
[JsonSerializable( typeof( double ) )]
[JsonSerializable( typeof( int ) )]
public sealed partial class FullUiConfigJsonContext : JsonSerializerContext;

public static class FullUiConfigExtensions
{
	public const string ThemeSectionKey = "Theme";
	public const string AccessibilitySectionKey = "Accessibility";

	private sealed class ConfigAttachment( AppUiConfig owner )
	{
		public ThemeSettings? Theme;
		public AccessibilitySettings? Accessibility;
		public bool Hooked;

		public void EnsureHooked()
		{
			if( Hooked )
				return;
			Hooked = true;
			owner.Serializing += Flush;
		}

		public void Flush()
		{
			if( Theme is not null )
				owner.SetExtensionSection( ThemeSectionKey, Theme, FullUiConfigJsonContext.Default.ThemeSettings );
			if( Accessibility is not null ) {
				owner.Display.HighContrastText = Accessibility.HighContrastText;
				owner.Display.ComfortableRowSpacing = Accessibility.ComfortableRowSpacing;
				owner.SetExtensionSection( AccessibilitySectionKey, Accessibility, FullUiConfigJsonContext.Default.AccessibilitySettings );
			}
		}
	}

	private sealed class LayoutAttachment( WorkspaceLayoutSettings owner )
	{
		public GraphWorkspaceLayoutSettings? Graph;
		public bool Hooked;

		public void EnsureHooked()
		{
			if( Hooked )
				return;
			Hooked = true;
			owner.Serializing += Flush;
		}

		public void Flush()
		{
			if( Graph is null )
				return;
			Dictionary<string, JsonElement> ext = owner.ExtensionData ??= new( StringComparer.Ordinal );
			ext[ nameof( GraphWorkspaceLayoutSettings.ShowGraphFoldersPane ) ] = JsonSerializer.SerializeToElement( Graph.ShowGraphFoldersPane, FullUiConfigJsonContext.Default.Boolean );
			ext[ nameof( GraphWorkspaceLayoutSettings.ShowGraphFilesPane ) ] = JsonSerializer.SerializeToElement( Graph.ShowGraphFilesPane, FullUiConfigJsonContext.Default.Boolean );
			ext[ nameof( GraphWorkspaceLayoutSettings.GraphFoldersWidth ) ] = JsonSerializer.SerializeToElement( Graph.GraphFoldersWidth, FullUiConfigJsonContext.Default.Double );
			ext[ nameof( GraphWorkspaceLayoutSettings.GraphFilesWidth ) ] = JsonSerializer.SerializeToElement( Graph.GraphFilesWidth, FullUiConfigJsonContext.Default.Double );
			ext[ nameof( GraphWorkspaceLayoutSettings.GraphMaxDepth ) ] = JsonSerializer.SerializeToElement( Graph.GraphMaxDepth, FullUiConfigJsonContext.Default.Int32 );
			ext[ nameof( GraphWorkspaceLayoutSettings.GraphMaxBreadth ) ] = JsonSerializer.SerializeToElement( Graph.GraphMaxBreadth, FullUiConfigJsonContext.Default.Int32 );
			ext[ nameof( GraphWorkspaceLayoutSettings.GraphMaxBranchDepth ) ] = JsonSerializer.SerializeToElement( Graph.GraphMaxBranchDepth, FullUiConfigJsonContext.Default.Int32 );
		}
	}

	private static readonly ConditionalWeakTable<AppUiConfig, ConfigAttachment> ConfigAttachments = new();
	private static readonly ConditionalWeakTable<WorkspaceLayoutSettings, LayoutAttachment> LayoutAttachments = new();

	public static ThemeSettings GetTheme( this AppUiConfig config )
	{
		ArgumentNullException.ThrowIfNull( config );
		ConfigAttachment attachment = ConfigAttachments.GetValue( config, static c => new ConfigAttachment( c ) );
		attachment.EnsureHooked();
		return attachment.Theme ??= config.GetExtensionSection( ThemeSectionKey, FullUiConfigJsonContext.Default.ThemeSettings );
	}

	public static void SetTheme( this AppUiConfig config, ThemeSettings value )
	{
		ArgumentNullException.ThrowIfNull( config );
		ThemeSettings next = value ?? new();
		ConfigAttachment attachment = ConfigAttachments.GetValue( config, static c => new ConfigAttachment( c ) );
		attachment.EnsureHooked();
		attachment.Theme = next;
		config.SetExtensionSection( ThemeSectionKey, next, FullUiConfigJsonContext.Default.ThemeSettings );
	}

	public static AccessibilitySettings GetAccessibility( this AppUiConfig config )
	{
		ArgumentNullException.ThrowIfNull( config );
		ConfigAttachment attachment = ConfigAttachments.GetValue( config, static c => new ConfigAttachment( c ) );
		attachment.EnsureHooked();
		if( attachment.Accessibility is not null )
			return attachment.Accessibility;

		bool hasSaved = config.ExtensionData?.ContainsKey( AccessibilitySectionKey ) == true;
		AccessibilitySettings acc = config.GetExtensionSection( AccessibilitySectionKey, FullUiConfigJsonContext.Default.AccessibilitySettings );
		if( !hasSaved ) {
			acc.HighContrastText = config.Display.HighContrastText;
			acc.ComfortableRowSpacing = config.Display.ComfortableRowSpacing;
		}
		attachment.Accessibility = acc;
		return acc;
	}

	public static void SetAccessibility( this AppUiConfig config, AccessibilitySettings value )
	{
		ArgumentNullException.ThrowIfNull( config );
		AccessibilitySettings next = value ?? new();
		ConfigAttachment attachment = ConfigAttachments.GetValue( config, static c => new ConfigAttachment( c ) );
		attachment.EnsureHooked();
		attachment.Accessibility = next;
		config.Display.HighContrastText = next.HighContrastText;
		config.Display.ComfortableRowSpacing = next.ComfortableRowSpacing;
		config.SetExtensionSection( AccessibilitySectionKey, next, FullUiConfigJsonContext.Default.AccessibilitySettings );
	}

	public static GraphWorkspaceLayoutSettings GetGraphLayout( this WorkspaceLayoutSettings layout )
	{
		ArgumentNullException.ThrowIfNull( layout );
		LayoutAttachment attachment = LayoutAttachments.GetValue( layout, static l => new LayoutAttachment( l ) );
		attachment.EnsureHooked();
		if( attachment.Graph is not null )
			return attachment.Graph;

		GraphWorkspaceLayoutSettings graph = new();
		if( layout.ExtensionData is { } ext ) {
			if( TryReadBool( ext, nameof( GraphWorkspaceLayoutSettings.ShowGraphFoldersPane ), out bool showFolders ) )
				graph.ShowGraphFoldersPane = showFolders;
			if( TryReadBool( ext, nameof( GraphWorkspaceLayoutSettings.ShowGraphFilesPane ), out bool showFiles ) )
				graph.ShowGraphFilesPane = showFiles;
			if( TryReadDouble( ext, nameof( GraphWorkspaceLayoutSettings.GraphFoldersWidth ), out double foldersWidth ) )
				graph.GraphFoldersWidth = foldersWidth;
			if( TryReadDouble( ext, nameof( GraphWorkspaceLayoutSettings.GraphFilesWidth ), out double filesWidth ) )
				graph.GraphFilesWidth = filesWidth;
			if( TryReadInt( ext, nameof( GraphWorkspaceLayoutSettings.GraphMaxDepth ), out int maxDepth ) )
				graph.GraphMaxDepth = maxDepth;
			if( TryReadInt( ext, nameof( GraphWorkspaceLayoutSettings.GraphMaxBreadth ), out int maxBreadth ) )
				graph.GraphMaxBreadth = maxBreadth;
			if( TryReadInt( ext, nameof( GraphWorkspaceLayoutSettings.GraphMaxBranchDepth ), out int maxBranchDepth ) )
				graph.GraphMaxBranchDepth = maxBranchDepth;
		}

		attachment.Graph = graph;
		return graph;
	}

	/// <summary>
	/// Phase 0 schema registration helper called by <c>FullEditionModule.RegisterSchema</c> before settings preload.
	/// Registers <see cref="FullUiConfigJsonContext"/>, Full settings section schemas, and corrupt-section recoverers.
	/// </summary>
	public static void RegisterSchema( ISchemaRegistry schema )
	{
		ArgumentNullException.ThrowIfNull( schema );
		schema.RegisterJsonTypeInfoResolver( FullUiConfigJsonContext.Default );

		if( !schema.SettingsSchemas.TryGet( ThemeSectionKey, out _ ) ) {
			schema.SettingsSchemas.Add( new SettingsSectionDescriptor<ThemeSettings>(
				ThemeSectionKey,
				FullUiConfigJsonContext.Default.ThemeSettings,
				static () => new ThemeSettings() ) );
		}

		if( !schema.SettingsSchemas.TryGet( AccessibilitySectionKey, out _ ) ) {
			schema.SettingsSchemas.Add( new SettingsSectionDescriptor<AccessibilitySettings>(
				AccessibilitySectionKey,
				FullUiConfigJsonContext.Default.AccessibilitySettings,
				static () => new AccessibilitySettings() ) );
		}

		schema.RegisterUiConfigSectionRecoverer( ThemeSectionKey, static ( cfg, el ) => {
			if( JsonSerializer.Deserialize( el, FullUiConfigJsonContext.Default.ThemeSettings ) is { } val ) {
				cfg.SetTheme( val );
			}
		} );

		schema.RegisterUiConfigSectionRecoverer( AccessibilitySectionKey, static ( cfg, el ) => {
			if( JsonSerializer.Deserialize( el, FullUiConfigJsonContext.Default.AccessibilitySettings ) is { } val ) {
				cfg.SetAccessibility( val );
			}
		} );
	}

	private static bool TryReadBool( Dictionary<string, JsonElement> ext, string key, out bool value )
	{
		if( ext.TryGetValue( key, out JsonElement el ) && ( el.ValueKind == JsonValueKind.True || el.ValueKind == JsonValueKind.False ) ) {
			value = el.GetBoolean();
			return true;
		}
		value = default;
		return false;
	}

	private static bool TryReadDouble( Dictionary<string, JsonElement> ext, string key, out double value )
	{
		if( ext.TryGetValue( key, out JsonElement el ) && el.ValueKind == JsonValueKind.Number && el.TryGetDouble( out value ) ) {
			return true;
		}
		value = default;
		return false;
	}

	private static bool TryReadInt( Dictionary<string, JsonElement> ext, string key, out int value )
	{
		if( ext.TryGetValue( key, out JsonElement el ) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32( out value ) ) {
			return true;
		}
		value = default;
		return false;
	}
}