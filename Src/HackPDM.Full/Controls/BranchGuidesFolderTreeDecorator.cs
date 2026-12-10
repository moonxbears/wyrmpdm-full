using System;

using HackPDM.Infrastructure;
using HackPDM.Presentation.Contracts;
using HackPDM.Themes;
using HackPDM.UI.Contracts;
using HackPDM.UI.Kernel.Hosting;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

using TreeView = Microsoft.UI.Xaml.Controls.TreeView;

namespace HackPDM.Controls;

/// <summary>
/// Full edition multi-registered folder tree node adorner rendering <see cref="TreeBranchGuides"/>
/// and keeping all attached trees synchronized with <see cref="FullThemeService.BranchLinesChanged"/>.
/// </summary>
public sealed class BranchGuidesFolderTreeDecorator : IFolderTreeNodeAdorner, IDisposable
{
	public const string BuiltInAdornerId = "full.tree.branchGuides";

	private readonly FullThemeService _theme;
	private bool _disposed;

	public BranchGuidesFolderTreeDecorator( FullThemeService theme )
	{
		ArgumentNullException.ThrowIfNull( theme );
		this._theme = theme;
		this._theme.BranchLinesChanged += this.OnBranchLinesChanged;
	}

	public string AdornerId => BuiltInAdornerId;
	public int Priority => 10;

	public UIElement? CreateLeadingElement( IFolderTreeNodeInfo nodeInfo )
	{
		ArgumentNullException.ThrowIfNull( nodeInfo );
		return new TreeBranchGuides { NodeData = nodeInfo };
	}

	public void OnSelectionChanged( TreeView tree, TreeViewNode? selectedNode )
	{
		TreeBranchGuides.RefreshTree(
			tree,
			showLines: this._theme.ShowTreeBranchLines,
			selectedNode: selectedNode,
			updateSelection: true );
	}

	public void OnBranchStructureChanged( TreeView tree, TreeViewNode? selectedNode )
	{
		TreeBranchGuides.RefreshTree(
			tree,
			showLines: this._theme.ShowTreeBranchLines,
			selectedNode: selectedNode,
			updateSelection: true );
	}

	public void OnThemeOrLayoutChanged( TreeView tree, TreeViewNode? selectedNode, bool refreshBrushes = true )
	{
		TreeBranchGuides.RefreshTree(
			tree,
			showLines: this._theme.ShowTreeBranchLines,
			selectedNode: selectedNode,
			updateSelection: true,
			refreshBrushes: refreshBrushes );
	}

	public void Dispose()
	{
		if( this._disposed ) {
			return;
		}
		this._disposed = true;
		this._theme.BranchLinesChanged -= this.OnBranchLinesChanged;
	}

	private void OnBranchLinesChanged()
	{
		UiDispatcher.RunOrPost( () => TreeBranchGuides.RefreshAllTrees( this._theme.ShowTreeBranchLines ) );
	}
}

/// <summary>
/// Component factory rendering the folder-tree header branch-guides toggle inside
/// <see cref="UiSlotKeys.FolderTreeHeaderActions"/> with clean <see cref="UiSubscriptionScope"/> teardown.
/// </summary>
internal sealed class BranchLinesToggleComponentFactory : IComponentFactory<FolderSelectionContext>
{
	public const string ComponentFactoryKey = "full.tree.branchGuidesToggle";

	private readonly FullThemeService _theme;
	private readonly IUiConfigStore _configStore;

	public BranchLinesToggleComponentFactory( FullThemeService theme, IUiConfigStore configStore )
	{
		ArgumentNullException.ThrowIfNull( theme );
		ArgumentNullException.ThrowIfNull( configStore );
		this._theme = theme;
		this._configStore = configStore;
	}

	public string FactoryKey => ComponentFactoryKey;

	public UIElement CreateElement( FolderSelectionContext context )
	{
		ToggleButton toggle = new()
		{
			Name = "BranchLinesToggle",
			IsChecked = this._theme.ShowTreeBranchLines,
			Content = new FontIcon { Glyph = "\uE8FD", FontSize = 14 },
		};
		if( Application.Current?.Resources?.TryGetValue( "PaneIconToggleButtonStyle", out object? styleObj ) == true
			&& styleObj is Style style ) {
			toggle.Style = style;
		}
		ToolTipService.SetToolTip( toggle, "Show or hide branching guide lines" );

		UiSubscriptionScope scope = new();

		void SyncToggleState()
		{
			bool show = this._theme.ShowTreeBranchLines;
			if( toggle.IsChecked != show ) {
				toggle.IsChecked = show;
			}
		}

		RoutedEventHandler onClick = ( _, _ ) =>
		{
			bool show = toggle.IsChecked == true;
			bool changed = this._theme.ShowTreeBranchLines != show;
			this._theme.SetShowTreeBranchLines( show );
			this._configStore.SaveSafe();
			if( !changed ) {
				TreeBranchGuides.RefreshAllTrees( show );
			}
		};

		Action onBranchLinesChanged = () => UiDispatcher.RunOrPost( SyncToggleState );

		RoutedEventHandler onLoaded = ( _, _ ) =>
		{
			scope.Clear();
			toggle.Click += onClick;
			scope.Add( () => toggle.Click -= onClick );
			this._theme.BranchLinesChanged += onBranchLinesChanged;
			scope.Add( () => this._theme.BranchLinesChanged -= onBranchLinesChanged );
			SyncToggleState();
			TreeBranchGuides.RefreshAllTrees( this._theme.ShowTreeBranchLines );
		};

		RoutedEventHandler onUnloaded = ( _, _ ) => scope.Clear();

		toggle.Loaded += onLoaded;
		toggle.Unloaded += onUnloaded;
		return toggle;
	}
}