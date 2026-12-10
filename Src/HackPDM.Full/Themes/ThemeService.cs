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
using HackPDM.UI.Contracts;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

using Uno.Themes;

using Color = Windows.UI.Color;

namespace HackPDM.Themes;

/// <summary>Full edition theme controller: applies, edits, and saves Material presets, forms, and per-color overrides.</summary>
public sealed class FullThemeService : IThemeController, IDisposable
{
	private const string PageBackgroundKey = "ApplicationPageBackgroundThemeBrush";
	private const string DensityOverlayDictionaryId = "full.theme.density";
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

	private static readonly (string Role, string ColorKey)[] s_nonAppMaterialColorKeys = MaterialRoles.Names
		.Where( static r => !MaterialRoles.IsAppRole( r ) )
		.Select( static r => (r, MaterialRoles.ColorKey( r )) )
		.ToArray();

	private readonly IUiConfigStore _configStore;
	private readonly ISmokeTestBootstrap? _smoke;
	private readonly List<WeakReference<FrameworkElement>> _roots = [];
	private readonly ConditionalWeakTable<Window, FrameworkElement> _attachedWindows = new();
	private readonly ConditionalWeakTable<FrameworkElement, SolidColorBrush> _ownedBackgrounds = new();
	private readonly Dictionary<string, ThemeDictionaryBinding[]> _themeBindingsByKey = new( StringComparer.Ordinal );

	private IResourceRegistry? _resourceRegistry;
	private IDisposable? _densityOverlayHandle;
	private (PaletteName Palette, bool HighContrast, IReadOnlyDictionary<string, uint> Scheme)? _startupApplied;
	private bool _startupDark;
	private FormName _startupForm;
	private IReadOnlyDictionary<string, uint> _applied;
	private ThemeSettings _savedSettings;
	private ThemeSettings _settings;
	private DispatcherQueueTimer? _coalesceTimer;
	private bool _themeChangePending;
	private int _themeUpdateVersion;
	private bool _pendingApplyMode;
	private bool _bindingsPrewarmed;
	private bool _disposed;
	private ResourceDictionary? _cachedResourcesRoot;
	private (ResourceDictionary Dict, BaseTheme? Base)[]? _themeableDictionaries;

	public FullThemeService(
		IUiConfigStore configStore,
		ISmokeTestBootstrap? smoke = null,
		IResourceRegistry? resourceRegistry = null )
	{
		ArgumentNullException.ThrowIfNull( configStore );
		this._configStore = configStore;
		this._smoke = smoke;
		this._resourceRegistry = resourceRegistry;
		this._startupDark = Application.Current?.RequestedTheme == ApplicationTheme.Dark;
		this.SystemIsDark = this._startupDark;
		this._settings = ThemeRules.CloneSettings( configStore.GlobalData.GetTheme() );
		this._savedSettings = ThemeRules.CloneSettings( this._settings );
		this._startupForm = this._settings.Form;
		this._applied = ThemePresets.Palette( this.Palette ).Scheme;
	}

	public bool SystemIsDark { get; private set; }
	public PaletteName Palette => this._settings.ResolvePalette( this.SystemIsDark );
	public bool FollowsSystem => this._settings.FollowsSystem;
	public FormName Form => this._settings.Form;
	public bool StyleNeedsRestart => ThemeRules.StyleNeedsRestart( this._settings.Form, this._startupForm );
	public GraphTheme GraphTheme => GraphThemes.From( this.Palette, this.Form, this._applied );
	public bool ShowTreeBranchLines => this._settings.ShowTreeBranchLines;
	public bool HighContrastText => this._configStore.GlobalData.GetAccessibility().HighContrastText;
	public bool IsDarkActive => ThemePresets.Palette( this.Palette ).IsDark;
	public ArgbColor AlternateRowColor => ArgbColor.FromPacked( ThemePresets.AlternateRowTint( this._applied, this.IsDarkActive ) );
	public bool NeedsRestart => ThemeRules.NeedsRestart( this.Palette, this._startupDark );
	public bool HasUnsavedChanges => !ThemeRules.SettingsEqual( this._settings, this._savedSettings );
	public string SavePath => AppSettingsStore.FilePath;
	private bool PresetApplies => ThemeRules.PresetApplies( this.Palette, this._startupDark );

