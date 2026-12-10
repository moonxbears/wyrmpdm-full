using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HackPDM.Controls;
using HackPDM.Core.Configuration;
using HackPDM.Core.Services;
using HackPDM.Full.Graph;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Full.Presentation.Graph;
using HackPDM.Full.Presentation.Navigation;
using HackPDM.Infrastructure;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.FileManager;
using HackPDM.Presentation.State;
using HackPDM.Themes;
using HackPDM.UI.Kernel.Hosting;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;

using Windows.Foundation;
using Windows.System;

namespace HackPDM.Graph;

/// <summary>
/// Dependency graph workspace with folder tree, multi-select file list, interactive graph canvas,
/// and docked file-details drawer.
/// </summary>
public sealed partial class DependencyGraphView : Page
{
	private const double DetailPanelSpace = 336;
	private const double MinPaneWidth = 180;
	private const double MaxPaneWidth = 480;
	private const string LogCategory = nameof( FullNavPageIds.DependencyGraph );

	private static readonly string[] s_detailTabHeaders = [ "History", "Where Used", "Dependents", "Properties", "Info" ];

	private readonly IEditionServiceProvider _services;
	private readonly FullThemeService _theme;
	private readonly IUiConfigStore _configStore;
	private readonly FileManagerState _fileManagerState;
	private readonly CancellationTokenSource _leaveCts = new();
	private readonly UiSubscriptionScope _pageScope = new();
	private bool _quietSelection;
	private bool _themeSubscribed;
	private bool _left;
	private GraphDetailTab _selectedDetailTab = GraphDetailTab.History;
	private TreeViewNode? _selectedFolderNode;

	public DependencyGraphViewModel ViewModel { get; }

	private TreeView FolderTree => this.GraphFoldersCard.Tree;

	public DependencyGraphView(
		DependencyGraphViewModel viewModel,
		FullThemeService theme,
		IUiConfigStore configStore,
		FileManagerState fileManagerState,
		IEditionServiceProvider services )
	{
		ArgumentNullException.ThrowIfNull( viewModel );
		ArgumentNullException.ThrowIfNull( theme );
		ArgumentNullException.ThrowIfNull( configStore );
		ArgumentNullException.ThrowIfNull( fileManagerState );
		ArgumentNullException.ThrowIfNull( services );

		this.ViewModel = viewModel;
		this._theme = theme;
		this._configStore = configStore;
		this._fileManagerState = fileManagerState;
		this._services = services;

		this.InitializeComponent();
		this.GraphFoldersCard.BreadcrumbTarget = this.ViewModel.BreadcrumbPath;
		_ = this._pageScope.Add( this.GraphFoldersCard.Configure( this._services ) );

		GraphTheme initialTheme = this._theme.GraphTheme;
		this.Graph.Theme = initialTheme;
		this.ViewModel.SetCurrentTheme( initialTheme );
		this.ViewModel.SetSelectedDetailTab( this._selectedDetailTab, reloadIfOpen: false );
		GraphWorkspaceLayoutSettings graphLayout = this._configStore.GlobalData.WorkspaceLayout.GetGraphLayout();
		this.ToggleFoldersPaneBtn.IsChecked = graphLayout.ShowGraphFoldersPane;
		this.ToggleFilesPaneBtn.IsChecked = graphLayout.ShowGraphFilesPane;
		this.ApplyGraphPaneLayout();

		this.WireEvents();
		this.Unloaded += this.OnUnloaded;
	}

	// ------------------------------------------------------------------ smoke test / public surface

	public GraphDirection Direction => this.ViewModel.Direction;
	internal NodeGraphView GraphView => this.Graph;
	internal IReadOnlyList<GraphEntryItem> Entries => this.ViewModel.Entries;
	internal TreeView Folders => this.FolderTree;
	internal IReadOnlyList<int> Roots => this.ViewModel.Roots;
	internal Task? PendingLoad => this.ViewModel.PendingLoad;
	internal bool DetailsOpen => this.ViewModel.IsDetailsOpen;
	internal Task? DetailsLoad => this.ViewModel.DetailsLoad;
	internal string DetailsText => this.ViewModel.DetailsText;
	internal RangeObservableCollection<HistoryRow> HistoryRows => this.ViewModel.HistoryRows;
	internal RangeObservableCollection<ParentRow> ParentRows => this.ViewModel.ParentRows;
	internal RangeObservableCollection<ChildrenRow> ChildRows => this.ViewModel.ChildRows;

