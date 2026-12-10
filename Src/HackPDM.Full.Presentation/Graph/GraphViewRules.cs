using HackPDM.Core.Primitives;
using HackPDM.Full.Graph;

namespace HackPDM.Full.Presentation.Graph;

public enum GraphThemeTransitionKind
{
	ApplyThemeOnly,
	CancelPendingOnly,
	RecolorSync,
	ArrangeAsync,
}

public readonly record struct GraphThemeTransition( GraphThemeTransitionKind Kind );

public readonly record struct FocusNodePlan( int? SelectEntryIndex, bool ClearListSelection, bool ShouldReloadRoots );

/// <summary>Pure WinUI-free dependency graph transition, focus, formatting, and indexing rules.</summary>
public static class GraphViewRules
{
	public const int ServerMaxDepth = DependencyGraphLoader.ServerMaxDepth;
	public const int ServerMaxNodes = DependencyGraphLoader.ServerMaxNodes;
	public const int MaxBreadthLimit = 999;
	public const int MaxBranchDepthLimit = 99;

	public static GraphThemeTransition EvaluateThemeTransition(
		GraphTheme currentTheme,
		GraphTheme targetTheme,
		int loadedNodeCount,
		int layoutNodeCount )
	{
		GraphThemeTransitionKind kind = ( targetTheme == currentTheme, loadedNodeCount == 0 || layoutNodeCount == 0 ) switch
		{
			( true, _ ) => GraphThemeTransitionKind.CancelPendingOnly,
			( false, true ) => GraphThemeTransitionKind.ApplyThemeOnly,
			_ when targetTheme.Form.Layout == currentTheme.Form.Layout => GraphThemeTransitionKind.RecolorSync,
			_ => GraphThemeTransitionKind.ArrangeAsync,
		};
		return new GraphThemeTransition( kind );
	}

	public static bool CanCommitThemeArrangement(
		bool isLeft,
		bool isCancelled,
		GraphLayoutResult? arranged,
		GraphTheme targetTheme,
		GraphTheme liveAppTheme,
		long expectedGeneration,
		long currentGeneration )
	{
		return !isLeft
			&& !isCancelled
			&& arranged is not null
			&& liveAppTheme == targetTheme
			&& expectedGeneration == currentGeneration;
	}

	public static bool NeedsLayoutRearrange( LayoutOptions arrangedWith, LayoutOptions current )
	{
		return arrangedWith != current;
	}

	public static GraphTheme ResolveFinalRenderTheme( GraphTheme arrangedTheme, GraphTheme liveTheme )
	{
		return !NeedsLayoutRearrange( arrangedTheme.Form.Layout, liveTheme.Form.Layout ) ? liveTheme : arrangedTheme;
	}

	public static FocusNodePlan ComputeFocusPlan(
		IReadOnlyList<int> entryIds,
		IReadOnlyList<int> currentRoots,
		int targetNodeId )
	{
		int? entryIndex = null;
		for( int i = 0; i < entryIds.Count; i++ ) {
			if( entryIds[ i ] == targetNodeId ) {
				entryIndex = i;
				break;
			}
		}

		bool alreadyFocused = currentRoots.Count == 1 && currentRoots[ 0 ] == targetNodeId;
		return new FocusNodePlan( entryIndex, ClearListSelection: entryIndex is null, ShouldReloadRoots: !alreadyFocused );
	}

	public static int ToLimit( double value, int max = int.MaxValue )
	{
		if( double.IsNaN( value ) || value <= 0 ) {
			return 0;
		}

		int upper = Math.Max( 0, max );
		if( double.IsPositiveInfinity( value ) || value >= upper ) {
			return upper;
		}

		return Math.Clamp( ( int )Math.Round( value ), 0, upper );
	}

	public static (int Value, bool WasAdjusted, string? Feedback) ClampLimit(
		double value,
		int max,
		string label,
		bool isServerCapped = false )
	{
		int upper = Math.Max( 0, max );
		if( double.IsNaN( value ) ) {
			return (0, true, $"{label} reset to 0 (no local limit).");
		}

		if( value < 0 ) {
			return (0, true, $"{label} cannot be negative; reset to 0.");
		}

		if( double.IsPositiveInfinity( value ) || value > upper ) {
			return (upper, true, $"{label} capped at {upper}{( isServerCapped ? " (server limit)" : string.Empty )}.");
		}

		return (ToLimit( value, upper ), false, null);
	}

	public static bool TryApplyLimitChange(
		ref bool suppressLimitReload,
		bool isDisposed,
		double value,
		int max,
		string label,
		bool isServerCapped,
		Action<string> setFeedback,
		Action<double> setClamped,
		Action onApplied )
	{
		ArgumentNullException.ThrowIfNull( label );
		ArgumentNullException.ThrowIfNull( setFeedback );
		ArgumentNullException.ThrowIfNull( setClamped );
		ArgumentNullException.ThrowIfNull( onApplied );

		if( suppressLimitReload || isDisposed ) {
			return false;
		}

		(int clamped, bool adjusted, string? feedback) = ClampLimit( value, max, label, isServerCapped );
		setFeedback( feedback ?? string.Empty );
		if( adjusted || double.IsNaN( value ) || Math.Abs( value - clamped ) > 0.001 ) {
			suppressLimitReload = true;
			try {
				setClamped( clamped );
			} finally {
				suppressLimitReload = false;
			}
		}

		onApplied();
		return true;
	}