	public event Action? ThemeChanged;
	public event Action? BranchLinesChanged;

	/// <summary>Binds a module-scoped <see cref="IResourceRegistry"/> during Phase 2 startup and syncs the density overlay.</summary>
	public void AttachResourceRegistry( IResourceRegistry resourceRegistry )
	{
		ArgumentNullException.ThrowIfNull( resourceRegistry );
		this._densityOverlayHandle?.Dispose();
		this._densityOverlayHandle = null;
		this._resourceRegistry = resourceRegistry;
		this.SyncDensityOverlay( ThemePresets.Form( this._settings.Form ) );
	}

	public (PaletteName Palette, FormName Form) ResolveStartupTheme( ThemeSettings saved )
	{
		ArgumentNullException.ThrowIfNull( saved );
#if SMOKE_TESTS
		if( this._smoke?.IsEnabled == true
			&& Environment.GetEnvironmentVariable( SmokeThemeVariable )?.Split( ':' ) is [ string palette, string form ] ) {
			return (ThemePresets.ParsePalette( palette ), ThemePresets.ParseForm( form ));
		}
#endif
		return (saved.ResolvePalette( this.SystemIsDark ), saved.Form);
	}

	public void ApplyStartupResources( ResourceDictionary resources, ApplicationTheme requestedTheme, AppUiConfig savedConfig )
	{
		ArgumentNullException.ThrowIfNull( resources );
		ArgumentNullException.ThrowIfNull( savedConfig );

		this.SystemIsDark = requestedTheme == ApplicationTheme.Dark;
		ThemeSettings savedTheme = savedConfig.GetTheme();
		AccessibilitySettings accessibility = savedConfig.GetAccessibility();
		(PaletteName palette, FormName form) = this.ResolveStartupTheme( savedTheme );

		this._settings = ThemeRules.CloneSettings( savedTheme );
		if( !this._settings.FollowsSystem ) {
			this._settings.Palette = palette;
			this._settings.Mode = ThemePresets.Palette( palette ).IsDark ? AppThemeMode.Dark : AppThemeMode.Light;
		}
		this._settings.Form = form;
		this._savedSettings = ThemeRules.CloneSettings( this._settings );
		this._startupForm = form;

		AppPalette resolved = ThemePresets.Palette( palette );
		this._startupDark = resolved.IsDark;

		this.ApplyStartupResourcesCore(
			resources,
			palette,
			form,
			savedTheme.OverridesFor( resolved.IsDark ),
			savedTheme.Light,
			savedTheme.Dark,
			accessibility.HighContrastText );

		this.DropUnknownOverrides( savedTheme );
		this.ApplyScheme( skipThemeDictionaryWalk: this.MatchesStartupApplied( palette ) );
		this.UpdateDerivedBrushes( updatePanel: true );
	}

	public void Attach( Window window )
	{
		ArgumentNullException.ThrowIfNull( window );
		if( window.Content is not FrameworkElement root ) {
			return;
		}

		this.Detach( window );
		this._attachedWindows.AddOrUpdate( window, root );
		this._roots.RemoveAll( r => !r.TryGetTarget( out FrameworkElement? existing ) || ReferenceEquals( existing, root ) );
		this._roots.Add( new WeakReference<FrameworkElement>( root ) );
		this.EnsureOwnedBackground( root );
		this.ApplyMode( root );
		if( !this._bindingsPrewarmed && window.DispatcherQueue is { } dq ) {
			this._bindingsPrewarmed = true;
			dq.TryEnqueue( DispatcherQueuePriority.Low, this.PrewarmThemeBindings );
		}
	}