	internal Task OpenFolderAsync( TreeViewNode node )
	{
		return this.SelectFolderAndLoadAsync( node, ensureVisible: true, syncTreeSelection: true, debounce: false );
	}

	internal void SelectEntries( params string[] names )
	{
		this.EntryList.SelectedItems.Clear();
		foreach( object item in this.EntryList.Items ) {
			if( item is GraphEntryItem e && names.Contains( e.Name, StringComparer.OrdinalIgnoreCase ) ) {
				this.EntryList.SelectedItems.Add( item );
			}
		}
	}

	internal void SetSelectAll( bool selected )
	{
		this.SelectAll.IsChecked = selected;
	}

	internal void SetDirection( GraphDirection direction )
	{
		this.ViewModel.Direction = direction;
	}

	internal void CloseDetailsForTest()
	{
		this.ViewModel.CloseDetails();
	}

	internal void ShowDetailTab( string header )
	{
		GraphDetailTab tab = ResolveDetailTab( header: header );
		this._selectedDetailTab = tab;
		if( this.DetailTabs is { IsLoaded: true } tabs && tabs.SelectTabByHeader( header ) ) {
			return;
		}
		this.ViewModel.SetSelectedDetailTab( tab, reloadIfOpen: this.ViewModel.IsDetailsOpen );
	}

	// ------------------------------------------------------------------ lifecycle

	protected override void OnNavigatedTo( NavigationEventArgs e )
	{
		base.OnNavigatedTo( e );
		this._left = false;
		this.SetThemeSubscription( true );
		this.Loaded -= this.OnLoaded;
		this.Loaded += this.OnLoaded;
	}

	protected override void OnNavigatedFrom( NavigationEventArgs e )
	{
		this.Leave();
		base.OnNavigatedFrom( e );
	}

	private void OnUnloaded( object sender, RoutedEventArgs e )
	{
		this.Leave();
	}

	private void WireEvents()
	{
		this.ViewModel.GraphArranged += this.OnGraphArranged;
		this._pageScope.Add( () => this.ViewModel.GraphArranged -= this.OnGraphArranged );
		this.ViewModel.SelectEntryInListRequested += this.OnSelectEntryInListRequested;
		this._pageScope.Add( () => this.ViewModel.SelectEntryInListRequested -= this.OnSelectEntryInListRequested );

		Action clearSelection = () => this.SetEntrySelectionQuietly( [] );
		this.ViewModel.ClearEntryListSelectionRequested += clearSelection;
		this._pageScope.Add( () => this.ViewModel.ClearEntryListSelectionRequested -= clearSelection );

		Action<double> zoomRequested = factor => this.Graph.ZoomBy( factor );
		this.ViewModel.ZoomRequested += zoomRequested;
		this._pageScope.Add( () => this.ViewModel.ZoomRequested -= zoomRequested );

		Action fitRequested = () => this.Graph.Fit();
		this.ViewModel.FitRequested += fitRequested;
		this._pageScope.Add( () => this.ViewModel.FitRequested -= fitRequested );

		this.FolderTree.SelectionChanged += this.OnFolderSelectionChanged;
		this._pageScope.Add( () => this.FolderTree.SelectionChanged -= this.OnFolderSelectionChanged );
		this.FolderBreadcrumb.ItemClicked += this.FolderBreadcrumb_ItemClicked;
		this._pageScope.Add( () => this.FolderBreadcrumb.ItemClicked -= this.FolderBreadcrumb_ItemClicked );

		SelectionChangedEventHandler entrySelectionChanged = ( _, _ ) => this.OnEntrySelectionChanged();
		this.EntryList.SelectionChanged += entrySelectionChanged;
		this._pageScope.Add( () => this.EntryList.SelectionChanged -= entrySelectionChanged );

		RoutedEventHandler selectAllChecked = ( _, _ ) => this.SetAllSelected( true );
		RoutedEventHandler selectAllUnchecked = ( _, _ ) => this.SetAllSelected( false );
		this.SelectAll.Checked += selectAllChecked;
		this.SelectAll.Unchecked += selectAllUnchecked;
		this._pageScope.Add( () => {
			this.SelectAll.Checked -= selectAllChecked;
			this.SelectAll.Unchecked -= selectAllUnchecked;
		} );

		this.Graph.ZoomChanged += this.ViewModel.UpdateZoom;
		this._pageScope.Add( () => this.Graph.ZoomChanged -= this.ViewModel.UpdateZoom );
		this.Graph.NodeSelected += this.OnGraphNodeSelected;
		this._pageScope.Add( () => this.Graph.NodeSelected -= this.OnGraphNodeSelected );
		this.Graph.NodeInvoked += this.ViewModel.FocusNode;
		this._pageScope.Add( () => this.Graph.NodeInvoked -= this.ViewModel.FocusNode );
		this.Graph.NodeContextRequested += this.OnGraphContextRequested;
		this._pageScope.Add( () => this.Graph.NodeContextRequested -= this.OnGraphContextRequested );

		KeyboardAccelerator escape = new() { Key = VirtualKey.Escape };
		TypedEventHandler<KeyboardAccelerator, KeyboardAcceleratorInvokedEventArgs> onEscape = ( _, args ) =>
		{
			if( !this.ViewModel.IsDetailsOpen ) {
				return;
			}
			args.Handled = true;
			this.ViewModel.CloseDetails();
		};
		escape.Invoked += onEscape;
		this._pageScope.Add( () => escape.Invoked -= onEscape );
		this.KeyboardAccelerators.Add( escape );
	}

