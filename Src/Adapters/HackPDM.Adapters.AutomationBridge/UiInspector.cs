using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;

using HackPDM.Core.Services;
using HackPDM.UI.Contracts;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
#if WINDOWS
using Microsoft.UI.Xaml.Documents;
#endif
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

using Windows.Foundation;
using Windows.Storage.Streams;

namespace HackPDM.Adapters.AutomationBridge;

internal sealed record UiQuery(
	int? WindowId = null,
	string? RootId = null,
	bool InteractiveOnly = true,
	bool IncludeHidden = false,
	bool IncludeText = true,
	int MaxDepth = 64,
	int MaxNodes = 1500,
	string? Name = null,
	string? Type = null,
	string? Text = null,
	string? AutomationId = null );

internal static class UiInspector
{
	internal const int MaxAllowedDepth = 128;
	internal const int MaxAllowedNodes = 20_000;
	internal const int PruneThreshold = 4096;
	internal const int MaxTrackedElements = 20_000;

	internal static readonly string[] SupportedActions =
		[ "invoke", "toggle", "set_text", "set_value", "select", "expand", "collapse", "focus", "scroll_into_view" ];

	private static readonly ConditionalWeakTable<DependencyObject, string> Ids = new();
	internal static readonly Dictionary<string, WeakReference<DependencyObject>> ById = [];
	private static readonly Queue<string> IdOrder = new();
	private static readonly Lock IdGate = new();
	private static readonly string[] LabelProperties = [ "Label", "Header", "PlaceholderText", "Title" ];
	private static AutomationWindows? s_windows;
	private static int _nextId;

	public static void AttachWindows( AutomationWindows? windows )
	{
		s_windows = windows;
	}

	public static string IdOf( DependencyObject element )
	{
		ArgumentNullException.ThrowIfNull( element );
		lock( IdGate ) {
			if( Ids.TryGetValue( element, out string? existing ) )
				return existing;
			if( ById.Count >= PruneThreshold )
				PruneDeadIdsLocked();
			while( ById.Count >= MaxTrackedElements && IdOrder.TryDequeue( out string? oldest ) ) {
				if( ById.Remove( oldest, out WeakReference<DependencyObject>? weak )
					&& weak.TryGetTarget( out DependencyObject? oldEl ) ) {
					Ids.Remove( oldEl );
				}
			}
			string id = $"e{++_nextId}";
			Ids.Add( element, id );
			ById[ id ] = new WeakReference<DependencyObject>( element );
			IdOrder.Enqueue( id );
			return id;
		}
	}

	private static void PruneDeadIdsLocked()
	{
		List<string>? dead = null;
		foreach( KeyValuePair<string, WeakReference<DependencyObject>> kv in ById ) {
			if( !kv.Value.TryGetTarget( out _ ) )
				( dead ??= [] ).Add( kv.Key );
		}
		if( dead is not null ) {
			foreach( string key in dead )
				ById.Remove( key );
		}
		if( IdOrder.Count > ById.Count * 2 + 64 ) {
			int count = IdOrder.Count;
			for( int i = 0; i < count; i++ ) {
				string id = IdOrder.Dequeue();
				if( ById.ContainsKey( id ) )
					IdOrder.Enqueue( id );
			}
		}
	}

	public static FrameworkElement Resolve( string id )
	{
		if( string.IsNullOrWhiteSpace( id ) )
			throw AutomationException.Invalid( "element id cannot be empty" );
		lock( IdGate ) {
			if( ById.TryGetValue( id, out WeakReference<DependencyObject>? weak ) ) {
				if( weak.TryGetTarget( out DependencyObject? el ) && el is FrameworkElement fe )
					return fe;
				ById.Remove( id );
			}
		}
		throw AutomationException.NotFound( $"element '{id}' is gone or unknown; take a new ui.snapshot or use ui.find" );
	}

	public static IEnumerable<(int WindowId, Window Window, UIElement Root)> Roots( int? windowId, AutomationWindows? windows = null )
	{
		AutomationWindows? tracked = windows ?? s_windows;
		if( tracked is null ) {
			yield break;
		}
		foreach( (int id, Window window) in tracked.All ) {
			if( windowId is not null && windowId != id ) {
				continue;
			}
			if( AutomationSafe.TryGet( () => window.Content as UIElement ) is { } root ) {
				yield return (id, window, root);
			}
		}
	}

