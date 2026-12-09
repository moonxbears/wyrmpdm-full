using System;

using HackPDM.Infrastructure;
using HackPDM.UI.Kernel.Contracts;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace HackPDM.Windowing;

/// <summary>Full edition preview host supporting Picture-in-Picture pop-out via <see cref="PipWindow"/>.</summary>
public sealed class PipPreviewHost : IPreviewHost
{
	private PipWindow? _pipWindow;
	private PreviewSnapshot _lastSnapshot = new( null, string.Empty, "Preview" );

	public bool SupportsPopOut => true;
	public bool IsPoppedOut => _pipWindow is not null;

	public event Action? PopOutStateChanged;

	public UIElement? CreateHeaderAction( Func<PreviewSnapshot> getSnapshot )
	{
		Button popOutButton = new()
		{
			Name = "PreviewPopOutButton",
			Content = new FontIcon { Glyph = "\uE73F", FontSize = 13 },
		};
		if( Application.Current?.Resources?.TryGetValue( "PaneIconButtonStyle", out object? styleObj ) == true
			&& styleObj is Style style )
		{
			popOutButton.Style = style;
		}
		ToolTipService.SetToolTip( popOutButton, "Pop preview into Picture-in-Picture window" );
		popOutButton.Click += ( _, _ ) => TogglePopOut( getSnapshot() );
		return popOutButton;
	}

	public void UpdatePreview( PreviewSnapshot snapshot )
	{
		_lastSnapshot = snapshot;
		_pipWindow?.SetPreview( snapshot.Image, snapshot.StatusText, snapshot.Title );
	}

	public void ClosePopOut()
	{
		if( _pipWindow is not { } window )
			return;
		_pipWindow = null;
		window.ReturnRequested -= OnWindowReturnRequested;
		window.Closed -= OnWindowClosed;
		try
		{
			window.Close();
		}
		catch ( Exception ex )
		{
			HackLogger.Warn( nameof( PipPreviewHost ), $"Closing PiP window failed: {ex.Message}", ex );
		}
		PopOutStateChanged?.Invoke();
	}

	public void Dispose() => ClosePopOut();

	private void TogglePopOut( PreviewSnapshot snapshot )
	{
		if( _pipWindow is not null )
		{
			ClosePopOut();
			return;
		}

		_lastSnapshot = snapshot;
		PipWindow window = new();
		window.ReturnRequested += OnWindowReturnRequested;
		window.Closed += OnWindowClosed;
		window.SetPreview( snapshot.Image, snapshot.StatusText, snapshot.Title );
		_pipWindow = window;
		window.Activate();
		PopOutStateChanged?.Invoke();
	}

	private void OnWindowReturnRequested( object? sender, EventArgs e ) => ClosePopOut();

	private void OnWindowClosed( object sender, WindowEventArgs args )
	{
		if( _pipWindow is not { } window )
			return;
		_pipWindow = null;
		window.ReturnRequested -= OnWindowReturnRequested;
		window.Closed -= OnWindowClosed;
		PopOutStateChanged?.Invoke();
	}
}