	private void Leave()
	{
		if( this._left ) {
			return;
		}
		this._left = true;
		this.Loaded -= this.OnLoaded;
		this.Unloaded -= this.OnUnloaded;
		this.SetThemeSubscription( false );
		this._pageScope.Dispose();
		this.Graph.CancelPendingRenders();
		this.ViewModel.SaveNavigationState( this._selectedFolderNode?.LinkedData.FullPath );
		CtsHelper.CancelAndDispose( this._leaveCts );
		this.ViewModel.Dispose();
	}

	private void SetThemeSubscription( bool subscribe )
	{
		if( this._themeSubscribed == subscribe ) {
			return;
		}
		this._themeSubscribed = subscribe;
		if( subscribe ) {
			this._theme.ThemeChanged += this.OnThemeChanged;
		} else {
			this._theme.ThemeChanged -= this.OnThemeChanged;
		}
	}

	// ------------------------------------------------------------------ tree & entry loading

	private void OnLoaded( object sender, RoutedEventArgs e )
	{
		this.Loaded -= this.OnLoaded;
		this.SetThemeSubscription( true );
		bool restoreGraph = this._fileManagerState.GetGraphState().PendingGraphRoots is null && this.ViewModel.SelectedRootIds.Count > 0;
		this.ViewModel.PendingLoad = this.LoadTreeAfterLayoutAsync( restoreGraph );
	}

	private async Task LoadTreeAfterLayoutAsync( bool restoreGraphAfterTree )
	{
		Task graphTask = Task.CompletedTask;
		try {
			this.ViewModel.IsTreeLoading = true;
			if( !await CtsHelper.DelayAsync( this._fileManagerState.Tree is null ? 30 : 16, this._leaveCts.Token ) || this._left ) {
				return;
			}
			graphTask = this.StartInitialGraphTask( restoreGraphAfterTree );
			await this.LoadTreeAsync();
		} catch( Exception ex ) when( ex is OperationCanceledException or ObjectDisposedException ) {
		} catch( Exception ex ) {
			HackLogger.Warn( LogCategory, $"Loading dependency graph tree failed: {ex.Message}", ex );
		} finally {
			if( !this._left ) {
				this.ViewModel.IsTreeLoading = false;
			}
		}
		await graphTask;
	}

