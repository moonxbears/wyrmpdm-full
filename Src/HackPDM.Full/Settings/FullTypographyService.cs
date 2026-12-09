using System;
using System.Collections.Generic;

using HackPDM.Controls;
using HackPDM.Core.Configuration;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Presentation.Contracts;
using HackPDM.UI.Kernel.Contracts;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

using WinUI.TableView;

namespace HackPDM.Settings;

/// <summary>Full edition typography controller: bundled fonts (Inter/Barlow/Open Sans/IBM Plex Sans), presets, sliders, and row density.</summary>
public sealed class FullTypographyService : ITypographyController
{
	private const int SaveDebounceMs = 250;

	private static readonly string[] FontFamilyKeys =
	[
		"ContentControlThemeFontFamily",
		"DisplayLargeFontFamily", "DisplayMediumFontFamily", "DisplaySmallFontFamily",
		"HeadlineLargeFontFamily", "HeadlineMediumFontFamily", "HeadlineSmallFontFamily",
		"TitleLargeFontFamily", "TitleMediumFontFamily", "TitleSmallFontFamily",
		"BodyLargeFontFamily", "BodyMediumFontFamily", "BodySmallFontFamily",
		"LabelLargeFontFamily", "LabelMediumFontFamily", "LabelSmallFontFamily", "LabelExtraSmallFontFamily",
		"CaptionLargeFontFamily", "CaptionMediumFontFamily", "CaptionSmallFontFamily",
	];

	private static readonly DependencyProperty BaseChromeFontSizeProperty = DependencyProperty.RegisterAttached(
		"BaseChromeFontSize", typeof( double ), typeof( FullTypographyService ), new PropertyMetadata( double.NaN ) );

	private readonly IUiConfigStore _configStore;
	private readonly IThemeController _theme;
	private readonly List<WeakReference<FrameworkElement>> _roots = [];
	private (UiFontFamily Choice, FontFamily Value)? _cachedFont;
	private DispatcherQueueTimer? _saveTimer;

	public FullTypographyService( IUiConfigStore configStore, IThemeController theme )
	{
		_configStore = configStore;
		_theme = theme;
	}

	public AccessibilitySettings Settings => _configStore.GlobalData.GetAccessibility();
	public TextSize TextSize => Settings.TextSize;
	public UiFontFamily FontFamily => Settings.FontFamily;
	public bool ComfortableRowSpacing => Settings.ComfortableRowSpacing;
	public bool HighContrastText => Settings.HighContrastText;
	public FontFamily CurrentFontFamily => GetFontFamily( Settings.FontFamily );
	public double EffectiveListFontSize => Settings.EffectiveListFontSize;
	public double EffectiveChromeFontSize => Settings.EffectiveChromeFontSize;
	public double EffectiveCellPadX => Settings.EffectiveCellPadX;
	public int CharacterSpacing => Settings.CharacterSpacing;
	public double ColumnScale => Settings.ColumnScale;
	public double EffectiveTracking => Settings.EffectiveTracking;

	public event Action? TypographyChanged;

	public double ComputeRowHeight( double baseHeight ) => Settings.RowHeight( baseHeight );
	public double ComputeTreeRowHeight() => Settings.EffectiveTreeHeight();

	public static string FontUriFor( UiFontFamily family ) =>
#if WINDOWS
		family switch
		{
			UiFontFamily.Barlow      => "ms-appx:///Assets/Fonts/#Barlow",
			UiFontFamily.OpenSans    => "ms-appx:///Assets/Fonts/#Open Sans",
			UiFontFamily.SegoeUi     => "Segoe UI",
			UiFontFamily.IbmPlexSans => "ms-appx:///Assets/Fonts/#IBM Plex Sans",
			_                        => "ms-appx:///Assets/Fonts/#Inter",
		};
#else
		family switch
		{
			UiFontFamily.Barlow      => "ms-appx:///Assets/Fonts/Barlow.ttf#Barlow",
			UiFontFamily.OpenSans    => "ms-appx:///Assets/Fonts/OpenSans.ttf#Open Sans",
			UiFontFamily.SegoeUi     => "Segoe UI, ms-appx:///Assets/Fonts/Inter.ttf#Inter",
			UiFontFamily.IbmPlexSans => "ms-appx:///Assets/Fonts/IBMPlexSans.ttf#IBM Plex Sans",
			_                        => "ms-appx:///Assets/Fonts/Inter.ttf#Inter",
		};
#endif