	internal static IEnumerable<DependencyObject> ChildrenOf( DependencyObject parent )
	{
		int count = AutomationSafe.TryGet( () => VisualTreeHelper.GetChildrenCount( parent ) );
		for( int i = 0; i < count; i++ ) {
			if( AutomationSafe.TryGet( () => VisualTreeHelper.GetChild( parent, i ) ) is { } child )
				yield return child;
		}
	}

	internal static IEnumerable<FrameworkElement> Walk(
		DependencyObject root,
		Predicate<DependencyObject>? visit = null,
		Func<DependencyObject, IEnumerable<DependencyObject>>? childrenOf = null,
		int maxDepth = MaxAllowedDepth )
	{
		int clampedDepth = Math.Clamp( maxDepth, 0, MaxAllowedDepth );
		Stack<(DependencyObject Node, int Depth)> stack = new();
		stack.Push( (root, 0) );
		while( stack.Count > 0 ) {
			(DependencyObject current, int depth) = stack.Pop();
			if( depth > clampedDepth )
				continue;
			if( visit is not null && !visit( current ) )
				continue;
			if( current is FrameworkElement fe )
				yield return fe;
			if( depth >= clampedDepth )
				continue;
			foreach( DependencyObject child in ( childrenOf?.Invoke( current ) ?? ChildrenOf( current ) ).Reverse() )
				stack.Push( (child, depth + 1) );
		}
	}

	private static IEnumerable<(int WindowId, Window Window, UIElement WindowRoot, IEnumerable<UIElement> Subtrees)>
		TargetWindows( UiQuery query, AutomationWindows? windows )
	{
		foreach( (int windowId, Window window, UIElement root) in Roots( query.WindowId, windows ) ) {
			yield return (windowId, window, root, SubtreesOf( root, query.RootId ));
			if( query.RootId is not null ) {
				yield break;
			}
		}
	}

	private static IEnumerable<UIElement> SubtreesOf( UIElement windowRoot, string? rootId )
	{
		if( rootId is not null )
			return [ Resolve( rootId ) ];
		IReadOnlyList<Popup>? popups = AutomationSafe.TryGet(
			() => windowRoot.XamlRoot is { } xr ? VisualTreeHelper.GetOpenPopupsForXamlRoot( xr ) : null );
		return [ windowRoot, .. ( popups ?? [] ).Select( static p => p.Child ).OfType<UIElement>() ];
	}

	internal static UiQuery Clamp( UiQuery q )
	{
		return q with {
			MaxDepth = Math.Clamp( q.MaxDepth, 0, MaxAllowedDepth ),
			MaxNodes = Math.Clamp( q.MaxNodes, 1, MaxAllowedNodes ),
		};
	}

	private static bool CanVisitNode( DependencyObject node, UiQuery q, int depth, int budget )
		=> budget > 0
			&& depth <= q.MaxDepth
			&& ( q.IncludeHidden || node is not UIElement ui || AutomationSafe.TryGet( () => ui.Visibility == Visibility.Visible ) );

	private static bool IsCompositeControl( DependencyObject node )
		=> node is TextBox or PasswordBox or ComboBox or ButtonBase or ToggleSwitch or NumberBox or Slider or AutoSuggestBox;

	private static bool IsLandmark( FrameworkElement fe )
		=> fe is Page || ( AutomationSafe.TryGet( () => fe.Name ) is { Length: > 0 } && fe is Panel or Border or ContentControl or UserControl or ScrollViewer );

	private static bool ShouldIncludeInSnapshot( FrameworkElement fe, UiQuery q, IReadOnlyList<string> actions )
		=> !q.InteractiveOnly
			|| actions.Count > 0
			|| ( q.IncludeText && fe is TextBlock tb && AutomationSafe.TryGet( () => tb.Text.Length > 0 ) )
			|| IsLandmark( fe );

	public static JsonObject Snapshot(
		UiQuery query,
		bool nested,
		AutomationWindows? windows = null,
		IUiShellHost? shell = null )
	{
		UiQuery clamped = Clamp( query );
		JsonArray windowList = [];
		int budget = clamped.MaxNodes;
		foreach( (int windowId, Window window, UIElement root, IEnumerable<UIElement> subtrees) in TargetWindows( clamped, windows ) ) {
			JsonObject win = DescribeWindow( windowId, window, windows, shell );
			JsonArray list = [];
			foreach( UIElement r in subtrees ) {
				if( nested ) {
					if( Nest( r, root, clamped, 0, ref budget ) is { } node ) {
						list.Add( node );
					}
				} else {
					Flatten( r, root, clamped, 0, [], list, ref budget );
				}
			}
			win[ nested ? "tree" : "elements" ] = list;
			windowList.Add( win );
		}
		return new JsonObject { [ "windows" ] = windowList, [ "truncated" ] = budget <= 0 };
	}