	public static string FormatLimitsSummary( GraphLimits limits )
	{
		if( !limits.Any ) {
			return "Limits";
		}

		(int Value, string Label)[] fields =
		[
			(limits.MaxDepth, "depth"),
			(limits.MaxBreadth, "breadth"),
			(limits.MaxBranchDepth, "branches"),
		];
		return string.Join( " · ", fields.Where( static f => f.Value > 0 ).Select( static f => $"{f.Label} {f.Value}" ) );
	}

	public static string FormatPathFocusText( IReadOnlyList<int> pathTargets, Func<int, string?> resolveName )
	{
		return pathTargets.Count == 0 ? string.Empty
			: pathTargets.Count == 1 && resolveName( pathTargets[ 0 ] ) is { Length: > 0 } name ? $"Paths to {name}"
			: $"Paths to {pathTargets.Count} files";
	}

	public static string FormatStatusText(
		DependencyGraph graph,
		GraphDirection direction,
		int hiddenNodes,
		GraphNode? selectedNode )
	{
		if( graph.Nodes.Count == 0 ) {
			return string.Empty;
		}

		int others = graph.Nodes.Count - graph.Roots.Count;
		string what = direction switch
		{
			GraphDirection.Children => others == 1 ? "1 file used" : $"{others} files used",
			GraphDirection.Parents => others == 1 ? "used by 1 file" : $"used by {others} files",
			_ => others == 1 ? "1 related file" : $"{others} related files",
		};
		string text = $"{graph.Roots.Count} selected · {what} · {graph.Edges.Count} links";
		if( hiddenNodes > 0 ) {
			text += hiddenNodes == 1 ? " · 1 hidden by limits" : $" · {hiddenNodes} hidden by limits";
		}

		if( graph.Truncated ) {
			text += $" · stopped early (server limit: max depth {ServerMaxDepth}, max {ServerMaxNodes} files), not everything is shown";
		}

		if( selectedNode is { } node ) {
			text += $"   |   {node.Path}  ({ByteSize.Format( node.Size, " " )})";
		}

		return text;
	}

	public static string FormatGraphNotice( DependencyGraph graph, int hiddenNodes, GraphLimits limits )
	{
		if( graph.Nodes.Count == 0 ) {
			return string.Empty;
		}

		List<string> parts = [];
		if( graph.Truncated ) {
			parts.Add( $"Server limit reached (max depth {ServerMaxDepth}, max {ServerMaxNodes:N0} files) — partial graph shown." );
		}

		if( hiddenNodes > 0 ) {
			string summary = limits.Any ? FormatLimitsSummary( limits ) : "path filter";
			parts.Add( hiddenNodes == 1
				? $"1 loaded file hidden ({summary})."
				: $"{hiddenNodes} loaded files hidden ({summary})." );
		}

		return string.Join( " ", parts );
	}

	public static string FormatRelatedSummary(
		IReadOnlyList<int>? ids,
		GraphDirection currentDirection,
		GraphDirection hiddenInDirection,
		Func<int, string?> resolveName )
	{
		string emptyText = currentDirection == hiddenInDirection ? "not shown in this view" : "nothing";
		if( ids is null || ids.Count == 0 ) {
			return emptyText;
		}

		List<string> names =
		[
			.. ids.Distinct()
				.Select( resolveName )
				.OfType<string>()
				.Where( static n => n.Length > 0 )
				.OrderBy( static n => n, StringComparer.OrdinalIgnoreCase )
		];
		if( names.Count == 0 ) {
			return emptyText;
		}

		string list = string.Join( ", ", names.Take( 4 ) ) + ( names.Count > 4 ? $", +{names.Count - 4} more" : "" );
		return names.Count == 1 ? list : $"{names.Count} files: {list}";
	}

	public static (
		Dictionary<int, GraphNode> NodesById,
		Dictionary<int, List<int>> ChildrenByParent,
		Dictionary<int, List<int>> ParentsByChild) IndexGraph( DependencyGraph graph )
	{
		Dictionary<int, GraphNode> nodesById = new( graph.Nodes.Count );
		foreach( GraphNode node in graph.Nodes ) {
			nodesById[ node.Id ] = node;
		}

		Dictionary<int, List<int>> childrenByParent = [];
		Dictionary<int, List<int>> parentsByChild = [];
		foreach( GraphEdge edge in graph.Edges ) {
			AddEdge( childrenByParent, edge.Parent, edge.Child );
			AddEdge( parentsByChild, edge.Child, edge.Parent );
		}

		return (nodesById, childrenByParent, parentsByChild);

		static void AddEdge( Dictionary<int, List<int>> map, int key, int value )
		{
			if( !map.TryGetValue( key, out List<int>? list ) ) {
				map[ key ] = list = [];
			}

			list.Add( value );
		}
	}
}