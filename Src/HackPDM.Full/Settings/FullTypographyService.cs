using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

using HackPDM.Controls;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Infrastructure;
using HackPDM.Presentation.Configuration;
using HackPDM.Presentation.Contracts;
using HackPDM.UI.Contracts;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

using WinUI.TableView;

namespace HackPDM.Settings;

/// <summary>
/// Full edition typography controller: registers bundled fonts into <see cref="IFontRegistry"/>,
/// publishes managed typography overlays via <see cref="IResourceRegistry"/>, and manages presets, sliders, and row density.
/// </summary>
public sealed class FullTypographyService : ITypographyController, IDisposable
{
	private const int SaveDebounceMs = 250;
	private const string TypographyOverlayDictionaryId = "full.typography.overrides";

	private static readonly string[] s_fontFamilyKeys =
	[
		"ContentControlThemeFontFamily",
		"DisplayLargeFontFamily", "DisplayMediumFontFamily", "DisplaySmallFontFamily",
		"HeadlineLargeFontFamily", "HeadlineMediumFontFamily", "HeadlineSmallFontFamily",
		"TitleLargeFontFamily", "TitleMediumFontFamily", "TitleSmallFontFamily",
		"BodyLargeFontFamily", "BodyMediumFontFamily", "BodySmallFontFamily",
		"LabelLargeFontFamily", "LabelMediumFontFamily", "LabelSmallFontFamily", "LabelExtraSmallFontFamily",
		"CaptionLargeFontFamily", "CaptionMediumFontFamily", "CaptionSmallFontFamily",
	];

	private static readonly DependencyProperty s_baseChromeFontSizeProperty = DependencyProperty.RegisterAttached(
		"BaseChromeFontSize", typeof( double ), typeof( FullTypographyService ), new PropertyMetadata( double.NaN ) );

	private readonly IUiConfigStore _configStore;
	private readonly IThemeController _theme;
	private readonly List<WeakReference<FrameworkElement>> _roots = [];
	private readonly ConditionalWeakTable<Window, FrameworkElement> _attachedWindows = new();
	private IFontRegistry? _fontRegistry;
	private IResourceRegistry? _resourceRegistry;
	private IDisposable? _resourceOverlayHandle;
	private (UiFontFamily Choice, string Source, FontFamily Value)? _cachedFont;
	private DispatcherQueueTimer? _saveTimer;
	private bool _disposed;

	public FullTypographyService(
		IUiConfigStore configStore,
		IThemeController theme,
		IFontRegistry? fontRegistry = null,
		IResourceRegistry? resourceRegistry = null )
	{
		ArgumentNullException.ThrowIfNull( configStore );
		ArgumentNullException.ThrowIfNull( theme );
		this._configStore = configStore;
		this._theme = theme;
		this._fontRegistry = fontRegistry;
		this._resourceRegistry = resourceRegistry;
	}

	public AccessibilitySettings Settings => this._configStore.GlobalData.GetAccessibility();
	public TextSize TextSize => this.Settings.TextSize;
	public UiFontFamily FontFamily => this.Settings.FontFamily;
	public bool ComfortableRowSpacing => this.Settings.ComfortableRowSpacing;
	public bool HighContrastText => this.Settings.HighContrastText;
	public FontFamily CurrentFontFamily => this.GetFontFamily( this.Settings.FontFamily );
	public double EffectiveListFontSize => this.Settings.EffectiveListFontSize;
	public double EffectiveChromeFontSize => this.Settings.EffectiveChromeFontSize;
	public double EffectiveCellPadX => this.Settings.EffectiveCellPadX;
	public int CharacterSpacing => this.Settings.CharacterSpacing;
	public double ColumnScale => this.Settings.ColumnScale;
	public double EffectiveTracking => this.Settings.EffectiveTracking;

	public event Action? TypographyChanged;

	public double ComputeRowHeight( double baseHeight )
	{
		return this.Settings.RowHeight( baseHeight );
	}

	public double ComputeTreeRowHeight()
	{
		return this.Settings.EffectiveTreeHeight();
	}

	public static string FontKeyFor( UiFontFamily family )
	{
		return family switch {
			UiFontFamily.Barlow => "full.font.barlow",
			UiFontFamily.OpenSans => "full.font.openSans",
			UiFontFamily.SegoeUi => "full.font.segoeUi",
			UiFontFamily.IbmPlexSans => "full.font.ibmPlexSans",
			_ => "full.font.inter",
		};
	}

	public static string FontUriFor( UiFontFamily family )
	{
#if WINDOWS
		return family switch {
			UiFontFamily.Barlow => "ms-appx:///Assets/Fonts/#Barlow",
			UiFontFamily.OpenSans => "ms-appx:///Assets/Fonts/#Open Sans",
			UiFontFamily.SegoeUi => "Segoe UI",
			UiFontFamily.IbmPlexSans => "ms-appx:///Assets/Fonts/#IBM Plex Sans",
			_ => "ms-appx:///Assets/Fonts/#Inter",
		};
#else
		return family switch
		{
			UiFontFamily.Barlow => "ms-appx:///Assets/Fonts/Barlow.ttf#Barlow",
			UiFontFamily.OpenSans => "ms-appx:///Assets/Fonts/OpenSans.ttf#Open Sans",
			UiFontFamily.SegoeUi => "Segoe UI, ms-appx:///Assets/Fonts/Inter.ttf#Inter",
			UiFontFamily.IbmPlexSans => "ms-appx:///Assets/Fonts/IBMPlexSans.ttf#IBM Plex Sans",
			_ => "ms-appx:///Assets/Fonts/Inter.ttf#Inter",
		};
#endif
	}