	private Task StartInitialGraphTask( bool restoreGraph )
	{
		if( this._fileManagerState.GetGraphState().TakePendingGraphRoots() is { Count: > 0 } pendingRoots ) {
			this.ViewModel.SetRoots( pendingRoots );
			return this.ViewModel.PendingLoad ?? Task.CompletedTask;
		}
		return restoreGraph ? this.ViewModel.RestoreGraphViewAsync() : Task.CompletedTask;
	}

	private async Task LoadTreeAsync()
	{
		CancellationToken token = this._leaveCts.Token;
		if( this.IsAborted( token ) || await this.ViewModel.LoadDirectoryTreeAsync() is not { } root || this.IsAborted( token ) ) {
			return;
		}

		TreePlanNode? plan = await Task.Run( () =>
			token.IsCancellationRequested ? null : TreeRules.TryBuildPlan( root, token: token ) );
		if( plan is null || this.IsAborted( token ) ) {
			return;
		}
		await DirectoryTreeBuilder.BuildSlicedAsync( this.FolderTree, plan, sliceBudgetMs: 4, token );
		if( !await this.YieldIfTreeReadyAsync( token ) ) {
			return;
		}

		TreeViewNode first = this.FolderTree.RootNodes[ 0 ];
		first.LinkedData.IsExpanded = true;
		if( !await this.YieldIfTreeReadyAsync( token ) ) {
			return;
		}

		if( this._selectedFolderNode is not null || this.FolderTree.SelectedNode is not null ) {
			_ = this.ApplyPendingGraphRootsIfAny();
			return;
		}

		string? path = this.ViewModel.SavedFolderPath ?? this._fileManagerState.SelectedPath;
		TreeViewNode target = ( path is null ? null : this.FolderTree.FindTreeNode( path )?.Node ) ?? first;
		this.SyncFolderSelection( target );
		this.FolderTree.SelectedNode = target;
		target.LinkedData.EnsureVisible( this.FolderTree );

		if( !await this.YieldIfActiveAsync( token ) || !ReferenceEquals( this._selectedFolderNode, target ) ) {
			return;
		}
		await this.ViewModel.LoadEntriesAsync( target.LinkedData.DirectoryId );
		if( !await this.YieldIfActiveAsync( token ) || !ReferenceEquals( this._selectedFolderNode, target ) ) {
			return;
		}

		if( !this.ApplyPendingGraphRootsIfAny() && this.ViewModel.SelectedRootIds is { Count: > 0 } keptRoots ) {
			this.SelectEntriesQuietly( keptRoots );
		}
	}

	private bool ApplyPendingGraphRootsIfAny()
	{
		if( this._left || this._fileManagerState.GetGraphState().TakePendingGraphRoots() is not { Count: > 0 } roots ) {
			return false;
		}
		this.SelectEntriesQuietly( roots );
		this.ViewModel.SetRoots( roots );
		return true;
	}

	private bool IsAborted( CancellationToken token )
	{
		return this._left || token.IsCancellationRequested;
	}

	private async Task<bool> YieldIfActiveAsync( CancellationToken token )
	{
		if( this.IsAborted( token ) ) {
			return false;
		}
		return await UiDispatcher.TryYieldSliceAsync( token ) && !this.IsAborted( token );
	}

	private async Task<bool> YieldIfTreeReadyAsync( CancellationToken token )
	{
		return this.FolderTree.RootNodes.Count > 0 && await this.YieldIfActiveAsync( token ) && this.FolderTree.RootNodes.Count > 0;
	}

	// ------------------------------------------------------------------ selection & details

	private void SyncSelectAllState()
	{
		this.SelectAll.IsChecked = this.ViewModel.Entries.Count > 0 && this.EntryList.SelectedItems.Count == this.ViewModel.Entries.Count;
	}

	private void SetEntrySelectionQuietly( IEnumerable<object> items, object? scrollTo = null )
	{
		UiGuards.RunSuppressed( ref this._quietSelection, () => {
			this.EntryList.SelectedItems.Clear();
			foreach( object item in items ) {
				this.EntryList.SelectedItems.Add( item );
			}
			this.SyncSelectAllState();
			if( scrollTo is not null ) {
				this.EntryList.ScrollIntoView( scrollTo );
			}
		} );
	}

