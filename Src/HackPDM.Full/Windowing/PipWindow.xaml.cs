using System;

using HackPDM.Core.Configuration;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Infrastructure;
using HackPDM.Presentation.Contracts;
using HackPDM.UI.Contracts;

#if WINDOWS
using Microsoft.UI.Composition.SystemBackdrops;
#endif
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace HackPDM.Windowing;

/// <summary>Compact always-on-top Picture-in-Picture window for the file manager's image preview.</summary>
public sealed partial class PipWindow : Window, IUiLockableWindow
{
	private readonly IThemeController? _theme;
	private readonly ITypographyController? _typography;
	private bool _isUiLocked;

	public event EventHandler? ReturnRequested;

	public PipWindow( IThemeController? theme = null, ITypographyController? typography = null )
	{
		this._theme = theme;
		this._typography = typography;
		this.InitializeComponent();
		this.ConfigureWindow();
	}

	private void ConfigureWindow()
	{
#if WINDOWS
		try {
			if( MicaController.IsSupported() ) {
				this.SystemBackdrop = new MicaBackdrop();
			}
		} catch( Exception ex ) {
			HackLogger.Warn( nameof( PipWindow ), $"MicaBackdrop unavailable: {ex.Message}", ex );
		}
#endif
		X11WindowInterop.KeepRenderChildInSync( this );
		bool compactOverlay = false;
#if WINDOWS
		if( this.SetWindowType( AppWindowPresenterKind.CompactOverlay ) ) {
			compactOverlay = true;
			this.ExtendsContentIntoTitleBar = true;
			this.PipTitleBar.Visibility = Visibility.Visible;
			this.SetTitleBar( this.PipTitleBar );
		}
#endif
		try {
			WindowStateTracker.TrackWindow( this, FullWindowPresetKeys.PipWindow );
			WindowPreset preset = WindowHelper.Preset( FullWindowPresetKeys.PipWindow );
			WindowHelper.ApplyPreset( this, preset with {
				Title = string.IsNullOrWhiteSpace( this.Title ) ? preset.Title : this.Title,
				Kind = compactOverlay ? AppWindowPresenterKind.CompactOverlay : AppWindowPresenterKind.Overlapped,
				IsMaximized = false,
			} );
		} catch( Exception ex ) {
			HackLogger.Warn( nameof( PipWindow ), $"Applying PiP window preset failed: {ex.Message}", ex );
		}

		if( !compactOverlay ) {
			try {
				if( this.AppWindow?.Presenter?.Kind != AppWindowPresenterKind.Overlapped ) {
					this.SetWindowType( AppWindowPresenterKind.Overlapped );
				}
				if( this.AppWindow?.Presenter is OverlappedPresenter presenter ) {
					presenter.IsAlwaysOnTop = true;
					presenter.IsMaximizable = false;
					presenter.IsMinimizable = false;
				}
			} catch( Exception ex ) {
				HackLogger.Warn( nameof( PipWindow ), $"Configuring overlapped PiP presenter failed: {ex.Message}", ex );
			}
		}

		WindowHelper.ApplyAppIcon( this );
		this._theme?.Attach( this );
		this._typography?.Attach( this );
		this.Closed += this.OnPipWindowClosed;
		UiLockCoordinator.TrackWindow( this, FullWindowPresetKeys.PipWindow );
	}

	public void SetUiLocked( bool isLocked, string? activeOperation )
	{
		this._isUiLocked = isLocked;
		this.PipContentRoot.IsHitTestVisible = !isLocked;
		this.ExitPipButton.IsEnabled = !isLocked;
		this.ExitPipButton.IsHitTestVisible = !isLocked;
		this.PipLockOverlay.Visibility = isLocked.ToVisibility();
		ToolTipService.SetToolTip( this.PipLockOverlay, isLocked ? UiLockRules.FormatLockTooltip( activeOperation ) : null );
	}

	public void SetPreview( ImageSource? source, string? statusText = null, string? title = null )
	{
		if( !string.IsNullOrWhiteSpace( title ) ) {
			this.Title = title;
		}
		bool hasImage = source is not null;
		this.PipImage.Source = source;
		this.PipImage.Visibility = hasImage.ToVisibility();
		this.PipEmptyText.Visibility = ( !hasImage ).ToVisibility();
		this.PipEmptyText.Text = string.IsNullOrWhiteSpace( statusText ) ? "No preview available" : statusText;
	}

	private void OnPipWindowClosed( object sender, WindowEventArgs args )
	{
		this.Closed -= this.OnPipWindowClosed;
		this._theme?.Detach( this );
		this._typography?.Detach( this );
	}

	private void OnExitPipClicked( object sender, RoutedEventArgs e )
	{
		if( this._isUiLocked ) {
			return;
		}
		this.ReturnRequested?.Invoke( this, EventArgs.Empty );
	}

	private void OnLockOverlayPointer( object sender, PointerRoutedEventArgs e )
	{
		e.Handled = true;
	}

	private void OnLockOverlayRightTapped( object sender, RightTappedRoutedEventArgs e )
	{
		e.Handled = true;
	}
}