	public static List<FrameworkElement> Find( UiQuery query, int max = 50, AutomationWindows? windows = null )
	{
		UiQuery clamped = Clamp( query );
		int clampedMax = Math.Clamp( max, 1, MaxAllowedNodes );
		Predicate<DependencyObject>? visit = clamped.IncludeHidden
			? null
			: static n => n is not UIElement ui || AutomationSafe.TryGet( () => ui.Visibility == Visibility.Visible );
		List<FrameworkElement> found = [];
		foreach( (int _, Window _, UIElement _, IEnumerable<UIElement> subtrees) in TargetWindows( clamped, windows ) ) {
			foreach( FrameworkElement fe in subtrees.SelectMany( r => Walk( r, visit, maxDepth: clamped.MaxDepth ) ) ) {
				if( !Matches( fe, clamped ) ) {
					continue;
				}
				found.Add( fe );
				if( found.Count >= clampedMax ) {
					return found;
				}
			}
		}
		return found;
	}

	private static bool Matches( FrameworkElement fe, UiQuery q )
		=> ( q.Name is null || string.Equals( AutomationSafe.TryGet( () => fe.Name ), q.Name, StringComparison.OrdinalIgnoreCase ) )
			&& ( q.AutomationId is null
				|| string.Equals( AutomationSafe.TryGet( () => AutomationProperties.GetAutomationId( fe ) ), q.AutomationId, StringComparison.OrdinalIgnoreCase ) )
			&& ( q.Type is null || TypeMatches( fe.GetType(), q.Type ) )
			&& ( q.Text is null
				|| ( LabelOf( fe )?.Contains( q.Text, StringComparison.OrdinalIgnoreCase ) ?? false )
				|| ( TextOf( fe )?.Contains( q.Text, StringComparison.OrdinalIgnoreCase ) ?? false ) )
			&& ( !q.InteractiveOnly || ActionsOf( fe ).Count > 0 );