	private void SelectEntriesQuietly( IReadOnlyList<int> ids )
	{
		HashSet<int> wanted = [ .. ids ];
		List<GraphEntryItem> matches = [ .. this.ViewModel.Entries.Where( item => wanted.Contains( item.Id ) ) ];
		this.SetEntrySelectionQuietly( matches, scrollTo: matches.FirstOrDefault() );
	}

	private void SetAllSelected( bool selected )
	{
		if( this._quietSelection ) {
			return;
		}
		this.SetEntrySelectionQuietly( selected ? this.EntryList.Items : [] );
		this.OnEntrySelectionChanged();
	}

	private void OnEntrySelectionChanged()
	{
		if( this._quietSelection ) {
			return;
		}
		List<int> ids = [ .. this.EntryList.SelectedItems.ExtractSelected<GraphEntryItem>().Select( static e => e.Id ) ];
		UiGuards.RunSuppressed(
			ref this._quietSelection,
			() => this.SelectAll.IsChecked = ids.Count > 0 && ids.Count == this.ViewModel.Entries.Count );
		this.ViewModel.SetRoots( ids, debounce: true );
	}

	private void OnSelectEntryInListRequested( GraphEntryItem listed )
	{
		this.SetEntrySelectionQuietly( [ listed ], scrollTo: listed );
	}

	private void OnGraphNodeSelected( GraphNode? node )
	{
		this.ViewModel.UpdateStatus( node );
		_ = this.ShowDetailsSafeAsync( node );
	}

	private void OnGraphArranged( GraphLayoutResult arranged, GraphTheme theme )
	{
		if( this._left ) {
			return;
		}
		this.Graph.Show( arranged, theme );
		if( !this.TryReselectOpenDetailNode() ) {
			this.ViewModel.CloseDetails();
		}
		this.ViewModel.UpdateStatus( this.Graph.SelectedNode );
	}

	private bool TryReselectOpenDetailNode()
	{
		if( this.ViewModel.DetailNode is not { } open || !this.Graph.SelectNode( open.Id ) ) {
			return false;
		}
		this.ViewModel.InfoHeaderBrush.Color = this.Graph.HeaderColor( open );
		this.Graph.EnsureVisible( open.Id, DetailPanelSpace );
		return true;
	}

	private async Task ShowDetailsSafeAsync( GraphNode? node )
	{
		try {
			if( this._left ) {
				return;
			}
			if( node is null ) {
				this.ViewModel.CloseDetails();
				return;
			}
			if( this.DetailTabs is { SelectedTabItem: null } tabs ) {
				_ = tabs.SelectTabByIndex( ( int )this._selectedDetailTab );
				this.ViewModel.SetSelectedDetailTab( ResolveDetailTab( name: tabs.SelectedTabName ), reloadIfOpen: false );
			}
			Task detailsTask = this.ViewModel.ShowDetailsAsync( node, this.Graph.HeaderColor( node ) );
			this.Graph.EnsureVisible( node.Id, DetailPanelSpace );
			await detailsTask;
		} catch( OperationCanceledException ) {
		} catch( Exception ex ) {
			HackLogger.Warn( LogCategory, $"Showing node details failed: {ex.Message}", ex );
		}
	}

	private void DetailTabs_Loaded( object sender, RoutedEventArgs e )
	{
		_ = this.DetailTabs?.SelectTabByIndex( ( int )this._selectedDetailTab );
	}

	private void DetailTabs_SelectionChanged( string? tabName, bool _ )
	{
		if( tabName is null || this.DetailTabs is not { IsLoaded: true } ) {
			return;
		}
		GraphDetailTab tab = ResolveDetailTab( name: tabName );
		this._selectedDetailTab = tab;
		this.ViewModel.SetSelectedDetailTab( tab );
	}

	// ------------------------------------------------------------------ theme & context menu