	/// <summary>Registers all Full edition typefaces into <paramref name="fontRegistry"/> and binds scoped registries.</summary>
	public void AttachRegistries( IFontRegistry fontRegistry, IResourceRegistry resourceRegistry )
	{
		ArgumentNullException.ThrowIfNull( fontRegistry );
		ArgumentNullException.ThrowIfNull( resourceRegistry );

		this._fontRegistry = fontRegistry;
		this._resourceRegistry = resourceRegistry;

		int priority = 10;
		for( int i = 0; i < AccessibilitySettings.FontChoices.Length; i++ ) {
			(UiFontFamily value, string displayName) = AccessibilitySettings.FontChoices[ i ];
			fontRegistry.RegisterFont(
				new FontFamilyDescriptor(
					FontKeyFor( value ),
					displayName,
					FontUriFor( value ),
					IsMonospace: false,
					Priority: priority ),
				allowReplace: true );
			priority += 10;
		}

		this._cachedFont = null;
		this.SyncResourceOverlay( this.Settings );
	}

	public FontFamily GetFontFamily( UiFontFamily family )
	{
		string source = this.ResolveFontSource( family );
		if( this._cachedFont is { } cached && cached.Choice == family && string.Equals( cached.Source, source, StringComparison.Ordinal ) ) {
			return cached.Value;
		}

		FontFamily created = new( source );
		this._cachedFont = (family, source, created);
		return created;
	}

