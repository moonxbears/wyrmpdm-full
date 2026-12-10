using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using HackPDM.Core.Configuration;
using HackPDM.Core.Primitives;
using HackPDM.Full.Graph;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Full.Presentation.Themes;
using HackPDM.Full.Theming;
using HackPDM.Infrastructure;
using HackPDM.Presentation.Contracts;
using HackPDM.Storage;
using HackPDM.UI.Kernel.Contracts;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

using Uno.Themes;

using Color = Windows.UI.Color;

namespace HackPDM.Themes;

/// <summary>Full edition theme controller: applies, edits, and saves Material presets, forms, and per-color overrides.</summary>
public sealed class FullThemeService : IThemeController
{
	private const string PageBackgroundKey = "ApplicationPageBackgroundThemeBrush";
	private const int ColorDragCoalesceMs = 30;
	public const string PanelStrokeKey = "HackPanelStrokeBrush";
	public const string PanelCornerKey = "HackPanelCornerRadius";
	public const string PanelThicknessKey = "HackPanelBorderThickness";
	public const string TableViewRowAlternateKey = "TableViewRowBackgroundAlternate";
	public const string SmokeThemeVariable = "HACKPDM_SMOKE_THEME";

	private sealed record ThemeDictionaryBinding(
		ResourceDictionary? ThemeDictionary,
		(string Role, string ColorKey)[] ColorEntries,
		(string Role, SolidColorBrush Brush)[] RoleBrushes,
		(string Key, SolidColorBrush Brush)[] FluentBrushes,
		(string Role, SolidColorBrush Brush)[] AppBrushes,
		LinearGradientBrush? TabUnderlineBrush,
		ResourceDictionary? OverrideDictionary );

	private static readonly (string Role, string ColorKey)[] NonAppMaterialColorKeys = MaterialRoles.Names
		.Where( static r => !MaterialRoles.IsAppRole( r ) )
		.Select( static r => (r, MaterialRoles.ColorKey( r )) )
		.ToArray();

	private readonly IUiConfigStore _configStore;
	private readonly ISmokeTestBootstrap? _smoke;
	private readonly List<WeakReference<FrameworkElement>> _roots = [];
	private readonly ConditionalWeakTable<FrameworkElement, SolidColorBrush> _ownedBackgrounds = [];
	private readonly Dictionary<string, ThemeDictionaryBinding[]> _themeBindingsByKey = new( StringComparer.Ordinal );

	private (PaletteName Palette, bool HighContrast, IReadOnlyDictionary<string, uint> Scheme)? _startupApplied;
	private bool _startupDark;
	private FormName _startupForm;
	private bool _initializedFromConfig;
	private IReadOnlyDictionary<string, uint> _applied;
	private ThemeSettings _savedSettings;
	private ThemeSettings _settings;
	private DispatcherQueueTimer? _coalesceTimer;
	private bool _themeChangePending;
	private int _themeUpdateVersion;
	private bool _pendingApplyMode;
	private bool _bindingsPrewarmed;
	private ResourceDictionary? _cachedResourcesRoot;
	private (ResourceDictionary Dict, BaseTheme? Base)[]? _themeableDictionaries;

	public FullThemeService( IUiConfigStore configStore, ISmokeTestBootstrap? smoke = null )
	{
		_configStore = configStore;
		_smoke = smoke;
		_startupDark = Application.Current?.RequestedTheme == ApplicationTheme.Dark;
		SystemIsDark = _startupDark;
		_settings = ThemeRules.CloneSettings( configStore.GlobalData.GetTheme() );
		_savedSettings = ThemeRules.CloneSettings( _settings );
		_startupForm = _settings.Form;
		_applied = ThemePresets.Palette( Palette ).Scheme;
	}

	public bool SystemIsDark { get; private set; }
	public PaletteName Palette => _settings.ResolvePalette( SystemIsDark );
	public bool FollowsSystem => _settings.FollowsSystem;
	public FormName Form => _settings.Form;
	public bool StyleNeedsRestart => ThemeRules.StyleNeedsRestart( _settings.Form, _startupForm );
	public GraphTheme GraphTheme => GraphThemes.From( Palette, Form, _applied );
	public bool ShowTreeBranchLines => _settings.ShowTreeBranchLines;
	public bool HighContrastText => _configStore.GlobalData.GetAccessibility().HighContrastText;
	public bool IsDarkActive => ThemePresets.Palette( Palette ).IsDark;
	public ArgbColor AlternateRowColor => ArgbColor.FromPacked( ThemePresets.AlternateRowTint( _applied, IsDarkActive ) );
	public bool NeedsRestart => ThemeRules.NeedsRestart( Palette, _startupDark );
	public bool HasUnsavedChanges => !ThemeRules.SettingsEqual( _settings, _savedSettings );
	public string SavePath => AppSettingsStore.FilePath;
	private bool PresetApplies => ThemeRules.PresetApplies( Palette, _startupDark );