	public void Detach( Window window )
	{
		ArgumentNullException.ThrowIfNull( window );
		if( !this._attachedWindows.TryGetValue( window, out FrameworkElement? root ) ) {
			return;
		}
		this._attachedWindows.Remove( window );
		this._roots.RemoveAll( r => !r.TryGetTarget( out FrameworkElement? existing ) || ReferenceEquals( existing, root ) );
	}

	public void NotifyResourcesChanged()
	{
		if( this._disposed ) {
			return;
		}
		this._themeBindingsByKey.Clear();
		this._themeableDictionaries = null;
		this._cachedResourcesRoot = null;
		this.ApplyToRoots( applyMode: false );
		this.ThemeChanged?.Invoke();
	}

	public void SetPalette( PaletteName? palette )
	{
		if( palette is null ? this._settings.FollowsSystem : this._settings.Palette == palette ) {
			return;
		}
		this._settings.Palette = palette;
		this._settings.Mode = palette is { } p
			? ( ThemePresets.Palette( p ).IsDark ? AppThemeMode.Dark : AppThemeMode.Light )
			: AppThemeMode.System;
		this.PersistPresetChoice();
		this.ApplyUpdate( recolorScheme: true, updatePanel: true, applyMode: true, deferNotify: true );
	}

	public void SetForm( FormName form )
	{
		if( this._settings.Form == form ) {
			return;
		}
		this._settings.Form = form;
		this.PersistPresetChoice();
		this.SyncDensityOverlay( ThemePresets.Form( form ) );
		this.ApplyUpdate( recolorScheme: false, updatePanel: true, applyMode: false, deferNotify: true );
	}

	public void SetHighContrastText( bool on )
	{
		AccessibilitySettings accessibility = this._configStore.GlobalData.GetAccessibility();
		if( accessibility.HighContrastText == on ) {
			return;
		}
		accessibility.HighContrastText = on;
		this._configStore.GlobalData.SetAccessibility( accessibility );
		this._configStore.SaveSafe();
		this.ApplyUpdate( recolorScheme: true, updatePanel: false, applyMode: false, deferNotify: false );
	}

	public void SetShowTreeBranchLines( bool show, bool persistImmediately = true )
	{
		bool changed = this._settings.ShowTreeBranchLines != show;
		if( changed ) {
			this._settings.ShowTreeBranchLines = show;
		}
		if( persistImmediately ) {
			this._savedSettings.ShowTreeBranchLines = show;
			ThemeSettings current = this._configStore.GlobalData.GetTheme();
			current.ShowTreeBranchLines = show;
			this._configStore.GlobalData.SetTheme( current );
		}
		if( changed ) {
			this.BranchLinesChanged?.Invoke();
		}
	}

	public IReadOnlyDictionary<string, uint> GetEffectiveScheme()
	{
		return ThemeRules.EffectiveScheme( ThemePresets.Palette( this.Palette ), this._settings.OverridesFor( this.IsDarkActive ) );
	}

	public ArgbColor? GetColor( string key )
	{
		return MaterialRoles.IsRole( key ) ? ArgbColor.FromPacked( this.GetEffectiveScheme()[ key ] ) : null;
	}

	public bool IsOverridden( string key )
	{
		return this._settings.OverridesFor( this.IsDarkActive ).ContainsKey( key );
	}

	public void SetColor( string key, ArgbColor color )
	{
		if( this.NeedsRestart || !MaterialRoles.IsRole( key ) ) {
			return;
		}
		this._settings.OverridesFor( this._startupDark )[ key ] = color.ToString();
		this.ScheduleCoalescedThemeChanged();
	}

	public void ResetColor( string key )
	{
		if( !this.NeedsRestart && this._settings.OverridesFor( this._startupDark ).Remove( key ) ) {
			this.ApplyUpdate( recolorScheme: true, updatePanel: false, applyMode: false, deferNotify: false );
		}
	}

	public void ResetAll()
	{
		if( this.NeedsRestart ) {
			return;
		}
		this._settings.OverridesFor( this._startupDark ).Clear();
		this.ApplyUpdate( recolorScheme: true, updatePanel: false, applyMode: false, deferNotify: false );
	}