	public void ApplyStartupResources( ResourceDictionary resources, AppUiConfig savedConfig )
	{
		ArgumentNullException.ThrowIfNull( resources );
		ArgumentNullException.ThrowIfNull( savedConfig );

		AccessibilitySettings saved = savedConfig.GetAccessibility();
		this.ApplyResources( resources, saved );
#if !WINDOWS
		Uno.UI.FeatureConfiguration.Font.DefaultTextFontFamily = this.ResolveFontSource( saved.FontFamily );
		Uno.UI.FeatureConfiguration.Font.TextScaleFactor = null;
#endif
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
		this.ApplyToSubtree( root, this.Settings );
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

	public void ApplyToElement( FrameworkElement? element )
	{
		if( element is null ) {
			return;
		}
		if( element.IsLoaded ) {
			this.ApplyToSubtree( element, this.Settings );
			return;
		}
		RoutedEventHandler? onLoaded = null;
		onLoaded = ( sender, _ ) => {
			FrameworkElement fe = (FrameworkElement)sender;
			fe.Loaded -= onLoaded;
			this.ApplyToSubtree( fe, this.Settings );
		};
		element.Loaded += onLoaded;
	}

	public void SetFontFamily( UiFontFamily family )
	{
		AccessibilitySettings settings = this.Settings;
		if( settings.FontFamily == family ) {
			return;
		}
		settings.FontFamily = family;
		this._configStore.GlobalData.SetAccessibility( settings );
		this._configStore.SaveSafe();
		this.RefreshAll();
	}

	public void SetTextSize( TextSize size )
	{
		AccessibilitySettings settings = this.Settings;
		if( settings.TextSize == size && !settings.HasCustomOverrides ) {
			return;
		}
		settings.ApplyPreset( size );
		this._configStore.GlobalData.SetAccessibility( settings );
		this._configStore.SaveSafe();
		this.RefreshAll();
	}

	public void SetComfortableRowSpacing( bool on )
	{
		AccessibilitySettings settings = this.Settings;
		if( settings.ComfortableRowSpacing == on ) {
			return;
		}
		settings.ComfortableRowSpacing = on;
		this._configStore.GlobalData.SetAccessibility( settings );
		this._configStore.SaveSafe();
		this.RefreshAll();
	}

	public void SetHighContrastText( bool on )
	{
		this._theme.SetHighContrastText( on );
	}

	public void UpdateTuning( Action<AccessibilitySettings> mutate )
	{
		ArgumentNullException.ThrowIfNull( mutate );
		AccessibilitySettings settings = this.Settings;
		mutate( settings );
		this._configStore.GlobalData.SetAccessibility( settings );
		this.RefreshAll();
		if( DispatcherQueue.GetForCurrentThread() is not { } queue ) {
			this._configStore.SaveSafe();
			return;
		}
		if( this._saveTimer is null ) {
			this._saveTimer = queue.CreateTimer();
			this._saveTimer.Interval = TimeSpan.FromMilliseconds( SaveDebounceMs );
			this._saveTimer.IsRepeating = false;
			this._saveTimer.Tick += this.OnSaveTimerTick;
		}
		this._saveTimer.Stop();
		this._saveTimer.Start();
	}

	public void RefreshAll()
	{
		if( this._disposed ) {
			return;
		}
		AccessibilitySettings settings = this.Settings;
		if( Application.Current?.Resources is { } resources ) {
			this.ApplyResources( resources, settings );
		}
		this.SyncResourceOverlay( settings );
#if !WINDOWS
		Uno.UI.FeatureConfiguration.Font.DefaultTextFontFamily = this.ResolveFontSource( settings.FontFamily );
#endif
		this._roots.RemoveAll( static r => !r.TryGetTarget( out _ ) );
		foreach( WeakReference<FrameworkElement> weak in this._roots ) {
			if( weak.TryGetTarget( out FrameworkElement? root ) ) {
				this.ApplyToSubtree( root, settings );
			}
		}
		RowSizing.RefreshAll();
		this.TypographyChanged?.Invoke();
	}

	public void Dispose()
	{
		if( this._disposed ) {
			return;
		}
		this._disposed = true;
		if( this._saveTimer is { } timer ) {
			timer.Stop();
			timer.Tick -= this.OnSaveTimerTick;
			this._saveTimer = null;
		}
		this._resourceOverlayHandle?.Dispose();
		this._resourceOverlayHandle = null;
		this._roots.Clear();
	}

	private void OnSaveTimerTick( DispatcherQueueTimer sender, object args )
	{
		if( !this._disposed ) {
			this._configStore.SaveSafe();
		}
	}

	private string ResolveFontSource( UiFontFamily family )
	{
		if( this._fontRegistry is not null
			&& this._fontRegistry.TryGetFont( FontKeyFor( family ), out FontFamilyDescriptor? descriptor )
			&& descriptor is not null
			&& !string.IsNullOrWhiteSpace( descriptor.FontFamilySource ) ) {
			return descriptor.FontFamilySource;
		}
		return FontUriFor( family );
	}

	private void SyncResourceOverlay( AccessibilitySettings settings )
	{
		if( this._disposed || this._resourceRegistry is null ) {
			return;
		}
		ResourceDictionary overlay = new();
		this.ApplyResources( overlay, settings );
		this._resourceOverlayHandle = this._resourceRegistry.RegisterDictionary(
			TypographyOverlayDictionaryId,
			overlay,
			priority: -50 );
	}

	private void ApplyResources( ResourceDictionary resources, AccessibilitySettings settings )
	{
		FontFamily font = this.GetFontFamily( settings.FontFamily );
		foreach( string key in s_fontFamilyKeys ) {
			resources[ key ] = font;
		}

		double chrome = settings.EffectiveChromeFontSize;
		resources[ "TreeViewItemMinHeight" ] = settings.EffectiveTreeHeight();
		resources[ "TabViewItemHeaderFontSize" ] = chrome;
		resources[ "TabViewItemMinHeight" ] = Math.Clamp( Math.Round( chrome + 22 ), 32, 54 );
	}

	private void ApplyToSubtree( DependencyObject root, AccessibilitySettings settings )
	{
		FontFamily font = this.GetFontFamily( settings.FontFamily );
		int spacing = settings.CharacterSpacing;
		double chromeDelta = settings.EffectiveChromeFontSize - AccessibilitySettings.DefaultChromeFont;
		VisualTreeWalker.Walk( root, node => {
			if( node is FontIcon or SymbolIcon or TableViewRow or TreeViewItem or ListViewItem
				|| ( node is TableView or ListView && !double.IsNaN( RowSizing.GetBaseFontSize( node ) ) ) ) {
				return false;
			}
			if( node is Control ctrl && !VisualTreeWalker.IsIconFont( ctrl.FontFamily ) ) {
				ctrl.FontFamily = font;
#if WINDOWS
				ctrl.CharacterSpacing = spacing;
#endif
				if( node is ButtonBase or TabViewItem or ComboBox or TextBox or BreadcrumbBar or RadioButton ) {
					ApplyChromeSize( ctrl, chromeDelta );
				}
			} else if( node is TextBlock tb && !VisualTreeWalker.IsIconFont( tb.FontFamily ) ) {
				tb.FontFamily = font;
				tb.CharacterSpacing = spacing;
				ApplyChromeSize( tb, chromeDelta );
			}
			return true;
		} );
	}

	private static void ApplyChromeSize( FrameworkElement element, double delta )
	{
		double current = element switch { Control ctrl => ctrl.FontSize, TextBlock tb => tb.FontSize, _ => double.NaN };
		if( double.IsNaN( current ) || current <= 0 ) {
			return;
		}
		double baseSize = (double)element.GetValue( s_baseChromeFontSizeProperty );
		if( double.IsNaN( baseSize ) ) {
			element.SetValue( s_baseChromeFontSizeProperty, baseSize = current );
		}
		double next = Math.Clamp( baseSize + delta, 9, 28 );
		if( Math.Abs( current - next ) < 0.05 ) {
			return;
		}
		if( element is Control targetCtrl ) {
			targetCtrl.FontSize = next;
		} else if( element is TextBlock targetTb ) {
			targetTb.FontSize = next;
		}
	}
}