	public event Action? ThemeChanged;
	public event Action? BranchLinesChanged;

	public (PaletteName Palette, FormName Form) ResolveStartupTheme( ThemeSettings saved )
	{
#if SMOKE_TESTS
		if( this._smoke?.IsEnabled == true
			&& Environment.GetEnvironmentVariable( SmokeThemeVariable )?.Split( ':' ) is [ string palette, string form ] ) {
			return (ThemePresets.ParsePalette( palette ), ThemePresets.ParseForm( form ));
		}
#endif
		return (saved.ResolvePalette( SystemIsDark ), saved.Form);
	}

	public void ApplyStartupResources( ResourceDictionary resources, ApplicationTheme requestedTheme, AppUiConfig savedConfig )
	{
		bool deferCompactRemoval = !_initializedFromConfig;
		_initializedFromConfig = true;

		SystemIsDark = requestedTheme == ApplicationTheme.Dark;
		ThemeSettings savedTheme = savedConfig.GetTheme();
		AccessibilitySettings accessibility = savedConfig.GetAccessibility();
		(PaletteName palette, FormName form) = ResolveStartupTheme( savedTheme );

		_settings = ThemeRules.CloneSettings( savedTheme );
		if( !_settings.FollowsSystem ) {
			_settings.Palette = palette;
			_settings.Mode = ThemePresets.Palette( palette ).IsDark ? AppThemeMode.Dark : AppThemeMode.Light;
		}
		_settings.Form = form;
		_savedSettings = ThemeRules.CloneSettings( _settings );
		_startupForm = form;

		AppPalette resolved = ThemePresets.Palette( palette );
		_startupDark = resolved.IsDark;

		ApplyStartupResourcesCore(
			resources, palette, form,
			savedTheme.OverridesFor( resolved.IsDark ),
			savedTheme.Light, savedTheme.Dark,
			accessibility.HighContrastText, deferCompactRemoval );

		DropUnknownOverrides( savedTheme );
		ApplyScheme( skipThemeDictionaryWalk: MatchesStartupApplied( palette ) );
		UpdateDerivedBrushes( updatePanel: true );
	}

	public void Attach( Window window )
	{
		if( window.Content is not FrameworkElement root )
			return;
		_roots.RemoveAll( r => !r.TryGetTarget( out FrameworkElement? existing ) || ReferenceEquals( existing, root ) );
		_roots.Add( new( root ) );
		EnsureOwnedBackground( root );
		ApplyMode( root );
		if( !_bindingsPrewarmed && window.DispatcherQueue is { } dq ) {
			_bindingsPrewarmed = true;
			dq.TryEnqueue( DispatcherQueuePriority.Low, PrewarmThemeBindings );
		}
	}

	public void SetPalette( PaletteName? palette )
	{
		if( palette is null ? _settings.FollowsSystem : _settings.Palette == palette )
			return;
		_settings.Palette = palette;
		_settings.Mode = palette is { } p
			? ( ThemePresets.Palette( p ).IsDark ? AppThemeMode.Dark : AppThemeMode.Light )
			: AppThemeMode.System;
		PersistPresetChoice();
		ApplyUpdate( recolorScheme: true, updatePanel: true, applyMode: true, deferNotify: true );
	}

	public void SetForm( FormName form )
	{
		if( _settings.Form == form )
			return;
		_settings.Form = form;
		PersistPresetChoice();
		ApplyUpdate( recolorScheme: false, updatePanel: true, applyMode: false, deferNotify: true );
	}

	public void SetHighContrastText( bool on )
	{
		AccessibilitySettings accessibility = _configStore.GlobalData.GetAccessibility();
		if( accessibility.HighContrastText == on )
			return;
		accessibility.HighContrastText = on;
		_configStore.GlobalData.SetAccessibility( accessibility );
		_configStore.SaveSafe();
		ApplyUpdate( recolorScheme: true, updatePanel: false, applyMode: false, deferNotify: false );
	}