	public void Revert()
	{
		this._settings = ThemeRules.CloneSettings( this._savedSettings );
		this.SyncDensityOverlay( ThemePresets.Form( this._settings.Form ) );
		this.ApplyUpdate( recolorScheme: true, updatePanel: true, applyMode: true, deferNotify: false );
	}

	public void Save()
	{
		this._savedSettings = this.PrepareSaveSnapshot();
		this._configStore.Save();
	}

	public async Task SaveAsync()
	{
		ThemeSettings previousGlobal = this._configStore.GlobalData.GetTheme();
		ThemeSettings snapshot = this.PrepareSaveSnapshot();
		try {
			await this._configStore.SaveAsync();
			this._savedSettings = snapshot;
		} catch {
			this._configStore.GlobalData.SetTheme( previousGlobal );
			throw;
		}
	}

	public void Dispose()
	{
		if( this._disposed ) {
			return;
		}
		this._disposed = true;
		this.CancelDeferredThemeChanged();
		if( this._coalesceTimer is { } timer ) {
			timer.Tick -= this.OnCoalesceTimerTick;
			this._coalesceTimer = null;
		}
		this._densityOverlayHandle?.Dispose();
		this._densityOverlayHandle = null;
		this._roots.Clear();
		this._themeBindingsByKey.Clear();
		this._themeableDictionaries = null;
		this._cachedResourcesRoot = null;
	}

	// ------------------------------------------------------------------ startup & scheme application

	private void ApplyStartupResourcesCore(
		ResourceDictionary resources,
		PaletteName palette,
		FormName form,
		IReadOnlyDictionary<string, string>? activeOverrides,
		IReadOnlyDictionary<string, string>? lightOverrides,
		IReadOnlyDictionary<string, string>? darkOverrides,
		bool highContrastText )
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
			if( TryGetThemeDict( resources, key ) is not { } td ) {
				continue;
			}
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