	private static bool TypeMatches( Type actual, string wanted )
	{
		for( Type? t = actual; t is not null && t != typeof( object ); t = t.BaseType ) {
			if( string.Equals( t.Name, wanted, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( t.FullName, wanted, StringComparison.OrdinalIgnoreCase ) )
				return true;
		}
		return false;
	}

	private static void Flatten(
		DependencyObject node,
		UIElement windowRoot,
		UiQuery q,
		int depth,
		List<string> path,
		JsonArray output,
		ref int budget )
	{
		if( !CanVisitNode( node, q, depth, budget ) )
			return;

		bool pushed = false;
		if( node is FrameworkElement fe ) {
			IReadOnlyList<string> actions = ActionsOf( fe );
			if( ShouldIncludeInSnapshot( fe, q, actions ) ) {
				JsonObject json = Describe( fe, windowRoot, actions );
				json[ "depth" ] = depth;
				if( path.Count > 0 )
					json[ "path" ] = string.Join( " > ", path );
				output.Add( json );
				budget--;
			}
			if( IsLandmark( fe ) && AutomationSafe.TryGet( () => fe.Name ) is { Length: > 0 } landmark ) {
				path.Add( landmark );
				pushed = true;
			}
		}

		if( !IsCompositeControl( node ) ) {
			foreach( DependencyObject child in ChildrenOf( node ) )
				Flatten( child, windowRoot, q, depth + 1, path, output, ref budget );
		}
		if( pushed )
			path.RemoveAt( path.Count - 1 );
	}

	private static JsonObject? Nest( DependencyObject node, UIElement windowRoot, UiQuery q, int depth, ref int budget )
	{
		if( !CanVisitNode( node, q, depth, budget ) )
			return null;

		JsonArray children = [];
		if( !IsCompositeControl( node ) ) {
			foreach( DependencyObject child in ChildrenOf( node ) ) {
				if( Nest( child, windowRoot, q, depth + 1, ref budget ) is { } c )
					children.Add( c );
			}
		}

		IReadOnlyList<string>? actions = node is FrameworkElement fe ? ActionsOf( fe ) : null;
		if( node is not FrameworkElement element || !ShouldIncludeInSnapshot( element, q, actions! ) ) {
			return children.Count switch {
				0 => null,
				1 => children[ 0 ]!.DeepClone() as JsonObject,
				_ => new JsonObject { [ "type" ] = node.GetType().Name, [ "children" ] = children },
			};
		}

		budget--;
		JsonObject json = Describe( element, windowRoot, actions );
		if( children.Count > 0 )
			json[ "children" ] = children;
		return json;
	}

	public static JsonObject DescribeWindow(
		int id,
		Window window,
		AutomationWindows? windows = null,
		IUiShellHost? shell = null )
	{
		AutomationWindows? tracked = windows ?? s_windows;
		JsonObject json = new()
		{
			[ "windowId" ] = id,
			[ "title" ] = AutomationSafe.TryGet( () => window.Title ),
			[ "isMain" ] = tracked is not null && ReferenceEquals( window, tracked.MainWindow ),
			[ "content" ] = DescribeWindowContent( window, shell ),
		};
		if( AutomationSafe.TryGet( () => window.AppWindow?.Size ) is { } size ) {
			json[ "size" ] = new JsonObject { [ "width" ] = size.Width, [ "height" ] = size.Height };
		}
		return json;
	}

	private static string? DescribeWindowContent( Window window, IUiShellHost? shell )
	{
		if( shell is not null
			&& ReferenceEquals( window, AutomationSafe.TryGet( () => shell.MainWindow ) )
			&& shell.CurrentPageType is { } activePageType ) {
			return activePageType.Name;
		}
		object? content = AutomationSafe.TryGet( () => window.Content );
		if( content is Frame outer ) {
			return AutomationSafe.TryGet( () => outer.Content?.GetType().Name ) ?? outer.GetType().Name;
		}
		return content?.GetType().Name;
	}

	public static JsonObject Describe( FrameworkElement fe, UIElement? windowRoot = null, IReadOnlyList<string>? actions = null )
	{
		actions ??= ActionsOf( fe );
		JsonObject json = new() { [ "id" ] = IdOf( fe ), [ "type" ] = fe.GetType().Name };
		SetIfNotEmpty( json, "name", AutomationSafe.TryGet( () => fe.Name ) );
		SetIfNotEmpty( json, "automationId", AutomationSafe.TryGet( () => AutomationProperties.GetAutomationId( fe ) ) );
		SetIfNotEmpty( json, "label", LabelOf( fe ), maxLength: 300 );
		if( TextOf( fe ) is { } text )
			json[ "value" ] = Truncate( text, 2000 );
		if( fe is ToggleButton tb )
			json[ "checked" ] = AutomationSafe.TryGet( () => tb.IsChecked );
		if( fe is ToggleSwitch ts )
			json[ "isOn" ] = AutomationSafe.TryGet( () => ts.IsOn );
		if( fe is Selector selector ) {
			json[ "selectedIndex" ] = AutomationSafe.TryGet( () => selector.SelectedIndex );
			json[ "itemCount" ] = AutomationSafe.TryGet( () => selector.Items.Count );
		}
		if( fe is ListViewBase lv )
			json[ "selectedCount" ] = AutomationSafe.TryGet( () => lv.SelectedItems.Count );
		if( fe is Expander ex )
			json[ "expanded" ] = AutomationSafe.TryGet( () => ex.IsExpanded );
		if( fe is Control control )
			json[ "enabled" ] = AutomationSafe.TryGet( () => control.IsEnabled );
		if( actions.Count > 0 )
			json[ "actions" ] = AutomationValueSerializer.ToValueArray( actions );
		if( windowRoot is not null && BoundsOf( fe, windowRoot ) is { } r ) {
			json[ "bounds" ] = new JsonObject {
				[ "x" ] = Math.Round( r.X ),
				[ "y" ] = Math.Round( r.Y ),
				[ "w" ] = Math.Round( r.Width ),
				[ "h" ] = Math.Round( r.Height ),
			};
		}
		return json;
	}

	public static JsonObject DescribeWithAncestors( FrameworkElement fe )
	{
		JsonObject json = Describe( fe, AutomationSafe.TryGet( () => fe.XamlRoot?.Content ) );
		object? dataContext = AutomationSafe.TryGet( () => fe.DataContext );
		json[ "dataContext" ] = dataContext?.GetType().Name;
		json[ "dataItem" ] = dataContext is RowData row
			? AutomationValueSerializer.ToNode( row, AutomationValueSerializer.SnapshotLimits.Shallow )
			: null;
		JsonArray ancestors = [];
		for( DependencyObject? p = AutomationSafe.TryGet( () => VisualTreeHelper.GetParent( fe ) );
			p is not null && ancestors.Count < 40;
			p = AutomationSafe.TryGet( () => VisualTreeHelper.GetParent( p ) ) ) {
			if( p is FrameworkElement pf ) {
				string? pfName = AutomationSafe.TryGet( () => pf.Name );
				ancestors.Add( pfName is { Length: > 0 } n ? $"{pf.GetType().Name}#{n}" : pf.GetType().Name );
			}
		}
		json[ "ancestors" ] = ancestors;
		return json;
	}

	public static Rect? BoundsOf( FrameworkElement fe, UIElement windowRoot )
		=> AutomationSafe.TryGet( () => fe.ActualWidth <= 0 && fe.ActualHeight <= 0
			? ( Rect? )null
			: fe.TransformToVisual( windowRoot ).TransformBounds( new Rect( 0, 0, fe.ActualWidth, fe.ActualHeight ) ) );

	public static string? LabelOf( FrameworkElement fe )
	{
		if( AutomationSafe.TryGet( () => AutomationProperties.GetName( fe ) ) is { Length: > 0 } automationName )
			return automationName;
		if( fe is ContentControl { Content: { } content } && ContentText( content ) is { Length: > 0 } contentLabel )
			return contentLabel;
		foreach( string prop in LabelProperties ) {
			PropertyInfo? p = fe.GetType().GetProperty( prop, BindingFlags.Public | BindingFlags.Instance );
			if( p is not null && ( p.PropertyType == typeof( string ) || p.PropertyType == typeof( object ) )
				&& AutomationSafe.TryGet( () => p.GetValue( fe ) ) is { } v && ContentText( v ) is { Length: > 0 } text )
				return text;
		}
		return AutomationSafe.TryGet( () => ToolTipService.GetToolTip( fe ) ) is { } tip
			&& ContentText( tip ) is { Length: > 0 } tipText
			? tipText
			: null;
	}

	public static string? TextOf( FrameworkElement fe ) => fe switch {
		PasswordBox => "••••",
		TextBox t => AutomationSafe.TryGet( () => t.Text ),
		AutoSuggestBox a => AutomationSafe.TryGet( () => a.Text ),
		NumberBox n => AutomationSafe.TryGet( () => double.IsNaN( n.Value ) ? "" : n.Value.ToString( CultureInfo.InvariantCulture ) ),
		Slider s => AutomationSafe.TryGet( () => s.Value.ToString( CultureInfo.InvariantCulture ) ),
		TextBlock tb => AutomationSafe.TryGet( () => tb.Text ),
#if WINDOWS
		RichTextBlock rtb => AutomationSafe.TryGet( () => string.Concat(
			rtb.Blocks.OfType<Paragraph>().SelectMany( static p => p.Inlines.OfType<Run>() ).Select( static r => r.Text ) ) ),
#endif
		ComboBox cb => AutomationSafe.TryGet( () => cb.SelectedItem ) is { } item ? ItemText( item ) : null,
		ProgressBar pb => AutomationSafe.TryGet( () => pb.IsIndeterminate ? "indeterminate" : $"{pb.Value}/{pb.Maximum}" ),
		_ => null,
	};

	public static string ItemText( object? item ) => item switch {
		null => "",
		string s => s,
		ContentControl cc => AutomationSafe.TryGet( () => cc.Content ) is { } c ? ContentText( c ) ?? c.ToString() ?? "" : "",
		RowData row => row.Name ?? row.Text ?? row.ToString() ?? "",
		_ => item.ToString() ?? "",
	};

	public static IReadOnlyList<string> ActionsOf( FrameworkElement fe )
	{
		string[] actions = fe switch
		{
			ToggleButton => [ "toggle", "invoke" ],
			TreeViewItem => [ "invoke", "expand", "collapse" ],
			ButtonBase or ListViewItem or GridViewItem => [ "invoke" ],
			ToggleSwitch => [ "toggle" ],
			TextBox or AutoSuggestBox or PasswordBox => [ "set_text" ],
			NumberBox or Slider => [ "set_value" ],
			ComboBox => [ "select", "expand" ],
			Selector or TreeView => [ "select" ],
			Expander => [ "expand", "collapse" ],
			Control control when AutomationSafe.TryGet( () => control.IsTabStop ) => [ "focus" ],
			_ => [],
		};
		return actions.Length > 0 && fe is Control c && !AutomationSafe.TryGet( () => c.IsEnabled ) ? [ "disabled" ] : actions;
	}

	public static Task<(byte[] Bgra, int Width, int Height)> CapturePixelsAsync( UIElement element )
	{
		DispatcherQueue? dq = AutomationSafe.TryGet( () => element.DispatcherQueue );
		if( dq is { HasThreadAccess: false } )
			return RunOnDispatcherAsync( dq, () => CapturePixelsCoreAsync( element ) );
		return CapturePixelsCoreAsync( element );
	}

	private static async Task<(byte[] Bgra, int Width, int Height)> CapturePixelsCoreAsync( UIElement element )
	{
		await UiThread.YieldSliceAsync();
		RenderTargetBitmap bitmap = new();
		await bitmap.RenderAsync( element );
		await UiThread.YieldSliceAsync();
		IBuffer pixels = await bitmap.GetPixelsAsync();
		await UiThread.YieldSliceAsync();
		byte[] bgra = WindowsRuntimeBufferExtensions.ToArray( pixels );
		int width = bitmap.PixelWidth;
		int height = bitmap.PixelHeight;
		if( width <= 0 || height <= 0 || bgra.Length < ( long )width * height * 4 )
			throw AutomationException.Invalid( "captured element has empty bounds (0x0)" );
		return (bgra, width, height);
	}

	public static Task<JsonObject> PerformAsync( FrameworkElement fe, string action, JsonElement value )
	{
		DispatcherQueue? dq = AutomationSafe.TryGet( () => fe.DispatcherQueue );
		if( dq is { HasThreadAccess: false } )
			return RunOnDispatcherAsync( dq, () => PerformCoreAsync( fe, action, value, dq ) );
		return PerformCoreAsync( fe, action, value, dq );
	}

	private static async Task<JsonObject> PerformCoreAsync(
		FrameworkElement fe,
		string action,
		JsonElement value,
		DispatcherQueue? dq )
	{
		if( fe is Control { IsEnabled: false } )
			throw AutomationException.Invalid( $"element {IdOf( fe )} ({fe.GetType().Name}) is disabled" );

		string? note = action.ToLowerInvariant() switch
		{
			"invoke" or "click" => Invoke( fe ),
			"toggle" => Toggle( fe, value ),
			"set_text" => SetText( fe, AutomationArgs.ElementToString( value ) ?? "" ),
			"set_value" => SetValue( fe, value ),
			"select" => Select( fe, value ),
			"expand" or "collapse" => Expand( fe, action.Equals( "expand", StringComparison.OrdinalIgnoreCase ) ),
			"focus" => fe is Control control && control.Focus( FocusState.Programmatic ) ? "focused" : "could not focus",
			"scroll_into_view" => BringIntoView( fe ),
			_ => throw AutomationException.Invalid(
				$"unknown action '{action}'; supported: {string.Join( ", ", SupportedActions )}" ),
		};
		await Task.Yield();
		JsonObject described = dq is { HasThreadAccess: false }
			? await RunOnDispatcherAsync( dq, () => Task.FromResult( Describe( fe ) ) ).ConfigureAwait( false )
			: Describe( fe );
		return new JsonObject { [ "action" ] = action, [ "note" ] = note, [ "element" ] = described };
	}

	private static Task<T> RunOnDispatcherAsync<T>( DispatcherQueue queue, Func<Task<T>> work )
	{
		if( queue.HasThreadAccess )
			return work();

		TaskCompletionSource<T> tcs = new( TaskCreationOptions.RunContinuationsAsynchronously );
		if( !queue.TryEnqueue( async () => {
			try {
				tcs.TrySetResult( await work() );
			} catch( Exception ex ) {
				tcs.TrySetException( ex );
			}
		} ) ) {
			tcs.TrySetException( AutomationException.UiUnavailable( "the UI dispatcher did not accept the work item (shutting down?)" ) );
		}
		return tcs.Task;
	}

	private static AutomationPeer? GetPeer( FrameworkElement fe )
		=> AutomationSafe.TryGet( () =>
			FrameworkElementAutomationPeer.FromElement( fe ) ?? FrameworkElementAutomationPeer.CreatePeerForElement( fe ) );

	private static TPattern? GetPattern<TPattern>( FrameworkElement fe, PatternInterface kind ) where TPattern : class
		=> GetPeer( fe )?.GetPattern( kind ) as TPattern;

	private static string BringIntoView( FrameworkElement target )
	{
		target.StartBringIntoView();
		return "brought into view";
	}

	private static string Invoke( FrameworkElement fe )
	{
		AutomationPeer? peer = GetPeer( fe );
		if( peer?.GetPattern( PatternInterface.Invoke ) is IInvokeProvider invoker ) {
			invoker.Invoke();
			return "invoked via automation peer";
		}
		if( peer?.GetPattern( PatternInterface.Toggle ) is IToggleProvider toggler ) {
			toggler.Toggle();
			return "toggled via automation peer";
		}
		if( peer?.GetPattern( PatternInterface.SelectionItem ) is ISelectionItemProvider selItem ) {
			selItem.Select();
			return "selected via automation peer";
		}
		if( fe is ButtonBase button ) {
			if( button.Command is ICommand command ) {
				if( !command.CanExecute( button.CommandParameter ) ) {
					throw AutomationException.Invalid( $"{fe.GetType().Name} command cannot currently execute" );
				}
				command.Execute( button.CommandParameter );
				return "executed the button's command";
			}
			if( fe is ToggleButton toggleButton ) {
				new ToggleButtonAutomationPeer( toggleButton ).Toggle();
				return "toggled via button peer";
			}
			if( fe is Button plainButton ) {
				new ButtonAutomationPeer( plainButton ).Invoke();
				return "invoked via button peer";
			}
			if( fe is HyperlinkButton hyperlinkButton ) {
				new HyperlinkButtonAutomationPeer( hyperlinkButton ).Invoke();
				return "invoked via hyperlink peer";
			}
			if( fe is RepeatButton repeatButton ) {
				new RepeatButtonAutomationPeer( repeatButton ).Invoke();
				return "invoked via repeat button peer";
			}
		}
		if( fe is TreeViewItem tvi ) {
			tvi.IsSelected = true;
			return "selected tree item";
		}
		if( fe is SelectorItem si ) {
			si.IsSelected = true;
			return "selected item";
		}
		throw AutomationException.Invalid( $"{fe.GetType().Name} cannot be invoked" );
	}

	private static string Toggle( FrameworkElement fe, JsonElement value )
	{
		bool? wanted = value.ValueKind switch
		{
			JsonValueKind.True => true,
			JsonValueKind.False => false,
			JsonValueKind.Undefined or JsonValueKind.Null => null,
			_ => throw AutomationException.Invalid( "'value' must be a boolean or omitted" ),
		};

		IToggleProvider? toggler = GetPattern<IToggleProvider>( fe, PatternInterface.Toggle );
		if( fe is ToggleSwitch ts ) {
			ApplyToggle( toggler, wanted, () => ts.IsOn, v => ts.IsOn = v, maxPeerToggles: 1 );
			return $"isOn={ts.IsOn}";
		}
		if( fe is ToggleButton tb ) {
			ApplyToggle( toggler, wanted, () => tb.IsChecked, v => tb.IsChecked = v, maxPeerToggles: 2 );
			return $"checked={tb.IsChecked}";
		}
		throw AutomationException.Invalid( $"{fe.GetType().Name} cannot be toggled" );
	}

	private static void ApplyToggle(
		IToggleProvider? toggler, bool? wanted, Func<bool?> readState, Action<bool> writeState, int maxPeerToggles )
	{
		if( wanted is null ) {
			if( toggler is not null )
				toggler.Toggle();
			else
				writeState( !( readState() ?? false ) );
			return;
		}
		for( int i = 0; toggler is not null && i < maxPeerToggles && readState() != wanted; i++ )
			toggler.Toggle();
		if( readState() != wanted )
			writeState( wanted.Value );
	}

	private static string SetText( FrameworkElement fe, string text )
	{
		if( fe is PasswordBox pb ) {
			pb.Password = text;
			return "password set";
		}
		if( fe is TextBox tb ) {
			tb.Focus( FocusState.Programmatic );
			tb.Text = text;
			tb.SelectionStart = text.Length;
		} else if( fe is AutoSuggestBox asb )
			asb.Text = text;
		else
			throw AutomationException.Invalid( $"{fe.GetType().Name} does not take text" );
		return $"text set ({text.Length} chars)";
	}

	private static string SetValue( FrameworkElement fe, JsonElement value )
	{
		double number = value.ValueKind == JsonValueKind.Number && value.TryGetDouble( out double direct )
			? direct
			: value.ValueKind == JsonValueKind.String
				&& double.TryParse( value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed )
				? parsed
				: throw AutomationException.Invalid( "'value' must be a number" );
		if( !double.IsFinite( number ) )
			throw AutomationException.Invalid( "'value' must be a finite number" );

		if( fe is NumberBox nb ) {
			nb.Value = number;
			return $"value={nb.Value}";
		}
		if( fe is RangeBase rb ) {
			rb.Value = number;
			return $"value={rb.Value}";
		}
		throw AutomationException.Invalid( $"{fe.GetType().Name} does not take a numeric value" );
	}

	private static string Select( FrameworkElement fe, JsonElement value )
	{
		if( fe is TreeView tree ) {
			if( value.ValueKind != JsonValueKind.String )
				throw AutomationException.Invalid( "tree selection 'value' must be a string" );
			string wanted = value.GetString() ?? "";
			tree.SelectedNode = FindTreeNode( tree.RootNodes, wanted )
				?? throw AutomationException.NotFound( $"no tree node '{wanted}'" );
			return $"selected tree node '{wanted}'";
		}
		if( fe is not Selector selector )
			throw AutomationException.Invalid( $"{fe.GetType().Name} has no items to select" );

		IList<object> items = selector.Items;
		if( value.ValueKind == JsonValueKind.Array ) {
			if( fe is not ListViewBase lv )
				throw AutomationException.Invalid( "multiple selection needs a list view" );
			int count = value.GetArrayLength();
			if( lv.SelectionMode == ListViewSelectionMode.None && count > 0 )
				throw AutomationException.Invalid( "list view has SelectionMode None" );
			if( lv.SelectionMode == ListViewSelectionMode.Single && count > 1 )
				throw AutomationException.Invalid( "cannot select multiple items when SelectionMode is Single" );

			List<object> resolved = [ .. value.EnumerateArray().Select( v => items[ ResolveSelectionIndex( items, v ) ] ) ];
			lv.SelectedItems.Clear();
			foreach( object item in resolved )
				lv.SelectedItems.Add( item );
			return $"selected {lv.SelectedItems.Count} items";
		}

		int index = ResolveSelectionIndex( items, value );
		selector.SelectedIndex = index;
		return $"selected index {index} ('{ItemText( items[ index ] )}')";
	}

	private static int ResolveSelectionIndex( IList<object> items, JsonElement v )
	{
		if( v.ValueKind == JsonValueKind.Number ) {
			if( !v.TryGetInt32( out int idx ) )
				throw AutomationException.Invalid( "'value' index must be a 32-bit integer" );
			return idx >= 0 && idx < items.Count
				? idx
				: throw AutomationException.Invalid( $"index {idx} is out of range (0..{items.Count - 1})" );
		}
		if( v.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null )
			throw AutomationException.Invalid( "'value' must be an item index or string" );

		string text = AutomationArgs.ElementToString( v ) ?? "";
		int partial = -1;
		for( int i = 0; i < items.Count; i++ ) {
			string label = ItemText( items[ i ] );
			if( string.Equals( label, text, StringComparison.OrdinalIgnoreCase ) )
				return i;
			if( partial < 0 && label.Contains( text, StringComparison.OrdinalIgnoreCase ) )
				partial = i;
		}
		return partial >= 0
			? partial
			: throw AutomationException.NotFound(
				$"no item matching '{text}' (items: {string.Join( ", ", items.Take( 30 ).Select( ItemText ) )})" );
	}

	private static TreeViewNode? FindTreeNode( IList<TreeViewNode> nodes, string text )
		=> nodes.Select( n => string.Equals( ItemText( n.Content ), text, StringComparison.OrdinalIgnoreCase )
			? n
			: FindTreeNode( n.Children, text ) ).FirstOrDefault( static n => n is not null );

	private static string Expand( FrameworkElement fe, bool expand )
	{
		if( fe is ComboBox cb ) {
			cb.IsDropDownOpen = expand;
			return $"dropDownOpen={expand}";
		}
		if( fe is Expander ex )
			ex.IsExpanded = expand;
		else if( fe is TreeViewItem tvi )
			tvi.IsExpanded = expand;
		else if( GetPattern<IExpandCollapseProvider>( fe, PatternInterface.ExpandCollapse ) is { } ecp ) {
			if( expand )
				ecp.Expand();
			else
				ecp.Collapse();
		} else
			throw AutomationException.Invalid( $"{fe.GetType().Name} cannot be expanded or collapsed" );
		return $"expanded={expand}";
	}

	private static string? ContentText( object content ) => content switch {
		string s => s,
		TextBlock tb => tb.Text,
		ContentControl { Content: { } inner } => ContentText( inner ),
		Panel panel => string.Join(
			" ", panel.Children.OfType<TextBlock>().Select( static t => t.Text ).Where( static t => !string.IsNullOrWhiteSpace( t ) ) )
			is { Length: > 0 } joined
			? joined
			: null,
		FrameworkElement => null,
		_ => content.ToString(),
	};

	private static void SetIfNotEmpty( JsonObject json, string key, string? value, int? maxLength = null )
	{
		if( value is { Length: > 0 } )
			json[ key ] = maxLength is int max ? Truncate( value, max ) : value;
	}

	private static string Truncate( string s, int max ) => s.Length <= max ? s : s[ ..max ] + "…";
}