	public void SetShowTreeBranchLines( bool show, bool persistImmediately = true )
	{
		bool changed = _settings.ShowTreeBranchLines != show;
		if( changed )
			_settings.ShowTreeBranchLines = show;
		if( persistImmediately ) {
			_savedSettings.ShowTreeBranchLines = show;
			ThemeSettings current = _configStore.GlobalData.GetTheme();
			current.ShowTreeBranchLines = show;
			_configStore.GlobalData.SetTheme( current );
		}
		if( changed )
			BranchLinesChanged?.Invoke();
	}

	public IReadOnlyDictionary<string, uint> GetEffectiveScheme()
		=> ThemeRules.EffectiveScheme( ThemePresets.Palette( Palette ), _settings.OverridesFor( IsDarkActive ) );

	public ArgbColor? GetColor( string key )
		=> MaterialRoles.IsRole( key ) ? ArgbColor.FromPacked( GetEffectiveScheme()[ key ] ) : null;

	public bool IsOverridden( string key ) => _settings.OverridesFor( IsDarkActive ).ContainsKey( key );

	public void SetColor( string key, ArgbColor color )
	{
		if( NeedsRestart || !MaterialRoles.IsRole( key ) )
			return;
		_settings.OverridesFor( _startupDark )[ key ] = color.ToString();
		ScheduleCoalescedThemeChanged();
	}

	public void ResetColor( string key )
	{
		if( !NeedsRestart && _settings.OverridesFor( _startupDark ).Remove( key ) )
			ApplyUpdate( recolorScheme: true, updatePanel: false, applyMode: false, deferNotify: false );
	}

	public void ResetAll()
	{
		if( NeedsRestart )
			return;
		_settings.OverridesFor( _startupDark ).Clear();
		ApplyUpdate( recolorScheme: true, updatePanel: false, applyMode: false, deferNotify: false );
	}

	public void Revert()
	{
		_settings = ThemeRules.CloneSettings( _savedSettings );
		ApplyUpdate( recolorScheme: true, updatePanel: true, applyMode: true, deferNotify: false );
	}

	public void Save()
	{
		_savedSettings = PrepareSaveSnapshot();
		_configStore.Save();
	}

	public async Task SaveAsync()
	{
		ThemeSettings previousGlobal = _configStore.GlobalData.GetTheme();
		ThemeSettings snapshot = PrepareSaveSnapshot();
		try {
			await _configStore.SaveAsync();
			_savedSettings = snapshot;
		} catch {
			_configStore.GlobalData.SetTheme( previousGlobal );
			throw;
		}
	}

	// ------------------------------------------------------------------ startup & scheme application

	private void ApplyStartupResourcesCore(
		ResourceDictionary resources,
		PaletteName palette,
		FormName form,
		IReadOnlyDictionary<string, string>? activeOverrides,
		IReadOnlyDictionary<string, string>? lightOverrides,
		IReadOnlyDictionary<string, string>? darkOverrides,
		bool highContrastText,
		bool deferCompactRemoval )
	{
		AppPalette resolved = ThemePresets.Palette( palette );
		IReadOnlyDictionary<string, uint> active = ThemeRules.DisplayScheme( resolved, activeOverrides, highContrastText );
		IReadOnlyDictionary<string, uint> light = resolved.IsDark
			? ThemeRules.DisplayScheme( ThemePresets.Palette( PaletteName.Light ), lightOverrides, highContrastText )
			: active;
		IReadOnlyDictionary<string, uint> dark = resolved.IsDark
			? active
			: ThemeRules.DisplayScheme( ThemePresets.Palette( PaletteName.Dark ), darkOverrides, highContrastText );

		ApplySchemeResources( resources, active, light, dark, resolved.IsDark );
		AppForm f = ThemePresets.Form( form );
		resources[ "ControlCornerRadius" ] = new CornerRadius( f.ControlCornerRadius );
		resources[ "OverlayCornerRadius" ] = new CornerRadius( f.OverlayCornerRadius );
		CornerRadius panelCorner = new( f.PanelCornerRadius );
		Thickness panelThickness = new( f.PanelBorderThickness );
		resources[ PanelCornerKey ] = panelCorner;
		resources[ PanelThicknessKey ] = panelThickness;
		foreach( string key in ( string[] )[ "Default", "Light", "Dark" ] ) {
			if( TryGetThemeDict( resources, key ) is not { } td )
				continue;
			td[ PanelCornerKey ] = panelCorner;
			td[ PanelThicknessKey ] = panelThickness;
		}
		uint activePanelStroke = ThemePresets.PanelStroke( resolved, f );
		uint lightPanelStroke = ThemePresets.PanelStroke( resolved.IsDark ? ThemePresets.Palette( PaletteName.Light ) : resolved, f );
		uint darkPanelStroke = ThemePresets.PanelStroke( resolved.IsDark ? resolved : ThemePresets.Palette( PaletteName.Dark ), f );
		RecolorIn( resources, PanelStrokeKey, activePanelStroke );
		foreach( (string key, uint stroke) in new[] { ("Default", activePanelStroke), ("Light", lightPanelStroke), ("Dark", darkPanelStroke) } ) {
			if( TryGetThemeDict( resources, key ) is { } td ) {
				RecolorIn( td, PanelStrokeKey, stroke );
			}
		}
		foreach( (string dictKey, IReadOnlyDictionary<string, uint> scheme) in new[] { ("Default", active), ("Light", light), ("Dark", dark) } ) {
			this.RecolorThemeDictionaries( resources, dictKey, scheme, MaterialRoles.FluentBrushes( scheme ) );
		}
		if( !deferCompactRemoval && !f.CompactDensity && FindCompactDictionary( resources ) is { } compact )
			resources.MergedDictionaries.Remove( compact );
		_startupApplied = (palette, highContrastText, active);
	}