	private async void OnThemeChanged()
	{
		try {
			if( this._left ) {
				return;
			}
			this.GraphFoldersCard.SyncThemeLayout();

			GraphTheme theme = this._theme.GraphTheme;
			GraphTheme prev = this.Graph.Theme;
			long expectedGen = this.ViewModel.BeginThemeUpdate( theme );
			GraphThemeTransition transition = GraphViewRules.EvaluateThemeTransition(
				prev, theme, this.ViewModel.ShownGraph.Nodes.Count, this.Graph.Layout.Nodes.Count );

			switch( transition.Kind ) {
				case GraphThemeTransitionKind.ApplyThemeOnly:
				this.Graph.Theme = theme;
				if( this.ViewModel.DetailNode is { } shown ) {
					this.ViewModel.InfoHeaderBrush.Color = this.Graph.HeaderColor( shown );
				}
				break;
				case GraphThemeTransitionKind.RecolorSync:
				ApplyThemeLayout( this.Graph.Layout, theme );
				break;
				case GraphThemeTransitionKind.ArrangeAsync: {
					GraphLayoutResult? arranged = await this.ViewModel.ArrangeForThemeAsync( prev, theme, this.Graph.Layout );
					if( GraphViewRules.CanCommitThemeArrangement(
						this._left, isCancelled: false, arranged, theme,
						this._theme.GraphTheme, expectedGen, this.ViewModel.CurrentThemeGeneration ) ) {
						ApplyThemeLayout( arranged!, theme );
					}
					break;
				}
			}
		} catch( Exception ex ) {
			HackLogger.Warn( LogCategory, $"Refreshing graph theme failed: {ex.Message}", ex );
		}

		void ApplyThemeLayout( GraphLayoutResult layout, GraphTheme nextTheme )
		{
			this.Graph.Show( layout, nextTheme );
			_ = this.TryReselectOpenDetailNode();
		}
	}

	private void OnGraphContextRequested( GraphNode? node, Point at )
	{
		if( this._left || this.ViewModel.ShownGraph.Nodes.Count == 0 ) {
			return;
		}
		List<int> selected = [ .. this.Graph.SelectedIds ];
		MenuFlyout menu = new();

		if( node is not null ) {
			AddItem( $"Show only paths to {node.Name}", "\uE8AD", () => _ = this.ViewModel.ShowPathsTo( [ node.Id ] ) );
		}

		if( selected.Count > 1 || ( selected.Count == 1 && selected[ 0 ] != node?.Id ) ) {
			string label = selected.Count == 1
				? "Show only paths to the selected file"
				: $"Show only paths to the {selected.Count} selected files";
			AddItem( label, "\uE8AD", () => _ = this.ViewModel.ShowPathsTo( selected ) );
		}

		if( this.ViewModel.IsPathFocused ) {
			AddItem( "Show the whole graph", "\uE9A6", () => this.ViewModel.ShowFullGraphCommand.Execute( null ) );
		}

		if( node is not null ) {
			if( menu.Items.Count > 0 ) {
				menu.Items.Add( new MenuFlyoutSeparator() );
			}
			AddItem( "Show the graph around this file", "\uE8A7", () => this.ViewModel.FocusNode( node ) );
		}

		if( menu.Items.Count > 0 ) {
			menu.ShowAt( this.Graph, new FlyoutShowOptions { Position = at } );
		}

		void AddItem( string text, string glyph, Action onClick )
		{
			MenuFlyoutItem item = new() { Text = text, Icon = new FontIcon { Glyph = glyph } };
			item.Click += ( _, _ ) => onClick();
			menu.Items.Add( item );
		}
	}

	// ------------------------------------------------------------------ folder & pane event handlers

	private void OnFolderSelectionChanged( TreeView sender, TreeViewSelectionChangedEventArgs args )
	{
		TreeViewNode? node = args.AddedItems.FirstOrDefault() switch
		{
			TreeViewNode tvn => tvn,
			TreeData data => data.Node,
			_ => null,
		};
		if( node is not null && !ReferenceEquals( node, this._selectedFolderNode ) ) {
			_ = this.SelectFolderAndLoadAsync( node, ensureVisible: false, syncTreeSelection: false, debounce: true );
		}
	}

	private void FolderBreadcrumb_ItemClicked( BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args )
	{
		if( args.Item is TreeData { Node: { } node } && !ReferenceEquals( node, this._selectedFolderNode ) ) {
			_ = this.SelectFolderAndLoadAsync( node, ensureVisible: true, syncTreeSelection: true, debounce: false );
		}
	}

