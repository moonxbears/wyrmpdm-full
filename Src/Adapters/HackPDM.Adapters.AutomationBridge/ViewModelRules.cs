using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>
/// Pure-C# view-model discovery rules: caches <c>ViewModel</c> property metadata and prunes heavy
/// virtualizing/leaf control subtrees so view-model automation discovery stays fast.
/// </summary>
public static class ViewModelRules
{
	private static readonly ConcurrentDictionary<Type, PropertyInfo?> s_viewModelProperties = new();

	private static readonly HashSet<string> s_skippedTypeNames = new( StringComparer.Ordinal )
	{
		"ItemsControl", "TabView", "NodeGraphView", "TextBlock", "RichTextBlock", "Image", "Shape",
		"ButtonBase", "TextBox", "PasswordBox", "NumberBox", "ToggleSwitch", "ProgressBar", "ProgressRing",
		"ScrollBar", "NavigationViewItemBase", "NavRailItem", "PaneSplitter", "FolderIcon", "TreeBranchGuides",
		"IconElement",
	};

	public static PropertyInfo? GetViewModelProperty( Type type )
	{
		return s_viewModelProperties.GetOrAdd( type, static t =>
			t.GetProperty( "ViewModel", BindingFlags.Public | BindingFlags.Instance ) is { } prop
			&& prop.GetIndexParameters().Length == 0
			&& typeof( INotifyPropertyChanged ).IsAssignableFrom( prop.PropertyType )
				? prop
				: null );
	}

	public static bool ShouldSkipSubtreeByTypeHierarchy( Type type )
	{
		for( Type? cur = type; cur is not null && cur != typeof( object ); cur = cur.BaseType ) {
			if( s_skippedTypeNames.Contains( cur.Name ) )
				return true;
		}
		return false;
	}
}