	private static void ApplySchemeResources(
		ResourceDictionary resources,
		IReadOnlyDictionary<string, uint> activeScheme,
		IReadOnlyDictionary<string, uint> lightScheme,
		IReadOnlyDictionary<string, uint> darkScheme,
		bool activeIsDark )
	{
		ResourceDictionary colorOverride = new();
		colorOverride.ThemeDictionaries[ "Light" ] = BuildThemeColors( lightScheme );
		colorOverride.ThemeDictionaries[ "Dark" ] = BuildThemeColors( darkScheme );
		int themes = 0;
#pragma warning disable CS0618
		foreach( BaseTheme theme in EnumerateDictionaries( resources ).OfType<BaseTheme>() ) {
			theme.ColorOverrideDictionary = colorOverride;
			themes++;
		}
#pragma warning restore CS0618
		if( themes == 0 )
			HackLogger.Warn( nameof( FullThemeService ), "No Material theme found in the app resources; the color preset only recolors brushes." );

		foreach( (string key, IReadOnlyDictionary<string, uint> scheme, bool isDark) in new[] { ("Default", activeScheme, activeIsDark), ("Light", lightScheme, false), ("Dark", darkScheme, true) } ) {
			if( TryGetThemeDict( resources, key ) is not { } td ) {
				continue;
			}
			foreach( string role in MaterialRoles.Names.Where( MaterialRoles.IsAppRole ) ) {
				td[ MaterialRoles.ColorKey( role ) ] = UiColors.ToUiColor( scheme[ role ] );
				RecolorIn( td, MaterialRoles.BrushKey( role ), scheme[ role ] );
			}
			RecolorIn( td, TableViewRowAlternateKey, ThemePresets.AlternateRowTint( scheme, isDark ) );
		}

		static ResourceDictionary BuildThemeColors( IReadOnlyDictionary<string, uint> scheme )
		{
			ResourceDictionary colors = new();
			foreach( (string role, string colorKey) in NonAppMaterialColorKeys ) {
				colors[ colorKey ] = UiColors.ToUiColor( scheme[ role ] );
			}
			return colors;
		}
	}

	private void ApplyScheme( bool skipThemeDictionaryWalk = false )
	{
		AppPalette targetPalette = ThemePresets.Palette( Palette );
		IReadOnlyDictionary<string, uint> scheme = ThemeRules.DisplayScheme(
			targetPalette, _settings.OverridesFor( targetPalette.IsDark ), HighContrastText );
		IReadOnlyDictionary<string, uint> fluentBrushes = MaterialRoles.FluentBrushes( scheme );
		ResourceDictionary resources = Application.Current.Resources;

		foreach( (string key, string role) in MaterialRoles.AppBrushes ) {
			RecolorIn( resources, key, scheme[ role ] );
		}
		if( ThemeResources.TryGetBrush<LinearGradientBrush>( MaterialRoles.TabUnderlineBrushKey ) is { GradientStops.Count: >= 4 } underline ) {
			Color primary = UiColors.ToUiColor( scheme[ MaterialRoles.Primary ] );
			underline.GradientStops[ ^2 ].Color = primary;
			underline.GradientStops[ ^1 ].Color = primary;
		}

		string targetDictKey = targetPalette.IsDark ? "Dark" : "Light";
		if( this.PresetApplies ) {
			foreach( string role in MaterialRoles.Names ) {
				RecolorIn( resources, MaterialRoles.BrushKey( role ), scheme[ role ] );
			}
			foreach( (string key, uint argb) in fluentBrushes ) {
				RecolorIn( resources, key, argb );
			}
		} else if( fluentBrushes.TryGetValue( "AccentFillColorDefaultBrush", out uint accentArgb ) ) {
			RecolorIn( resources, "AccentFillColorDefaultBrush", accentArgb );
		}

		if( !skipThemeDictionaryWalk ) {
			foreach( string dictKey in PresetApplies ? [ targetDictKey, "Default" ] : ( string[] )[ targetDictKey ] )
				RecolorThemeDictionaries( resources, dictKey, scheme, fluentBrushes );
		}
		_applied = scheme;
	}

