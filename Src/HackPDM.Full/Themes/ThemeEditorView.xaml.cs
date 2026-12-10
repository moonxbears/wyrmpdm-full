using System;
using System.Threading;

using HackPDM.Core.Configuration;
using HackPDM.Core.Primitives;
using HackPDM.Infrastructure;
using HackPDM.UI.Kernel.Hosting;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace HackPDM.Themes;

[Microsoft.UI.Xaml.Data.Bindable]
public sealed class SampleRow( string name, string status, string size, string modUser )
{
	public string Name { get; } = name;
	public string Status { get; } = status;
	public string Size { get; } = size;
	public string ModUser { get; } = modUser;
}

/// <summary>Theme editor plus a preview of every control type the app uses.</summary>
public sealed partial class ThemeEditorView : Page
{
	private const int PhaseDelayMs = 16;

	private readonly UiSubscriptionScope _lifecycleScope = new();
	private bool _syncingPicker;
	private bool _dialogOpen;
	private CancellationTokenSource? _loadCts;

	public ThemeEditorViewModel ViewModel { get; }

	public ThemeEditorView( ThemeEditorViewModel viewModel )
	{
		ArgumentNullException.ThrowIfNull( viewModel );
		this.ViewModel = viewModel;
		this.InitializeComponent();
		this.Loaded += this.OnLoaded;
		this.Unloaded += this.OnUnloaded;
	}

	private void OnLoaded( object sender, RoutedEventArgs e )
	{
		this._lifecycleScope.Clear();
		this.ViewModel.SelectedColorValueChanged += this.ShowInPicker;
		this._lifecycleScope.Add( () => this.ViewModel.SelectedColorValueChanged -= this.ShowInPicker );

		_ = PageHelpers.RunPhasedLoadAsync(
			this, CtsHelper.Replace( ref this._loadCts ).Token, "ThemeEditor", "Phased theme preview load",
			async token => {
				this.ViewModel.IsColorListLoaded = true;
				for( int i = this.ViewModel.DisplayedColors.Count; i < this.ViewModel.Colors.Count; ) {
					if( !await PageHelpers.WaitPhaseAsync( this, PhaseDelayMs, token ) ) {
						return;
					}
					int batchEnd = Math.Min( i + 3, this.ViewModel.Colors.Count );
					for( ; i < batchEnd; i++ ) {
						this.ViewModel.DisplayedColors.Add( this.ViewModel.Colors[ i ] );
					}
					if( this.ColorList is not null && this.ViewModel.SelectedColor is { } sel
						&& this.ViewModel.DisplayedColors.Contains( sel )
						&& !ReferenceEquals( this.ColorList.SelectedItem, sel ) ) {
						this.ColorList.SelectedItem = sel;
					}
				}

				(int DelayMs, Action Step)[] phases =
				[
					(PhaseDelayMs, () =>
					{
						this.ViewModel.IsPickerLoaded = true;
						this.ShowInPicker( ArgbColor.TryParse( this.ViewModel.SelectedColor?.Hex, out ArgbColor c ) ? c : null );
					}),
					(PhaseDelayMs, () => this.ViewModel.IsPreviewTopLoaded = true),
					(PhaseDelayMs, () => this.ViewModel.IsPreviewButtonsLoaded = true),
					(PhaseDelayMs, () => this.ViewModel.IsPreviewMiddleLoaded = true),
					(PhaseDelayMs, () => this.ViewModel.IsPreviewInputs2Loaded = true),
					(PhaseDelayMs, () =>
					{
						this.ViewModel.IsPreviewNavLoaded = true;
						if( this.SampleBreadcrumb is not null ) {
							this.SampleBreadcrumb.ItemsSource = new[] { "root", "projects", "widget", "parts" };
						}
					}),
					(PhaseDelayMs, () =>
					{
						this.ViewModel.IsPreviewListsLoaded = true;
						if( this.SampleList is { ItemsSource: null } ) {
							this.SampleList.ItemsSource = new[] { "List item", "Selected list item", "Another item" };
							this.SampleList.SelectedIndex = 1;
						}
					}),
					(PhaseDelayMs, () => this.ViewModel.IsPreviewTreeLoaded = true),
					(0, this.FillTreeSample),
					(PhaseDelayMs, () => this.ViewModel.IsPreviewTableLoaded = true),
					(0, this.FillTableSample),
					(PhaseDelayMs, () => this.ViewModel.IsPreviewStatusLoaded = true),
				];
				foreach( (int delayMs, Action step) in phases ) {
					if( !await PageHelpers.WaitPhaseAsync( this, delayMs, token ) ) {
						return;
					}
					step();
				}
			} );
	}

	private void OnUnloaded( object sender, RoutedEventArgs e )
	{
		CtsHelper.CancelAndDispose( ref this._loadCts );
		this._lifecycleScope.Clear();
	}

	private void ColorList_SelectionChanged( object sender, SelectionChangedEventArgs e )
	{
		if( e.AddedItems.Count > 0 && e.AddedItems[ 0 ] is ThemeColorItem item ) {
			this.ViewModel.SelectedColor = item;
		}
	}

	private void ShowInPicker( ArgbColor? color )
	{
		if( this.Picker is null ) {
			return;
		}
		UiGuards.RunSuppressed( ref this._syncingPicker, () => {
			if( color is { } c ) {
				this.Picker.Color = c.ToUiColor();
			}
		} );
	}

	private void Picker_ColorChanged( ColorPicker sender, ColorChangedEventArgs args )
	{
		if( !this._syncingPicker ) {
			this.ViewModel.SetSelectedColor( args.NewColor.ToArgbColor() );
		}
	}

	private async void ShowDialog_Click( object sender, RoutedEventArgs e )
	{
		if( this._dialogOpen ) {
			return;
		}
		this._dialogOpen = true;
		try {
			await new ContentDialog {
				XamlRoot = this.XamlRoot,
				Title = "Dialog",
				Content = "Message boxes and confirmations use this surface.",
				PrimaryButtonText = "OK",
				CloseButtonText = "Cancel",
				DefaultButton = ContentDialogButton.Primary,
				RequestedTheme = this.ActualTheme,
			}.ShowAsync();
		} catch( Exception ex ) {
			HackLogger.Warn( "ThemeEditor", $"Preview dialog failed: {ex.Message}", ex );
		} finally {
			this._dialogOpen = false;
		}
	}

	private void FillTreeSample()
	{
		if( this.SampleTree is not { RootNodes.Count: 0 } ) {
			return;
		}
		TreeViewNode projects = new() { Content = "projects", IsExpanded = true };
		projects.Children.Add( new TreeViewNode { Content = "widget" } );
		projects.Children.Add( new TreeViewNode { Content = "gadget" } );
		TreeViewNode root = new() { Content = "root", IsExpanded = true };
		root.Children.Add( projects );
		root.Children.Add( new TreeViewNode { Content = "library" } );
		this.SampleTree.RootNodes.Add( root );
	}

	private void FillTableSample()
	{
		if( this.SampleTable is not { ItemsSource: null } ) {
			return;
		}
		this.SampleTable.ItemsSource = new[]
		{
			new SampleRow( "bracket.sldprt", "ok", "1.2 MB", "admin" ),
			new SampleRow( "housing.sldasm", "checked out", "4.8 MB", "jdoe" ),
			new SampleRow( "drawing.slddrw", "local only", "860 KB", "" ),
			new SampleRow( "spec.pdf", "remote only", "210 KB", "admin" ),
		};
	}
}