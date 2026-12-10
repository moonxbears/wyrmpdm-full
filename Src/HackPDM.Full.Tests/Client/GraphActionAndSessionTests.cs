namespace HackPDM.Tests.Client;

public sealed class GraphActionAndSessionTests
{
	[Fact]
	public void CanShowInGraph_ReturnsFalseForEmptyLocalZeroOrNegativeIds_AndTrueWhenAnyPositiveIdExists()
	{
		Assert.False( GraphActionRules.CanShowInGraph( [] ) );
		Assert.False( GraphActionRules.CanShowInGraph(
		[
			new EntryRow { Id = null, Name = "local.sldprt" },
			new EntryRow { Id = 0, Name = "zero.sldprt" },
			new EntryRow { Id = -4, Name = "negative.sldprt" },
		] ) );

		Assert.True( GraphActionRules.CanShowInGraph( [ new EntryRow { Id = 42, Name = "frame.sldasm" } ] ) );
		Assert.True( GraphActionRules.CanShowInGraph(
		[
			new EntryRow { Id = null, Name = "local.sldprt" },
			new EntryRow { Id = 0, Name = "zero.sldprt" },
			new EntryRow { Id = 7, Name = "arm.sldasm" },
		] ) );
	}

	[Fact]
	public void GetGraphState_NullStateThrows_AndReturnsStableExtensionInstance()
	{
		Assert.Throws<ArgumentNullException>( static () => GraphFileManagerStateExtensions.GetGraphState( null! ) );

		FileManagerState state = new();
		GraphSessionState first = state.GetGraphState();
		GraphSessionState second = state.GetGraphState();
		Assert.Same( first, second );
	}

	[Fact]
	public void TakePendingGraphRoots_ReturnsAssignedRootsOnceAndClears()
	{
		FileManagerState state = new();
		GraphSessionState graphState = state.GetGraphState();

		Assert.Null( graphState.TakePendingGraphRoots() );

		graphState.PendingGraphRoots = [ 10, 20 ];
		IReadOnlyList<int>? taken = graphState.TakePendingGraphRoots();
		Assert.Equal( [ 10, 20 ], taken );
		Assert.Null( graphState.PendingGraphRoots );
		Assert.Null( graphState.TakePendingGraphRoots() );
	}

	[Fact]
	public void MarkStale_ClearsCachedGraphOnly_WhilePreservingRootsDirectionPathTargetsAndFolder()
	{
		FileManagerState state = new();
		GraphSessionState graphState = state.GetGraphState();

		List<int> sourceRoots = [ 1, 2 ];
		List<int> sourceTargets = [ 3 ];
		DependencyGraph cachedGraph = new(
			[ 1 ],
			[ new GraphNode( 1, "frame.sldasm", "sldasm", 512, "CAD", 5, false, false, @"root\frame.sldasm" ) ],
			[],
			Truncated: false );
		graphState.PendingGraphRoots = [ 99 ];
		graphState.SavedGraph = new GraphViewSnapshot(
			GraphDirection.Both,
			sourceRoots,
			sourceTargets,
			@"root\Projects\Assembly",
			cachedGraph );

		sourceRoots.Add( 999 );
		sourceTargets.Add( 888 );

		state.MarkStale( FileManagerRefresh.Entries );

		Assert.NotNull( graphState.SavedGraph );
		Assert.Null( graphState.SavedGraph!.Graph );
		Assert.Equal( GraphDirection.Both, graphState.SavedGraph.Direction );
		Assert.Equal( [ 1, 2 ], graphState.SavedGraph.Roots );
		Assert.Equal( [ 3 ], graphState.SavedGraph.PathTargets );
		Assert.Equal( @"root\Projects\Assembly", graphState.SavedGraph.SelectedFolderPath );
		Assert.Equal( [ 99 ], graphState.PendingGraphRoots );
	}

	[Fact]
	public void Reset_ClearsSavedGraphAndPendingGraphRoots()
	{
		FileManagerState state = new();
		GraphSessionState graphState = state.GetGraphState();
		graphState.PendingGraphRoots = [ 5 ];
		graphState.SavedGraph = new GraphViewSnapshot(
			GraphDirection.Parents,
			[ 5 ],
			[ 8 ],
			@"root\Projects",
			DependencyGraph.Empty );

		state.Reset();

		Assert.Null( graphState.SavedGraph );
		Assert.Null( graphState.PendingGraphRoots );
		Assert.Null( state.GetGraphState().SavedGraph );
		Assert.Null( state.GetGraphState().PendingGraphRoots );
	}
}