	private void RecolorThemeDictionaries(
		ResourceDictionary resources,
		string themeKey,
		IReadOnlyDictionary<string, uint> scheme,
		IReadOnlyDictionary<string, uint> fluentBrushes )
	{
		foreach( ThemeDictionaryBinding binding in GetThemeBindings( resources, themeKey, fluentBrushes ) ) {
			if( binding.ThemeDictionary is { } td ) {
				foreach( (string role, string colorKey) in binding.ColorEntries ) {
					SetColorIfChanged( td, colorKey, scheme[ role ] );
				}
				foreach( (string role, SolidColorBrush brush) in binding.RoleBrushes ) {
					SetBrushColor( brush, scheme[ role ] );
				}
				foreach( (string key, SolidColorBrush brush) in binding.FluentBrushes ) {
					if( fluentBrushes.TryGetValue( key, out uint argb ) ) {
						SetBrushColor( brush, argb );
					}
				}
				foreach( (string role, SolidColorBrush brush) in binding.AppBrushes ) {
					SetBrushColor( brush, scheme[ role ] );
				}
				if( binding.TabUnderlineBrush is { GradientStops.Count: >= 4 } underline ) {
					Color primary = UiColors.ToUiColor( scheme[ MaterialRoles.Primary ] );
					if( underline.GradientStops[ ^2 ].Color != primary ) {
						underline.GradientStops[ ^2 ].Color = primary;
					}
					if( underline.GradientStops[ ^1 ].Color != primary ) {
						underline.GradientStops[ ^1 ].Color = primary;
					}
				}
			}
			if( binding.OverrideDictionary is { } od ) {
				foreach( (string role, string colorKey) in NonAppMaterialColorKeys ) {
					SetColorIfChanged( od, colorKey, scheme[ role ] );
				}
			}
		}
	}

	private ThemeDictionaryBinding[] GetThemeBindings(
		ResourceDictionary root,
		string themeKey,
		IReadOnlyDictionary<string, uint> fluentBrushes )
	{
		(ResourceDictionary Dict, BaseTheme? Base)[] dictionaries = GetThemeableDictionaries( root );
		if( _themeBindingsByKey.TryGetValue( themeKey, out ThemeDictionaryBinding[]? cached ) )
			return cached;

		List<ThemeDictionaryBinding> bindings = [];
		foreach( (ResourceDictionary dict, BaseTheme? baseTheme) in dictionaries ) {
			ResourceDictionary? td = TryGetThemeDict( dict, themeKey );
			List<(string Role, string ColorKey)> colorEntries = [];
			List<(string Role, SolidColorBrush Brush)> roleBrushes = [];
			List<(string Key, SolidColorBrush Brush)> fluentTargets = [];
			List<(string Role, SolidColorBrush Brush)> appTargets = [];
			LinearGradientBrush? tabUnderline = null;

			if( td is not null ) {
				foreach( string role in MaterialRoles.Names ) {
					string colorKey = MaterialRoles.ColorKey( role );
					if( td.ContainsKey( colorKey ) )
						colorEntries.Add( (role, colorKey) );
					if( td.TryGetValue( MaterialRoles.BrushKey( role ), out object? b ) && b is SolidColorBrush sb )
						roleBrushes.Add( (role, sb) );
				}
				foreach( string key in fluentBrushes.Keys ) {
					if( td.TryGetValue( key, out object? fb ) && fb is SolidColorBrush fsb )
						fluentTargets.Add( (key, fsb) );
				}
				foreach( (string key, string role) in MaterialRoles.AppBrushes ) {
					if( td.TryGetValue( key, out object? ab ) && ab is SolidColorBrush asb ) {
						appTargets.Add( (role, asb) );
					}
				}
				if( td.TryGetValue( MaterialRoles.TabUnderlineBrushKey, out object? ub )
					&& ub is LinearGradientBrush lgb
					&& lgb.GradientStops.Count >= 4 ) {
					tabUnderline = lgb;
				}
			}

#pragma warning disable CS0618
			ResourceDictionary? od = baseTheme?.ColorOverrideDictionary is { } overrideDict
				? TryGetThemeDict( overrideDict, themeKey )
				: null;
#pragma warning restore CS0618
			if( colorEntries.Count > 0
				|| roleBrushes.Count > 0
				|| fluentTargets.Count > 0
				|| appTargets.Count > 0
				|| tabUnderline is not null
				|| od is not null ) {
				bindings.Add( new ThemeDictionaryBinding(
					td,
					[ .. colorEntries ],
					[ .. roleBrushes ],
					[ .. fluentTargets ],
					[ .. appTargets ],
					tabUnderline,
					od ) );
			}
		}
		return _themeBindingsByKey[ themeKey ] = [ .. bindings ];
	}

