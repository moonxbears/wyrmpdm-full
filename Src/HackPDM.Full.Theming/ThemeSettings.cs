using System.ComponentModel;
using System.Text.Json.Serialization;

using HackPDM.Core.Primitives;

namespace HackPDM.Full.Theming;

public sealed class FormNameJsonConverter() : SafeEnumJsonConverter<FormName>( FormName.Default );

/// <summary>Which base theme the app uses.</summary>
[JsonConverter( typeof( SafeEnumJsonConverter<AppThemeMode> ) )]
public enum AppThemeMode
{
	/// <summary>Follow the operating system's light/dark setting.</summary>
	System,
	Light,
	Dark,
}

/// <summary>
/// The saved theme: the base mode plus per-color overrides for each base theme. Stored in
/// AppConfig.json under "Theme" and applied at startup.
/// </summary>
public sealed class ThemeSettings
{
	/// <summary>
	/// The base light/dark theme. With no <see cref="Palette"/>, <see cref="AppThemeMode.System"/> (the default) follows
	/// the operating system's light/dark setting; Light and Dark come from settings saved before the presets.
	/// </summary>
	public AppThemeMode Mode
	{
		get;
		set => field = EnumPresets.ValidOr( value, AppThemeMode.System );
	} = AppThemeMode.System;

	/// <summary>The color preset the user chose; null to follow <see cref="Mode"/> (by default the system setting).</summary>
	[JsonConverter( typeof( NullableSafeEnumJsonConverter<PaletteName> ) )]
	public PaletteName? Palette
	{
		get;
		set => field = value is { } p && Enum.IsDefined( p ) ? p : null;
	}

	/// <summary>The shape preset.</summary>
	[JsonConverter( typeof( FormNameJsonConverter ) )]
	public FormName Form
	{
		get;
		set => field = EnumPresets.ValidOr( value, FormName.Default );
	} = FormName.Default;

	/// <summary>Whether folder trees draw branching guide lines connecting parent and child folders.</summary>
	public bool ShowTreeBranchLines { get; set; } = true;

	/// <summary>True when no preset is chosen and the theme follows the system's light/dark setting.</summary>
	[JsonIgnore]
	public bool FollowsSystem => Palette is null && Mode == AppThemeMode.System;

	/// <summary>
	/// The color preset in use: <see cref="Palette"/> when one is chosen; otherwise Light or Dark from <see cref="Mode"/>,
	/// and for <see cref="AppThemeMode.System"/> the one matching the system setting.
	/// </summary>
	/// <param name="systemIsDark">Whether the operating system is in dark mode.</param>
	public PaletteName ResolvePalette( bool systemIsDark ) => Palette is { } p && Enum.IsDefined( p )
		? p
		: Mode switch
		{
			AppThemeMode.Light => PaletteName.Light,
			AppThemeMode.Dark => PaletteName.Dark,
			_ => systemIsDark ? PaletteName.Dark : PaletteName.Light,
		};

	/// <summary>Material color role → color as "#AARRGGBB", used while the light theme is active.</summary>
	public Dictionary<string, string> Light { get; set => field = value ?? []; } = [];

	/// <summary>Material color role → color as "#AARRGGBB", used while the dark theme is active.</summary>
	public Dictionary<string, string> Dark { get; set => field = value ?? []; } = [];

	/// <summary>Picks the color overrides for one base theme.</summary>
	/// <param name="dark">Whether the dark theme is active.</param>
	/// <returns>The live <see cref="Dark"/> or <see cref="Light"/> dictionary (not a copy), so changes to it are saved with the settings.</returns>
	public Dictionary<string, string> OverridesFor( bool dark ) => dark ? Dark : Light;
}

/// <summary>One theme color the user can change.</summary>
/// <param name="Key">The Material color role (<see cref="MaterialRoles"/>), e.g. "Primary" or "SurfaceContainerLow".</param>
/// <param name="Label">Name shown in the editor.</param>
/// <param name="Group">Section in the editor.</param>
/// <param name="Description">What the color is used for.</param>
[Bindable( true )]
public sealed record ThemeColorKey( string Key, string Label, string Group, string Description );

/// <summary>
/// The theme colors exposed in the editor: the Material color roles. Changing one recolors every control that uses it,
/// and the Windows (Fluent) brushes derived from it (<see cref="MaterialRoles.FluentBrushes"/>).
/// </summary>
public static class ThemeColorCatalog
{
	public static IReadOnlyList<ThemeColorKey> All => MaterialRoles.All;
}
