using System;

using HackPDM.Infrastructure;
using HackPDM.Presentation.Contracts;
using HackPDM.Themes;
using HackPDM.UI.Kernel.Contracts;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;

namespace HackPDM.Controls;

/// <summary>Full edition folder tree decorator providing <see cref="TreeBranchGuides"/> and a branch-lines toggle button.</summary>
public sealed class BranchGuidesFolderTreeDecorator( FullThemeService theme, IUiConfigStore configStore ) : IFolderTreeDecorator
{
	private readonly FullThemeService _theme = theme;
	private readonly IUiConfigStore _configStore = configStore;

	public UIElement? CreateHeaderToggle( TreeView tree, Func<TreeViewNode?> getSelectedNode )
	{
		ToggleButton toggle = new()
		{
			Name = "BranchLinesToggle",
			IsChecked = _theme.ShowTreeBranchLines,
			Content = new FontIcon { Glyph = "\uE8FD", FontSize = 14 },
		};
		if( Application.Current?.Resources?.TryGetValue( "PaneIconToggleButtonStyle", out object? styleObj ) == true
			&& styleObj is Style style )
		{
			toggle.Style = style;
		}
		ToolTipService.SetToolTip( toggle, "Show or hide branching guide lines" );

		void OnClick( object sender, RoutedEventArgs e )
		{
			bool show = toggle.IsChecked == true;
			bool changed = _theme.ShowTreeBranchLines != show;
			_theme.SetShowTreeBranchLines( show );
			_configStore.SaveSafe();
			if( !changed )
				TreeBranchGuides.RefreshTree( tree, showLines: show, selectedNode: getSelectedNode(), updateSelection: true );
		}

		void OnBranchLinesChanged()
		{
			bool show = _theme.ShowTreeBranchLines;
			if( toggle.IsChecked != show )
				toggle.IsChecked = show;
			TreeBranchGuides.RefreshTree( tree, showLines: show, selectedNode: getSelectedNode(), updateSelection: true );
		}

		toggle.Click += OnClick;
		toggle.Loaded += ( _, _ ) =>
		{
			_theme.BranchLinesChanged -= OnBranchLinesChanged;
			_theme.BranchLinesChanged += OnBranchLinesChanged;
			bool show = _theme.ShowTreeBranchLines;
			if( toggle.IsChecked != show )
				toggle.IsChecked = show;
			TreeBranchGuides.RefreshTree( tree, showLines: show, selectedNode: getSelectedNode(), updateSelection: true );
		};
		toggle.Unloaded += ( _, _ ) => _theme.BranchLinesChanged -= OnBranchLinesChanged;

		return toggle;
	}

	public UIElement? CreateItemLeadingElement( TreeData nodeData )
	{
		TreeBranchGuides guides = new();
		guides.SetBinding(
			TreeBranchGuides.NodeDataProperty,
			new Binding { Source = nodeData, Mode = BindingMode.OneWay } );
		return guides;
	}

	public void OnSelectionChanged( TreeView tree, TreeViewNode? selectedNode )
		=> TreeBranchGuides.RefreshTree(
			tree,
			showLines: _theme.ShowTreeBranchLines,
			selectedNode: selectedNode,
			updateSelection: true );

	public void OnBranchStructureChanged( TreeView tree, TreeViewNode? selectedNode )
		=> TreeBranchGuides.RefreshTree(
			tree,
			showLines: _theme.ShowTreeBranchLines,
			selectedNode: selectedNode,
			updateSelection: true );

	public void OnThemeOrLayoutChanged( TreeView tree, TreeViewNode? selectedNode, bool refreshBrushes = true )
		=> TreeBranchGuides.RefreshTree(
			tree,
			showLines: _theme.ShowTreeBranchLines,
			selectedNode: selectedNode,
			updateSelection: true,
			refreshBrushes: refreshBrushes );
}