	private (ResourceDictionary Dict, BaseTheme? Base)[] GetThemeableDictionaries( ResourceDictionary root )
	{
		if( ReferenceEquals( _cachedResourcesRoot, root ) && _themeableDictionaries is { } cached )
			return cached;
		_themeBindingsByKey.Clear();
		_cachedResourcesRoot = root;
#pragma warning disable CS0618
		return _themeableDictionaries =
		[
			.. EnumerateDictionaries( root )
				.Select( static d => (Dict: d, Base: d as BaseTheme) )
				.Where( static pair => pair.Dict.ThemeDictionaries.Count > 0 || pair.Base is not null )
		];
#pragma warning restore CS0618
	}

	// ------------------------------------------------------------------ refresh, coalescing & helpers

	private void ApplyUpdate( bool recolorScheme, bool updatePanel, bool applyMode, bool deferNotify )
	{
		CancelDeferredThemeChanged();
		if( recolorScheme )
			ApplyScheme();
		UpdateDerivedBrushes( updatePanel );
		if( deferNotify ) {
			if( !applyMode )
				ApplyToRoots( applyMode: false );
			ScheduleModeAndThemeChanged( applyMode );
			return;
		}
		ApplyToRoots( applyMode );
		ThemeChanged?.Invoke();
	}

	private void ScheduleModeAndThemeChanged( bool applyMode )
	{
		_pendingApplyMode |= applyMode;
		int version = ++_themeUpdateVersion;
		if( DispatcherQueue.GetForCurrentThread() is not { } dq ) {
			FlushPendingMode();
			ThemeChanged?.Invoke();
			return;
		}
		dq.TryEnqueue( DispatcherQueuePriority.Low, () => {
			if( version != _themeUpdateVersion )
				return;
			FlushPendingMode();
			dq.TryEnqueue( DispatcherQueuePriority.Low, () => {
				if( version == _themeUpdateVersion )
					ThemeChanged?.Invoke();
			} );
		} );
	}

	private void FlushPendingMode()
	{
		if( !_pendingApplyMode )
			return;
		_pendingApplyMode = false;
		ApplyToRoots( applyMode: true );
	}

	private void PrewarmThemeBindings()
	{
		if( Application.Current?.Resources is not { } resources )
			return;
		IReadOnlyDictionary<string, uint> fluentBrushes = MaterialRoles.FluentBrushes( _applied );
		foreach( string key in ( string[] )[ "Light", "Dark", "Default" ] )
			_ = GetThemeBindings( resources, key, fluentBrushes );
	}

	private void PersistPresetChoice()
	{
		ThemeSettings stored = _configStore.GlobalData.GetTheme();
		foreach( ThemeSettings target in new[] { _savedSettings, stored } ) {
			target.Palette = _settings.Palette;
			target.Mode = _settings.Mode;
			target.Form = _settings.Form;
		}
		_configStore.GlobalData.SetTheme( stored );
		_configStore.SaveSafe();
	}

