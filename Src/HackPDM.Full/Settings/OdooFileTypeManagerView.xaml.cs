using System;

using HackPDM.Controls;
using HackPDM.Infrastructure;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

using Windows.System;

namespace HackPDM.Settings;

/// <summary>Displays the Odoo server's registered <c>hp.type</c> extensions/categories and <c>hp.entry.name.filter</c> ignore rules.</summary>
public sealed partial class OdooFileTypeManagerView : Page
{
	private static readonly TableColumnSpec[] s_typeCols =
	[
		new( "Extension", "TypeExtensionCell", 115, SortMemberPath: "Extension" ),
		new( "Category", "TypeCategoryCell", 170, SortMemberPath: "Category" ),
		new( "Regex", "TypeRegexCell", 220, SortMemberPath: "RegEx" ),
		new( "Description", "TypeDescriptionCell", SortMemberPath: "Description" ),
	];

	private static readonly TableColumnSpec[] s_filterCols =
	[
		new( "Pattern", "FilterProtoCell", 160, SortMemberPath: "Proto" ),
		new( "Regular Expression", "FilterRegexCell", 240, SortMemberPath: "RegEx" ),
		new( "Description", "FilterDescriptionCell", SortMemberPath: "Description" ),
	];

	private static readonly TableColumnSpec[] s_unknownCols =
	[
		new( "Extension", "UnknownExtensionCell", 140, SortMemberPath: "Extension" ),
		new( "Files", "UnknownCountCell", 90, SortMemberPath: "FileCount" ),
		new( "Sample Path", "UnknownSamplePathCell", SortMemberPath: "SamplePath" ),
	];

	private WeakReference<Window>? _windowRef;

	public OdooFileTypeManagerViewModel ViewModel { get; }

	public OdooFileTypeManagerView( OdooFileTypeManagerViewModel viewModel )
	{
		ArgumentNullException.ThrowIfNull( viewModel );
		this.ViewModel = viewModel;
		this.InitializeComponent();
		TableColumns.Populate( this.FileTypesTable, this.Resources, s_typeCols );
		TableColumns.Populate( this.EntryFiltersTable, this.Resources, s_filterCols );
		TableColumns.Populate( this.UnknownExtensionsTable, this.Resources, s_unknownCols );
		this.ViewModel.UnknownExtensionsScanCompleted += this.OnUnknownExtensionsScanCompleted;
		this.KeyDown += this.OnPageKeyDown;
		OperationLockedViewModelBase.BindLifecycle(
			this,
			this.ViewModel,
			onLoaded: () => _ = this.ViewModel.LoadFromCacheAsync(),
			onUnloaded: this.Cleanup,
			disposeOnUnload: true );
	}

	public void StoreWindowInstance( Window? window )
	{
		this.DetachWindowClosed();
		this._windowRef = window is null ? null : new WeakReference<Window>( window );
		if( window is not null ) {
			window.Closed += this.OnHostWindowClosed;
		}
	}

	private void OnHostWindowClosed( object sender, WindowEventArgs args )
	{
		this.ViewModel.Detach();
		this.Cleanup();
	}

	private void Cleanup()
	{
		this.DetachWindowClosed();
		this.KeyDown -= this.OnPageKeyDown;
		this.ViewModel.UnknownExtensionsScanCompleted -= this.OnUnknownExtensionsScanCompleted;
		this.ViewModel.CancelPendingOperations();
	}

	private void OnUnknownExtensionsScanCompleted()
	{
		if( this.RulesTabView is not null ) {
			this.RulesTabView.SelectedIndex = 2;
		}
	}

	private void DetachWindowClosed()
	{
		if( this._windowRef is not null && this._windowRef.TryGetTarget( out Window? existing ) ) {
			existing.Closed -= this.OnHostWindowClosed;
		}
		this._windowRef = null;
	}

	private void CloseButton_Click( object sender, RoutedEventArgs e )
	{
		this.CloseHostWindow();
	}

	private void OnPageKeyDown( object sender, KeyRoutedEventArgs e )
	{
		if( e.Key != VirtualKey.Escape || this.ViewModel.IsOperationLocked ) {
			return;
		}
		e.Handled = true;
		this.CloseHostWindow();
	}

	private void CloseHostWindow()
	{
		Window? target = null;
		if( this._windowRef is not null ) {
			_ = this._windowRef.TryGetTarget( out target );
		}
		target?.Close();
	}
}