using HackPDM.Full.Graph;
using HackPDM.Presentation.State;

namespace HackPDM.Full.Presentation.Graph;

public sealed record GraphViewSnapshot
{
	public GraphViewSnapshot(
		GraphDirection direction,
		IEnumerable<int> roots,
		IEnumerable<int> pathTargets,
		string? selectedFolderPath,
		DependencyGraph? graph )
	{
		Direction = direction;
		Roots = Array.AsReadOnly( roots.ToArray() );
		PathTargets = Array.AsReadOnly( pathTargets.ToArray() );
		SelectedFolderPath = selectedFolderPath;
		Graph = graph;
	}

	public GraphDirection Direction { get; init; }
	public IReadOnlyList<int> Roots { get; init; }
	public IReadOnlyList<int> PathTargets { get; init; }
	public string? SelectedFolderPath { get; init; }
	public DependencyGraph? Graph { get; init; }
}

/// <summary>Full-edition session state attached to <see cref="FileManagerState.Extensions"/>.</summary>
public sealed class GraphSessionState
{
	public const string ExtensionKey = "HackPDM.Full.GraphSession";

	public IReadOnlyList<int>? PendingGraphRoots { get; set; }
	public GraphViewSnapshot? SavedGraph { get; set; }

	public IReadOnlyList<int>? TakePendingGraphRoots()
	{
		IReadOnlyList<int>? roots = PendingGraphRoots;
		PendingGraphRoots = null;
		return roots;
	}
}

public static class GraphFileManagerStateExtensions
{
	public static GraphSessionState GetGraphState( this FileManagerState state )
	{
		ArgumentNullException.ThrowIfNull( state );
		return state.Extensions.GetOrCreate(
			GraphSessionState.ExtensionKey,
			static () => new GraphSessionState(),
			onStale: static s =>
			{
				if( s.SavedGraph is not null )
					s.SavedGraph = s.SavedGraph with { Graph = null };
			},
			onReset: static s =>
			{
				s.SavedGraph = null;
				s.PendingGraphRoots = null;
			} );
	}
}