	private void UpdateDerivedBrushes( bool updatePanel )
	{
		ResourceDictionary resources = Application.Current.Resources;
		uint? panelStroke = updatePanel
			? ThemePresets.PanelStroke( ThemePresets.Palette( Palette ), ThemePresets.Form( Form ) )
			: null;
		if( panelStroke is uint activeStroke )
			RecolorIn( resources, PanelStrokeKey, activeStroke );

		uint alternate = ThemePresets.AlternateRowTint( _applied, IsDarkActive );
		uint selected = _applied[ MaterialRoles.SecondaryContainer ];
		uint layer = _applied[ MaterialRoles.OnSecondaryContainer ] & 0x00FFFFFF;
		uint selectedHover = ThemePresets.Blend( 0x14000000 | layer, selected );
		uint selectedPressed = ThemePresets.Blend( 0x1F000000 | layer, selected );
		uint onSurfaceRgb = _applied[ MaterialRoles.OnSurface ] & 0x00FFFFFF;
		uint rowHover = ( ( IsDarkActive ? 0x24u : 0x16u ) << 24 ) | onSurfaceRgb;
		uint rowPressed = ( ( IsDarkActive ? 0x30u : 0x22u ) << 24 ) | onSurfaceRgb;
		uint dropZone = ( ( IsDarkActive ? 0x33u : 0x28u ) << 24 ) | ( _applied[ MaterialRoles.Primary ] & 0x00FFFFFF );
		string targetDictKey = IsDarkActive ? "Dark" : "Light";
		foreach( string dictKey in PresetApplies ? [ targetDictKey, "Default" ] : ( string[] )[ targetDictKey ] ) {
			if( TryGetThemeDict( resources, dictKey ) is not { } td )
				continue;
			if( panelStroke is uint stroke )
				RecolorIn( td, PanelStrokeKey, stroke );
			RecolorIn( td, TableViewRowAlternateKey, alternate );
			RecolorIn( td, "TableViewRowBackgroundPointerOver", rowHover );
			RecolorIn( td, "TableViewRowBackgroundPressed", rowPressed );
			RecolorIn( td, "TableViewRowBackgroundSelected", selected );
			RecolorIn( td, "TableViewRowBackgroundSelectedPointerOver", selectedHover );
			RecolorIn( td, "TableViewRowBackgroundSelectedPressed", selectedPressed );
			RecolorIn( td, "HackDropZoneBackgroundBrush", dropZone );
		}
	}

	private void ApplyToRoots( bool applyMode )
	{
		ElementTheme targetMode = IsDarkActive ? ElementTheme.Dark : ElementTheme.Light;
		foreach( FrameworkElement root in LiveRoots() ) {
			if( applyMode && root.RequestedTheme != targetMode )
				root.RequestedTheme = targetMode;
			UpdateOwnedBackground( root, targetMode );
		}
	}

	private void ApplyMode( FrameworkElement root )
	{
		ElementTheme targetMode = IsDarkActive ? ElementTheme.Dark : ElementTheme.Light;
		if( root.RequestedTheme != targetMode )
			root.RequestedTheme = targetMode;
		UpdateOwnedBackground( root, targetMode );
	}

	private void UpdateOwnedBackground( FrameworkElement root, ElementTheme targetMode )
	{
		if( !_ownedBackgrounds.TryGetValue( root, out SolidColorBrush? owned ) )
			return;
		bool themeIsDark = targetMode == ElementTheme.Dark;
		owned.Color = themeIsDark == IsDarkActive && _applied.TryGetValue( MaterialRoles.Background, out uint bg )
			? UiColors.ToUiColor( bg )
			: themeIsDark == _startupDark && ThemeResources.TryGetBrush<SolidColorBrush>( PageBackgroundKey ) is { } brush
				? brush.Color
				: themeIsDark ? Color.FromArgb( 0xFF, 0x20, 0x20, 0x20 ) : Color.FromArgb( 0xFF, 0xF3, 0xF3, 0xF3 );
	}

	private ThemeSettings PrepareSaveSnapshot()
	{
		FlushDeferredThemeChanged();
		ThemeSettings snapshot = ThemeRules.CloneSettings( _settings );
		_configStore.GlobalData.SetTheme( ThemeRules.CloneSettings( snapshot ) );
		return snapshot;
	}

	private void ScheduleCoalescedThemeChanged()
	{
		_themeChangePending = true;
		if( _coalesceTimer is null ) {
			if( DispatcherQueue.GetForCurrentThread() is not { } queue ) {
				FlushDeferredThemeChanged();
				return;
			}
			_coalesceTimer = queue.CreateTimer();
			_coalesceTimer.Interval = TimeSpan.FromMilliseconds( ColorDragCoalesceMs );
			_coalesceTimer.IsRepeating = false;
			_coalesceTimer.Tick += ( _, _ ) => FlushDeferredThemeChanged();
		}
		if( !_coalesceTimer.IsRunning )
			_coalesceTimer.Start();
	}

