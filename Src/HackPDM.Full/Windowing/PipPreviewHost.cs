using System;

using HackPDM.Core.Configuration;
using HackPDM.UI.Contracts;

using Microsoft.UI.Xaml;

namespace HackPDM.Windowing;

/// <summary>
/// Full edition Picture-in-Picture preview host implementing both <see cref="IPreviewHost"/>
/// and <see cref="IPreviewActionProvider"/> so the pop-out toggle composes cleanly via
/// <c>fileManager.preview.headerActions</c> with deterministic <see cref="IDisposable"/> shutdown.
/// </summary>
public sealed class PipPreviewHost(
	IThemeController? theme = null,
	ITypographyController? typography = null ) : IPreviewHost, IPreviewActionProvider
{
	public const string ActionProviderId = "full.preview.popOut";

	private readonly IThemeController? _theme = theme;
	private readonly ITypographyController? _typography = typography;
	private PipWindow? _pipWindow;
	private Func<PreviewSnapshot>? _snapshotProvider;
	private PreviewSnapshot _lastSnapshot = new( Image: null, StatusText: "No preview available", Title: "Preview" );
	private bool _disposed;

	public string ProviderId => ActionProviderId;
	public int Priority => 20;
	public bool SupportsPopOut => true;
	public bool IsPoppedOut => this._pipWindow is not null;

	public event Action? PopOutStateChanged;

	/// <summary>
	/// Captures the live preview-snapshot delegate while deferring button rendering to
	/// <c>UiSlotKeys.FileManagerPreviewActions</c> so the pop-out action is declarative and non-duplicated.
	/// </summary>
	UIElement? IPreviewActionProvider.CreateHeaderAction( Func<PreviewSnapshot> getCurrentSnapshot )
	{
		ArgumentNullException.ThrowIfNull( getCurrentSnapshot );
		this._snapshotProvider = getCurrentSnapshot;
		return null;
	}

	UIElement? IPreviewHost.CreateHeaderAction( Func<PreviewSnapshot> getCurrentSnapshot )
	{
		ArgumentNullException.ThrowIfNull( getCurrentSnapshot );
		this._snapshotProvider = getCurrentSnapshot;
		return null;
	}

	public void UpdatePreview( PreviewSnapshot snapshot )
	{
		ArgumentNullException.ThrowIfNull( snapshot );
		this._lastSnapshot = snapshot;
		this._pipWindow?.SetPreview( snapshot.Image, snapshot.StatusText, snapshot.Title );
	}

	/// <summary>Toggles the floating Picture-in-Picture preview window using the latest preview snapshot.</summary>
	public void TogglePopOut()
	{
		if( this._disposed ) {
			return;
		}
		if( this._pipWindow is not null ) {
			this.ClosePopOut();
			return;
		}

		PreviewSnapshot snapshot = this._snapshotProvider?.Invoke() ?? this._lastSnapshot;
		this.OpenPopOut( snapshot );
	}

	public void ClosePopOut()
	{
		if( this._pipWindow is not { } window ) {
			return;
		}
		this._pipWindow = null;
		window.ReturnRequested -= this.OnWindowReturnRequested;
		window.Closed -= this.OnWindowClosed;
		try {
			window.Close();
		} catch( Exception ex ) {
			HackLogger.Warn( nameof( PipPreviewHost ), $"Closing PiP window failed: {ex.Message}", ex );
		}
		this.PopOutStateChanged?.Invoke();
	}

	public void Dispose()
	{
		if( this._disposed ) {
			return;
		}
		this._disposed = true;
		this._snapshotProvider = null;
		this.ClosePopOut();
	}

	private void OpenPopOut( PreviewSnapshot snapshot )
	{
		PipWindow window = new( this._theme, this._typography );
		window.ReturnRequested += this.OnWindowReturnRequested;
		window.Closed += this.OnWindowClosed;
		window.SetPreview( snapshot.Image, snapshot.StatusText, snapshot.Title );
		this._pipWindow = window;
		window.Activate();
		this.PopOutStateChanged?.Invoke();
	}

	private void OnWindowReturnRequested( object? sender, EventArgs e )
	{
		this.ClosePopOut();
	}

	private void OnWindowClosed( object sender, WindowEventArgs args )
	{
		if( this._pipWindow is not { } window ) {
			return;
		}
		this._pipWindow = null;
		window.ReturnRequested -= this.OnWindowReturnRequested;
		window.Closed -= this.OnWindowClosed;
		this.PopOutStateChanged?.Invoke();
	}
}