using System;
using System.Globalization;
using System.Linq;

using HackPDM.Full.Presentation.Configuration;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace HackPDM.Settings;

/// <summary>Settings → Accessibility: typeface, size presets, fine-tune sliders, high-contrast, and row spacing.</summary>
public sealed partial class AccessibilitySettingsView : Page
{
	private readonly FullTypographyService _typography;
	private bool _syncing;

	public AccessibilitySettingsView( FullTypographyService typography )
	{
		ArgumentNullException.ThrowIfNull( typography );
		this._typography = typography;
		this.InitializeComponent();
		this.FontFamilyCombo.ItemsSource = AccessibilitySettings.FontChoices.Select( static f => f.DisplayName ).ToArray();
		this.SyncFromSettings();
	}

	private void SyncFromSettings()
	{
		this._syncing = true;
		AccessibilitySettings s = this._typography.Settings;
		this.FontFamilyCombo.SelectedIndex = Array.FindIndex( AccessibilitySettings.FontChoices, f => f.Value == s.FontFamily );
		this.TextSizeChoices.SelectedIndex = s.HasCustomOverrides ? -1 : ( int )s.TextSize;
		this.HighContrastToggle.IsOn = s.HighContrastText;
		this.RowSpacingToggle.IsOn = s.ComfortableRowSpacing;

		this.ListFontSlider.Value = s.EffectiveListFontSize;
		this.ChromeSlider.Value = s.EffectiveChromeFontSize;
		this.RowHeightSlider.Value = s.EffectiveRowHeight;
		this.TreeRowSlider.Value = s.EffectiveTreeRowHeight;
		this.CellPadXSlider.Value = s.EffectiveCellPadX;
		this.TrackingSlider.Value = s.EffectiveTracking;
		this.UpdateHeaders( s );
		this._syncing = false;
	}

	private void UpdateHeaders( AccessibilitySettings s )
	{
		this.ListFontSlider.Header = FormatPx( "List font", s.EffectiveListFontSize );
		this.ChromeSlider.Header = FormatPx( "Chrome", s.EffectiveChromeFontSize );
		this.RowHeightSlider.Header = FormatPx( "Row height", s.EffectiveRowHeight );
		this.TreeRowSlider.Header = FormatPx( "Tree row", s.EffectiveTreeRowHeight );
		this.CellPadXSlider.Header = FormatPx( "Cell pad X", s.EffectiveCellPadX );
		double tr = Math.Round( s.EffectiveTracking, 3 );
		this.TrackingSlider.Header = tr == 0
			? "Tracking · 0em"
			: string.Create( CultureInfo.InvariantCulture, $"Tracking · {( tr > 0 ? "+" : "" )}{tr:0.###}em" );
	}

	private static string FormatPx( string label, double v )
	{
		return string.Create( CultureInfo.InvariantCulture, $"{label} · {Math.Round( v, 1 ):0.#}px" );
	}

	private void FontFamilyCombo_SelectionChanged( object sender, SelectionChangedEventArgs e )
	{
		int idx = this.FontFamilyCombo.SelectedIndex;
		if( this._syncing || idx < 0 || idx >= AccessibilitySettings.FontChoices.Length ) {
			return;
		}
		this._typography.SetFontFamily( AccessibilitySettings.FontChoices[ idx ].Value );
	}

	private void TextSizeChoices_SelectionChanged( object sender, SelectionChangedEventArgs e )
	{
		if( this._syncing || this.TextSizeChoices.SelectedItem is not RadioButton { Tag: string tag }
			|| !Enum.TryParse( tag, out TextSize size ) ) {
			return;
		}
		this._typography.SetTextSize( size );
		this.SyncFromSettings();
	}

	private void Slider_ValueChanged( object sender, RangeBaseValueChangedEventArgs e )
	{
		if( this._syncing ) {
			return;
		}
		double val = e.NewValue;
		this._typography.UpdateTuning( s => {
			if( ReferenceEquals( sender, this.ListFontSlider ) ) {
				s.ListFontSize = Math.Round( val * 2 ) / 2;
			} else if( ReferenceEquals( sender, this.ChromeSlider ) ) {
				s.ChromeFontSize = Math.Round( val * 2 ) / 2;
			} else if( ReferenceEquals( sender, this.RowHeightSlider ) ) {
				s.RowHeightOverride = Math.Round( val );
			} else if( ReferenceEquals( sender, this.TreeRowSlider ) ) {
				s.TreeRowHeight = Math.Round( val );
			} else if( ReferenceEquals( sender, this.CellPadXSlider ) ) {
				s.CellPadX = Math.Round( val );
			} else if( ReferenceEquals( sender, this.TrackingSlider ) ) {
				s.Tracking = Math.Round( val, 3 );
			}
		} );
		this._syncing = true;
		this.TextSizeChoices.SelectedIndex = -1;
		this.UpdateHeaders( this._typography.Settings );
		this._syncing = false;
	}

	private void HighContrastToggle_Toggled( object sender, RoutedEventArgs e )
	{
		if( !this._syncing ) {
			this._typography.SetHighContrastText( this.HighContrastToggle.IsOn );
		}
	}

	private void RowSpacingToggle_Toggled( object sender, RoutedEventArgs e )
	{
		if( !this._syncing ) {
			this._typography.SetComfortableRowSpacing( this.RowSpacingToggle.IsOn );
		}
	}
}