	private void CancelDeferredThemeChanged()
	{
		_coalesceTimer?.Stop();
		_themeChangePending = false;
	}

	private void FlushDeferredThemeChanged()
	{
		_coalesceTimer?.Stop();
		if( !_themeChangePending )
			return;
		_themeChangePending = false;
		ApplyScheme();
		UpdateDerivedBrushes( updatePanel: false );
		ApplyToRoots( applyMode: false );
		ThemeChanged?.Invoke();
	}

	private bool MatchesStartupApplied( PaletteName palette )
	{
		if( this._startupApplied is not (PaletteName appliedPalette, bool appliedHc, IReadOnlyDictionary<string, uint> appliedScheme )
			|| appliedPalette != palette
			|| appliedHc != this.HighContrastText ) {
			return false;
		}
		AppPalette target = ThemePresets.Palette( palette );
		IReadOnlyDictionary<string, uint> scheme = ThemeRules.DisplayScheme(
			target, _settings.OverridesFor( target.IsDark ), HighContrastText );
		return scheme.Count == appliedScheme.Count && scheme.All( kv => appliedScheme.TryGetValue( kv.Key, out uint av ) && av == kv.Value );
	}

	private void DropUnknownOverrides( ThemeSettings storedTheme )
	{
		int dropped = ThemeRules.DropUnknownOverrides( _settings );
		_ = ThemeRules.DropUnknownOverrides( _savedSettings );
		if( ThemeRules.DropUnknownOverrides( storedTheme ) > 0 )
			_configStore.GlobalData.SetTheme( storedTheme );
		if( dropped > 0 ) {
			HackLogger.Info(
				nameof( FullThemeService ),
				$"Reset {dropped} saved theme color(s) from the old Windows-style color list; the Theme Editor now edits Material colors." );
		}
	}

	private void EnsureOwnedBackground( FrameworkElement root )
	{
		switch( root ) {
			case Panel { Background: null } p:
			p.Background = CreateOwnedBackground( root );
			break;
			case Control { Background: null } c:
			c.Background = CreateOwnedBackground( root );
			break;
			case Border { Background: null } b:
			b.Background = CreateOwnedBackground( root );
			break;
		}
	}

	private SolidColorBrush CreateOwnedBackground( FrameworkElement root )
	{
		SolidColorBrush owned = new();
		_ownedBackgrounds.AddOrUpdate( root, owned );
		return owned;
	}

	private IEnumerable<FrameworkElement> LiveRoots()
	{
		_roots.RemoveAll( static r => !r.TryGetTarget( out _ ) );
		for( int i = 0; i < _roots.Count; i++ ) {
			if( _roots[ i ].TryGetTarget( out FrameworkElement? root ) )
				yield return root;
		}
	}

	private static IEnumerable<ResourceDictionary> EnumerateDictionaries( ResourceDictionary root )
	{
		yield return root;
		foreach( ResourceDictionary merged in root.MergedDictionaries ) {
			foreach( ResourceDictionary nested in EnumerateDictionaries( merged ) )
				yield return nested;
		}
	}

	private static ResourceDictionary? FindCompactDictionary( ResourceDictionary resources )
		=> resources.MergedDictionaries.FirstOrDefault(
			static d => d.Source?.OriginalString.EndsWith( "Compact.xaml", StringComparison.OrdinalIgnoreCase ) == true );

	private static ResourceDictionary? TryGetThemeDict( ResourceDictionary dict, string themeKey )
		=> dict.ThemeDictionaries.TryGetValue( themeKey, out object? obj ) ? obj as ResourceDictionary : null;

	private static void RecolorIn( ResourceDictionary dict, string key, uint argb )
	{
		if( dict.TryGetValue( key, out object? val ) && val is SolidColorBrush brush )
			SetBrushColor( brush, argb );
	}

	private static void SetBrushColor( SolidColorBrush brush, uint argb )
	{
		Color next = UiColors.ToUiColor( argb );
		if( brush.Color != next )
			brush.Color = next;
	}

	private static void SetColorIfChanged( ResourceDictionary dict, string key, uint argb )
	{
		Color next = UiColors.ToUiColor( argb );
		if( !dict.TryGetValue( key, out object? cur ) || cur is not Color c || c != next )
			dict[ key ] = next;
	}
}