	private Task SelectFolderAndLoadAsync( TreeViewNode node, bool ensureVisible, bool syncTreeSelection, bool debounce )
	{
		this.SyncFolderSelection( node );
		if( syncTreeSelection ) {
			this.FolderTree.SelectedNode = node;
		}
		if( ensureVisible ) {
			node.LinkedData.EnsureVisible( this.FolderTree );
		}
		return this.ViewModel.PendingLoad = this.ViewModel.LoadEntriesAsync( node.LinkedData.DirectoryId, debounce );
	}

	private void SyncFolderSelection( TreeViewNode? node )
	{
		this._selectedFolderNode = node;
		this.GraphFoldersCard.SyncSelection( node );
	}

	private void DirectionChip_Click( object sender, RoutedEventArgs e )
	{
		if( sender is FrameworkElement { Tag: string tag } && Enum.TryParse( tag, out GraphDirection direction ) ) {
			this.ViewModel.Direction = direction;
		}
		this.DirectionChildrenChip.IsChecked = this.ViewModel.IsChildrenDirection;
		this.DirectionParentsChip.IsChecked = this.ViewModel.IsParentsDirection;
		this.DirectionBothChip.IsChecked = this.ViewModel.IsBothDirection;
	}

	private void ApplyGraphPaneLayout()
	{
		GraphWorkspaceLayoutSettings layout = this._configStore.GlobalData.WorkspaceLayout.GetGraphLayout();
		ApplyPane( this.GraphFoldersCard, this.GraphFoldersSplitter, this.GraphFoldersCol, this.ToggleFoldersPaneBtn.IsChecked == true, layout.GraphFoldersWidth );
		ApplyPane( this.GraphFilesCard, this.GraphFilesSplitter, this.GraphFilesCol, this.ToggleFilesPaneBtn.IsChecked == true, layout.GraphFilesWidth );
	}

	private static void ApplyPane(
		FrameworkElement card,
		PaneSplitter splitter,
		ColumnDefinition col,
		bool visible,
		double savedWidth )
	{
		Visibility visibility = visible.ToVisibility();
		card.Visibility = visibility;
		splitter.Visibility = visibility;
		col.Width = visible ? new GridLength( Math.Clamp( savedWidth, MinPaneWidth, MaxPaneWidth ) ) : new GridLength( 0 );
	}

	private void ToggleSidePanes_Click( object sender, RoutedEventArgs e )
	{
		GraphWorkspaceLayoutSettings layout = this._configStore.GlobalData.WorkspaceLayout.GetGraphLayout();
		layout.ShowGraphFoldersPane = this.ToggleFoldersPaneBtn.IsChecked == true;
		layout.ShowGraphFilesPane = this.ToggleFilesPaneBtn.IsChecked == true;
		this.ApplyGraphPaneLayout();
		this._configStore.SaveSafe();
	}

	private void GraphFoldersSplitter_DragDelta( double delta )
	{
		ApplyPaneWidth( this.GraphFoldersCol, delta, w => this._configStore.GlobalData.WorkspaceLayout.GetGraphLayout().GraphFoldersWidth = w );
	}

	private void GraphFilesSplitter_DragDelta( double delta )
	{
		ApplyPaneWidth( this.GraphFilesCol, delta, w => this._configStore.GlobalData.WorkspaceLayout.GetGraphLayout().GraphFilesWidth = w );
	}

	private static void ApplyPaneWidth( ColumnDefinition col, double delta, Action<double> saveWidth )
	{
		double next = Math.Clamp( col.Width.Value + delta, MinPaneWidth, MaxPaneWidth );
		col.Width = new GridLength( next );
		saveWidth( next );
	}

	private void GraphSplitter_DragCompleted()
	{
		this._configStore.SaveSafe();
	}

	private static GraphDetailTab ResolveDetailTab( string? header = null, string? name = null )
	{
		int index = header is not null
			? Array.IndexOf( s_detailTabHeaders, header )
			: name is not null ? Array.IndexOf( EntryDetailStore.TabNames, name ) : -1;
		return index >= 0 ? ( GraphDetailTab )index : GraphDetailTab.History;
	}
}