	public FontFamily GetFontFamily( UiFontFamily family )
		=> _cachedFont is { } c && c.Choice == family ? c.Value : ( _cachedFont = (family, new FontFamily( FontUriFor( family ) )) ).Value.Value;

	public void ApplyStartupResources( ResourceDictionary resources, AppUiConfig savedConfig )
	{
		AccessibilitySettings saved = savedConfig.GetAccessibility();
		ApplyResources( resources, saved );
#if !WINDOWS
		Uno.UI.FeatureConfiguration.Font.DefaultTextFontFamily = FontUriFor( saved.FontFamily );
		Uno.UI.FeatureConfiguration.Font.TextScaleFactor = null;
#endif
	}

	public void Attach( Window window )
	{
		if( window.Content is not FrameworkElement root )
			return;
		_roots.RemoveAll( r => !r.TryGetTarget( out FrameworkElement? existing ) || ReferenceEquals( existing, root ) );
		_roots.Add( new( root ) );
		ApplyToSubtree( root, Settings );
	}

	public void ApplyToElement( FrameworkElement? element )
	{
		if( element is null )
			return;
		if( element.IsLoaded )
		{
			ApplyToSubtree( element, Settings );
			return;
		}
		RoutedEventHandler? onLoaded = null;
		onLoaded = ( sender, _ ) =>
		{
			( (FrameworkElement)sender ).Loaded -= onLoaded;
			ApplyToSubtree( (FrameworkElement)sender, Settings );
		};
		element.Loaded += onLoaded;
	}

	public void SetFontFamily( UiFontFamily family )
	{
		AccessibilitySettings settings = Settings;
		if( settings.FontFamily == family )
			return;
		settings.FontFamily = family;
		_configStore.GlobalData.SetAccessibility( settings );
		_configStore.SaveSafe();
		RefreshAll();
	}

	public void SetTextSize( TextSize size )
	{
		AccessibilitySettings settings = Settings;
		if( settings.TextSize == size && !settings.HasCustomOverrides )
			return;
		settings.ApplyPreset( size );
		_configStore.GlobalData.SetAccessibility( settings );
		_configStore.SaveSafe();
		RefreshAll();
	}

	public void SetComfortableRowSpacing( bool on )
	{
		AccessibilitySettings settings = Settings;
		if( settings.ComfortableRowSpacing == on )
			return;
		settings.ComfortableRowSpacing = on;
		_configStore.GlobalData.SetAccessibility( settings );
		_configStore.SaveSafe();
		RefreshAll();
	}

	public void SetHighContrastText( bool on ) => _theme.SetHighContrastText( on );

	public void UpdateTuning( Action<AccessibilitySettings> mutate )
	{
		AccessibilitySettings settings = Settings;
		mutate( settings );
		_configStore.GlobalData.SetAccessibility( settings );
		RefreshAll();
		if( DispatcherQueue.GetForCurrentThread() is not { } queue )
		{
			_configStore.SaveSafe();
			return;
		}
		if( _saveTimer is null )
		{
			_saveTimer = queue.CreateTimer();
			_saveTimer.Interval = TimeSpan.FromMilliseconds( SaveDebounceMs );
			_saveTimer.IsRepeating = false;
			_saveTimer.Tick += ( _, _ ) => _configStore.SaveSafe();
		}
		_saveTimer.Stop();
		_saveTimer.Start();
	}