		this._startupApplied = (palette, highContrastText, active);
	}

	private void SyncDensityOverlay( AppForm form )
	{
		if( this._disposed || this._resourceRegistry is null ) {
			return;
		}

		if( form.CompactDensity ) {
			this._densityOverlayHandle?.Dispose();
			this._densityOverlayHandle = null;
			_ = this._resourceRegistry.RemoveDictionary( DensityOverlayDictionaryId );
			return;
		}

		ResourceDictionary densityOverlay = new()
		{
			[ "ControlCornerRadius" ] = new CornerRadius( form.ControlCornerRadius ),
			[ "OverlayCornerRadius" ] = new CornerRadius( form.OverlayCornerRadius ),
			[ "TextControlThemeMinHeight" ] = 32.0,
			[ "ComboBoxMinHeight" ] = 32.0,
			[ "ListViewItemMinHeight" ] = 36.0,
			[ "CheckBoxMinHeight" ] = 32.0,
		};
		this._densityOverlayHandle = this._resourceRegistry.RegisterDictionary(
			DensityOverlayDictionaryId,
			densityOverlay,
			priority: -100 );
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
		if( themes == 0 ) {
			HackLogger.Warn( nameof( FullThemeService ), "No Material theme found in the app resources; the color preset only recolors brushes." );
		}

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
			foreach( (string role, string colorKey) in s_nonAppMaterialColorKeys ) {
				colors[ colorKey ] = UiColors.ToUiColor( scheme[ role ] );
			}
			return colors;
		}
	}

	private void ApplyScheme( bool skipThemeDictionaryWalk = false )
	{
		AppPalette targetPalette = ThemePresets.Palette( this.Palette );
		IReadOnlyDictionary<string, uint> scheme = ThemeRules.DisplayScheme(
			targetPalette, this._settings.OverridesFor( targetPalette.IsDark ), this.HighContrastText );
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
			foreach( string dictKey in this.PresetApplies ? [ targetDictKey, "Default" ] : ( string[] )[ targetDictKey ] ) {
				this.RecolorThemeDictionaries( resources, dictKey, scheme, fluentBrushes );
			}
		}
		this._applied = scheme;
	}

	private void RecolorThemeDictionaries(
		ResourceDictionary resources,
		string themeKey,
		IReadOnlyDictionary<string, uint> scheme,
		IReadOnlyDictionary<string, uint> fluentBrushes )
	{
		foreach( ThemeDictionaryBinding binding in this.GetThemeBindings( resources, themeKey, fluentBrushes ) ) {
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
				foreach( (string role, string colorKey) in s_nonAppMaterialColorKeys ) {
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
		(ResourceDictionary Dict, BaseTheme? Base)[] dictionaries = this.GetThemeableDictionaries( root );
		if( this._themeBindingsByKey.TryGetValue( themeKey, out ThemeDictionaryBinding[]? cached ) ) {
			return cached;
		}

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
					if( td.ContainsKey( colorKey ) ) {
						colorEntries.Add( (role, colorKey) );
					}
					if( td.TryGetValue( MaterialRoles.BrushKey( role ), out object? b ) && b is SolidColorBrush sb ) {
						roleBrushes.Add( (role, sb) );
					}
				}
				foreach( string key in fluentBrushes.Keys ) {
					if( td.TryGetValue( key, out object? fb ) && fb is SolidColorBrush fsb ) {
						fluentTargets.Add( (key, fsb) );
					}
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
		return this._themeBindingsByKey[ themeKey ] = [ .. bindings ];
	}

	private (ResourceDictionary Dict, BaseTheme? Base)[] GetThemeableDictionaries( ResourceDictionary root )
	{
		if( ReferenceEquals( this._cachedResourcesRoot, root ) && this._themeableDictionaries is { } cached ) {
			return cached;
		}
		this._themeBindingsByKey.Clear();
		this._cachedResourcesRoot = root;
#pragma warning disable CS0618
		return this._themeableDictionaries =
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
		this.CancelDeferredThemeChanged();
		if( recolorScheme ) {
			this.ApplyScheme();
		}
		this.UpdateDerivedBrushes( updatePanel );
		if( deferNotify ) {
			if( !applyMode ) {
				this.ApplyToRoots( applyMode: false );
			}
			this.ScheduleModeAndThemeChanged( applyMode );
			return;
		}
		this.ApplyToRoots( applyMode );
		this.ThemeChanged?.Invoke();
	}

	private void ScheduleModeAndThemeChanged( bool applyMode )
	{
		this._pendingApplyMode |= applyMode;
		int version = ++this._themeUpdateVersion;
		if( DispatcherQueue.GetForCurrentThread() is not { } dq ) {
			this.FlushPendingMode();
			this.ThemeChanged?.Invoke();
			return;
		}
		dq.TryEnqueue( DispatcherQueuePriority.Low, () => {
			if( this._disposed || version != this._themeUpdateVersion ) {
				return;
			}
			this.FlushPendingMode();
			dq.TryEnqueue( DispatcherQueuePriority.Low, () => {
				if( !this._disposed && version == this._themeUpdateVersion ) {
					this.ThemeChanged?.Invoke();
				}
			} );
		} );
	}

	private void FlushPendingMode()
	{
		if( !this._pendingApplyMode ) {
			return;
		}
		this._pendingApplyMode = false;
		this.ApplyToRoots( applyMode: true );
	}

	private void PrewarmThemeBindings()
	{
		if( this._disposed || Application.Current?.Resources is not { } resources ) {
			return;
		}
		IReadOnlyDictionary<string, uint> fluentBrushes = MaterialRoles.FluentBrushes( this._applied );
		foreach( string key in ( string[] )[ "Light", "Dark", "Default" ] ) {
			_ = this.GetThemeBindings( resources, key, fluentBrushes );
		}
	}

	private void PersistPresetChoice()
	{
		ThemeSettings stored = this._configStore.GlobalData.GetTheme();
		foreach( ThemeSettings target in new[] { this._savedSettings, stored } ) {
			target.Palette = this._settings.Palette;
			target.Mode = this._settings.Mode;
			target.Form = this._settings.Form;
		}
		this._configStore.GlobalData.SetTheme( stored );
		this._configStore.SaveSafe();
	}

	private void UpdateDerivedBrushes( bool updatePanel )
	{
		ResourceDictionary resources = Application.Current.Resources;
		uint? panelStroke = updatePanel
			? ThemePresets.PanelStroke( ThemePresets.Palette( this.Palette ), ThemePresets.Form( this.Form ) )
			: null;
		if( panelStroke is uint activeStroke ) {
			RecolorIn( resources, PanelStrokeKey, activeStroke );
		}

		uint alternate = ThemePresets.AlternateRowTint( this._applied, this.IsDarkActive );
		uint selected = this._applied[ MaterialRoles.SecondaryContainer ];
		uint layer = this._applied[ MaterialRoles.OnSecondaryContainer ] & 0x00FFFFFF;
		uint selectedHover = ThemePresets.Blend( 0x14000000 | layer, selected );
		uint selectedPressed = ThemePresets.Blend( 0x1F000000 | layer, selected );
		uint onSurfaceRgb = this._applied[ MaterialRoles.OnSurface ] & 0x00FFFFFF;
		uint rowHover = ( ( this.IsDarkActive ? 0x24u : 0x16u ) << 24 ) | onSurfaceRgb;
		uint rowPressed = ( ( this.IsDarkActive ? 0x30u : 0x22u ) << 24 ) | onSurfaceRgb;
		uint dropZone = ( ( this.IsDarkActive ? 0x33u : 0x28u ) << 24 ) | ( this._applied[ MaterialRoles.Primary ] & 0x00FFFFFF );
		string targetDictKey = this.IsDarkActive ? "Dark" : "Light";
		foreach( string dictKey in this.PresetApplies ? [ targetDictKey, "Default" ] : ( string[] )[ targetDictKey ] ) {
			if( TryGetThemeDict( resources, dictKey ) is not { } td ) {
				continue;
			}
			if( panelStroke is uint stroke ) {
				RecolorIn( td, PanelStrokeKey, stroke );
			}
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
		ElementTheme targetMode = this.IsDarkActive ? ElementTheme.Dark : ElementTheme.Light;
		foreach( FrameworkElement root in this.LiveRoots() ) {
			if( applyMode && root.RequestedTheme != targetMode ) {
				root.RequestedTheme = targetMode;
			}
			this.UpdateOwnedBackground( root, targetMode );
		}
	}

	private void ApplyMode( FrameworkElement root )
	{
		ElementTheme targetMode = this.IsDarkActive ? ElementTheme.Dark : ElementTheme.Light;
		if( root.RequestedTheme != targetMode ) {
			root.RequestedTheme = targetMode;
		}
		this.UpdateOwnedBackground( root, targetMode );
	}

	private void UpdateOwnedBackground( FrameworkElement root, ElementTheme targetMode )
	{
		if( !this._ownedBackgrounds.TryGetValue( root, out SolidColorBrush? owned ) ) {
			return;
		}
		bool themeIsDark = targetMode == ElementTheme.Dark;
		owned.Color = themeIsDark == this.IsDarkActive && this._applied.TryGetValue( MaterialRoles.Background, out uint bg )
			? UiColors.ToUiColor( bg )
			: themeIsDark == this._startupDark && ThemeResources.TryGetBrush<SolidColorBrush>( PageBackgroundKey ) is { } brush
				? brush.Color
				: themeIsDark ? Color.FromArgb( 0xFF, 0x20, 0x20, 0x20 ) : Color.FromArgb( 0xFF, 0xF3, 0xF3, 0xF3 );
	}

	private ThemeSettings PrepareSaveSnapshot()
	{
		this.FlushDeferredThemeChanged();
		ThemeSettings snapshot = ThemeRules.CloneSettings( this._settings );
		this._configStore.GlobalData.SetTheme( ThemeRules.CloneSettings( snapshot ) );
		return snapshot;
	}

	private void ScheduleCoalescedThemeChanged()
	{
		this._themeChangePending = true;
		if( this._coalesceTimer is null ) {
			if( DispatcherQueue.GetForCurrentThread() is not { } queue ) {
				this.FlushDeferredThemeChanged();
				return;
			}
			this._coalesceTimer = queue.CreateTimer();
			this._coalesceTimer.Interval = TimeSpan.FromMilliseconds( ColorDragCoalesceMs );
			this._coalesceTimer.IsRepeating = false;
			this._coalesceTimer.Tick += this.OnCoalesceTimerTick;
		}
		if( !this._coalesceTimer.IsRunning ) {
			this._coalesceTimer.Start();
		}
	}

	private void OnCoalesceTimerTick( DispatcherQueueTimer sender, object args )
	{
		this.FlushDeferredThemeChanged();
	}

	private void CancelDeferredThemeChanged()
	{
		this._coalesceTimer?.Stop();
		this._themeChangePending = false;
	}

	private void FlushDeferredThemeChanged()
	{
		this._coalesceTimer?.Stop();
		if( this._disposed || !this._themeChangePending ) {
			return;
		}
		this._themeChangePending = false;
		this.ApplyScheme();
		this.UpdateDerivedBrushes( updatePanel: false );
		this.ApplyToRoots( applyMode: false );
		this.ThemeChanged?.Invoke();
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
			target, this._settings.OverridesFor( target.IsDark ), this.HighContrastText );
		return scheme.Count == appliedScheme.Count && scheme.All( kv => appliedScheme.TryGetValue( kv.Key, out uint av ) && av == kv.Value );
	}

	private void DropUnknownOverrides( ThemeSettings storedTheme )
	{
		int dropped = ThemeRules.DropUnknownOverrides( this._settings );
		_ = ThemeRules.DropUnknownOverrides( this._savedSettings );
		if( ThemeRules.DropUnknownOverrides( storedTheme ) > 0 ) {
			this._configStore.GlobalData.SetTheme( storedTheme );
		}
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
			p.Background = this.CreateOwnedBackground( root );
			break;
			case Control { Background: null } c:
			c.Background = this.CreateOwnedBackground( root );
			break;
			case Border { Background: null } b:
			b.Background = this.CreateOwnedBackground( root );
			break;
		}
	}

	private SolidColorBrush CreateOwnedBackground( FrameworkElement root )
	{
		SolidColorBrush owned = new();
		this._ownedBackgrounds.AddOrUpdate( root, owned );
		return owned;
	}

	private IEnumerable<FrameworkElement> LiveRoots()
	{
		this._roots.RemoveAll( static r => !r.TryGetTarget( out _ ) );
		for( int i = 0; i < this._roots.Count; i++ ) {
			if( this._roots[ i ].TryGetTarget( out FrameworkElement? root ) ) {
				yield return root;
			}
		}
	}

	private static IEnumerable<ResourceDictionary> EnumerateDictionaries( ResourceDictionary root )
	{
		yield return root;
		foreach( ResourceDictionary merged in root.MergedDictionaries ) {
			foreach( ResourceDictionary nested in EnumerateDictionaries( merged ) ) {
				yield return nested;
			}
		}
	}

	private static ResourceDictionary? TryGetThemeDict( ResourceDictionary dict, string themeKey )
	{
		return dict.ThemeDictionaries.TryGetValue( themeKey, out object? obj ) ? obj as ResourceDictionary : null;
	}

	private static void RecolorIn( ResourceDictionary dict, string key, uint argb )
	{
		if( dict.TryGetValue( key, out object? val ) && val is SolidColorBrush brush ) {
			SetBrushColor( brush, argb );
		}
	}

	private static void SetBrushColor( SolidColorBrush brush, uint argb )
	{
		Color next = UiColors.ToUiColor( argb );
		if( brush.Color != next ) {
			brush.Color = next;
		}
	}

	private static void SetColorIfChanged( ResourceDictionary dict, string key, uint argb )
	{
		Color next = UiColors.ToUiColor( argb );
		if( !dict.TryGetValue( key, out object? cur ) || cur is not Color c || c != next ) {
			dict[ key ] = next;
		}
	}
}