	public void RefreshAll()
	{
		AccessibilitySettings settings = Settings;
		if( Application.Current?.Resources is { } resources )
			ApplyResources( resources, settings );
#if !WINDOWS
		Uno.UI.FeatureConfiguration.Font.DefaultTextFontFamily = FontUriFor( settings.FontFamily );
#endif
		_roots.RemoveAll( static r => !r.TryGetTarget( out _ ) );
		foreach( WeakReference<FrameworkElement> weak in _roots )
		{
			if( weak.TryGetTarget( out FrameworkElement? root ) )
				ApplyToSubtree( root, settings );
		}
		RowSizing.RefreshAll();
		TypographyChanged?.Invoke();
	}

	private static bool IsIconFont( FontFamily? ff )
		=> ff?.Source is { Length: > 0 } s
		&& ( s.Contains( "Icon", StringComparison.OrdinalIgnoreCase )
			|| s.Contains( "Symbol", StringComparison.OrdinalIgnoreCase )
			|| s.Contains( "MDL2", StringComparison.OrdinalIgnoreCase )
			|| s.Contains( "fluentui-assets", StringComparison.OrdinalIgnoreCase ) );

	private static void WalkVisualTree( DependencyObject node, Func<DependencyObject, bool> visit )
	{
		if( !visit( node ) )
			return;
		int count = VisualTreeHelper.GetChildrenCount( node );
		for( int i = 0; i < count; i++ )
			WalkVisualTree( VisualTreeHelper.GetChild( node, i ), visit );
	}

	private void ApplyResources( ResourceDictionary resources, AccessibilitySettings settings )
	{
		FontFamily font = GetFontFamily( settings.FontFamily );
		foreach( string key in FontFamilyKeys )
			resources[ key ] = font;

		double chrome = settings.EffectiveChromeFontSize;
		resources[ "TreeViewItemMinHeight" ] = settings.EffectiveTreeHeight();
		resources[ "TabViewItemHeaderFontSize" ] = chrome;
		resources[ "TabViewItemMinHeight" ] = Math.Clamp( Math.Round( chrome + 22 ), 32, 54 );
	}

	private void ApplyToSubtree( DependencyObject root, AccessibilitySettings settings )
	{
		FontFamily font = GetFontFamily( settings.FontFamily );
		int spacing = settings.CharacterSpacing;
		double chromeDelta = settings.EffectiveChromeFontSize - AccessibilitySettings.DefaultChromeFont;
		WalkVisualTree( root, node =>
		{
			if( node is FontIcon or SymbolIcon or TableViewRow or TreeViewItem or ListViewItem
				|| ( node is TableView or ListView && !double.IsNaN( RowSizing.GetBaseFontSize( node ) ) ) )
				return false;
			if( node is Control ctrl && !IsIconFont( ctrl.FontFamily ) )
			{
				ctrl.FontFamily = font;
#if WINDOWS
				ctrl.CharacterSpacing = spacing;
#endif
				if( node is ButtonBase or TabViewItem or ComboBox or TextBox or BreadcrumbBar or RadioButton )
					ApplyChromeSize( ctrl, chromeDelta );
			}
			else if( node is TextBlock tb && !IsIconFont( tb.FontFamily ) )
			{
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
		if( double.IsNaN( current ) || current <= 0 )
			return;
		double baseSize = (double)element.GetValue( BaseChromeFontSizeProperty );
		if( double.IsNaN( baseSize ) )
			element.SetValue( BaseChromeFontSizeProperty, baseSize = current );
		double next = Math.Clamp( baseSize + delta, 9, 28 );
		if( Math.Abs( current - next ) < 0.05 )
			return;
		if( element is Control targetCtrl )
			targetCtrl.FontSize = next;
		else if( element is TextBlock targetTb )
			targetTb.FontSize = next;
	}
}
