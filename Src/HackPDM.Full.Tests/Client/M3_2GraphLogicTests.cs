
namespace HackPDM.Tests.Client;

public sealed class M3_2GraphLogicTests
{
	private static readonly GraphTheme DarkDefault = GraphThemes.From( PaletteName.Dark, FormName.Default );
	private static readonly GraphTheme LightDefault = GraphThemes.From( PaletteName.Light, FormName.Default );
	private static readonly GraphTheme NavyFancy = GraphThemes.From( PaletteName.NavyBlue, FormName.Fancy );

	[Theory]
	[InlineData( PaletteName.NavyBlue, FormName.Fancy, 0, nameof( GraphThemeTransitionKind.ApplyThemeOnly ) )]
	[InlineData( PaletteName.Light, FormName.Default, 5, nameof( GraphThemeTransitionKind.RecolorSync ) )]
	[InlineData( PaletteName.NavyBlue, FormName.Fancy, 5, nameof( GraphThemeTransitionKind.ArrangeAsync ) )]
	[InlineData( PaletteName.Dark, FormName.Default, 5, nameof( GraphThemeTransitionKind.CancelPendingOnly ) )]
	public void EvaluateThemeTransition_HandlesEmptySameLayoutDifferentLayoutAndRevertRace(
		PaletteName targetPalette, FormName targetForm, int nodeCount, string expectedKind )
	{
		GraphTheme next = GraphThemes.From( targetPalette, targetForm );
		Assert.Equal(
			Enum.Parse<GraphThemeTransitionKind>( expectedKind ),
			GraphViewRules.EvaluateThemeTransition( DarkDefault, next, nodeCount, nodeCount ).Kind );
	}

	[Theory]
	[InlineData( false, false, true, true, 3, 3, true )]
	[InlineData( false, false, true, false, 3, 4, false )]
	[InlineData( false, false, true, true, 3, 5, false )]
	[InlineData( true, false, true, true, 1, 1, false )]
	[InlineData( false, true, true, true, 1, 1, false )]
	[InlineData( false, false, false, true, 1, 1, false )]
	public void CanCommitThemeArrangement_RejectsStaleThemeSupersededGenerationOrLeftView(
		bool isLeft, bool isCancelled, bool hasLayout, bool sameTheme, int expectedGen, int currentGen, bool expected )
	{
		GraphLayoutResult? arranged = hasLayout ? new GraphLayoutResult( [], [], 100, 100 ) : null;
		GraphTheme liveTheme = sameTheme ? NavyFancy : DarkDefault;
		Assert.Equal( expected, GraphViewRules.CanCommitThemeArrangement(
			isLeft, isCancelled, arranged, NavyFancy, liveTheme, expectedGen, currentGen ) );
	}

	[Fact]
	public void NeedsLayoutRearrange_DetectsFormLayoutChangesMidLoad()
	{
		LayoutOptions def = GraphThemes.Form( FormName.Default ).Layout;
		LayoutOptions fancy = GraphThemes.Form( FormName.Fancy ).Layout;
		LayoutOptions compact = GraphThemes.Form( FormName.Compact ).Layout;

		Assert.False( GraphViewRules.NeedsLayoutRearrange( def, GraphThemes.Form( FormName.Default ).Layout ) );
		Assert.True( GraphViewRules.NeedsLayoutRearrange( def, fancy ) );
		Assert.True( GraphViewRules.NeedsLayoutRearrange( compact, fancy ) );
	}

	[Fact]
	public void ResolveFinalRenderTheme_AdoptsMidLoadPaletteChangeWhenLayoutMatches_AndKeepsArrangedWhenLayoutDiffers()
	{
		Assert.Equal( LightDefault, GraphViewRules.ResolveFinalRenderTheme( DarkDefault, LightDefault ) );
		Assert.Equal( DarkDefault, GraphViewRules.ResolveFinalRenderTheme( DarkDefault, NavyFancy ) );
	}

	[Theory]
	[InlineData( new[] { 10, 20 }, 20, 1, false, true )]
	[InlineData( new[] { 20 }, 20, 1, false, false )]
	[InlineData( new[] { 10 }, 999, null, true, true )]
	[InlineData( new[] { 999 }, 999, null, true, false )]
	public void ComputeFocusPlan_AvoidsRedundantReloadWhenAlreadySoleRoot_AndClearsOnlyWhenMissingFromEntries(
		int[] currentRoots, int targetNodeId, int? expectedIndex, bool expectedClear, bool expectedReload )
	{
		FocusNodePlan plan = GraphViewRules.ComputeFocusPlan( [ 10, 20, 30 ], currentRoots, targetNodeId );
		Assert.Equal( expectedIndex, plan.SelectEntryIndex );
		Assert.Equal( expectedClear, plan.ClearListSelection );
		Assert.Equal( expectedReload, plan.ShouldReloadRoots );
	}

	[Fact]
	public void FormatStatusText_AndIndexGraph_ProduceAccurateCountsAndIndices()
	{
		GraphNode n1 = new( 1, "assy.sldasm", "sldasm", 2048, "CAD", 10, false, false, @"root\assy.sldasm" );
		GraphNode n2 = new( 2, "part.sldprt", "sldprt", 1024, "CAD", 11, false, true, @"root\part.sldprt" );
		GraphNode n3 = new( 3, "sub.sldprt", "sldprt", 512, "CAD", 12, false, false, @"root\sub.sldprt" );
		DependencyGraph graph = new( [ 1 ], [ n1, n2, n3 ], [ new GraphEdge( 1, 2 ), new GraphEdge( 1, 3 ) ], Truncated: true );

		Assert.Equal( string.Empty, GraphViewRules.FormatStatusText( DependencyGraph.Empty, GraphDirection.Children, 0, null ) );

		string status = GraphViewRules.FormatStatusText( graph, GraphDirection.Children, hiddenNodes: 2, selectedNode: n2 );
		foreach( string expected in new[] { "1 selected", "2 files used", "2 links", "2 hidden", "stopped early", @"root\part.sldprt" } )
			Assert.Contains( expected, status );

		var (nodesById, childrenByParent, parentsByChild) = GraphViewRules.IndexGraph( graph );
		Assert.Equal( 3, nodesById.Count );
		Assert.Equal( [ 2, 3 ], childrenByParent[ 1 ] );
		Assert.Equal( [ 1 ], parentsByChild[ 2 ] );
		Assert.Equal( [ 1 ], parentsByChild[ 3 ] );
	}

	[Fact]
	public void ServerLimits_ToLimit_AndClampLimit_HandleBoundariesAndSpecialValues()
	{
		Assert.Equal( 50, GraphViewRules.ServerMaxDepth );
		Assert.Equal( 2000, GraphViewRules.ServerMaxNodes );

		Assert.Equal( 0, GraphViewRules.ToLimit( -5, 50 ) );
		Assert.Equal( 0, GraphViewRules.ToLimit( double.NaN, 50 ) );
		Assert.Equal( 0, GraphViewRules.ToLimit( double.NegativeInfinity, 50 ) );
		Assert.Equal( 50, GraphViewRules.ToLimit( double.PositiveInfinity, 50 ) );
		Assert.Equal( 50, GraphViewRules.ToLimit( 1e20, 50 ) );
		Assert.Equal( 13, GraphViewRules.ToLimit( 12.6, 50 ) );

		var nanResult = GraphViewRules.ClampLimit( double.NaN, 50, "Depth", isServerCapped: true );
		Assert.Equal( 0, nanResult.Value );
		Assert.True( nanResult.WasAdjusted );
		Assert.Contains( "reset to 0", nanResult.Feedback );

		var negResult = GraphViewRules.ClampLimit( -1, 50, "Depth" );
		Assert.Equal( 0, negResult.Value );
		Assert.True( negResult.WasAdjusted );
		Assert.Contains( "cannot be negative", negResult.Feedback );

		var infResult = GraphViewRules.ClampLimit( double.PositiveInfinity, 50, "Depth", isServerCapped: true );
		Assert.Equal( 50, infResult.Value );
		Assert.True( infResult.WasAdjusted );
		Assert.Equal( "Depth capped at 50 (server limit).", infResult.Feedback );

		var overLocal = GraphViewRules.ClampLimit( 1200, GraphViewRules.MaxBreadthLimit, "Breadth" );
		Assert.Equal( GraphViewRules.MaxBreadthLimit, overLocal.Value );
		Assert.True( overLocal.WasAdjusted );
		Assert.Equal( $"Breadth capped at {GraphViewRules.MaxBreadthLimit}.", overLocal.Feedback );

		var okResult = GraphViewRules.ClampLimit( 12, 50, "Depth", isServerCapped: true );
		Assert.Equal( ( 12, false, (string?)null ), okResult );
	}

	[Fact]
	public void FormatGraphNotice_SurfacesTruncationAndHiddenNodes()
	{
		GraphNode n1 = new( 1, "assy.sldasm", "sldasm", 2048, "CAD", 10, false, false, @"root\assy.sldasm" );
		GraphNode n2 = new( 2, "part.sldprt", "sldprt", 1024, "CAD", 11, false, true, @"root\part.sldprt" );
		DependencyGraph truncated = new( [ 1 ], [ n1, n2 ], [ new GraphEdge( 1, 2 ) ], Truncated: true );

		Assert.Equal( string.Empty, GraphViewRules.FormatGraphNotice( DependencyGraph.Empty, 0, GraphLimits.None ) );

		string notice = GraphViewRules.FormatGraphNotice(
			truncated,
			hiddenNodes: 3,
			new GraphLimits { MaxDepth = 2, MaxBreadth = 10 } );

		Assert.Contains( $"max depth {GraphViewRules.ServerMaxDepth}", notice );
		Assert.Contains( $"max {GraphViewRules.ServerMaxNodes:N0} files", notice );
		Assert.Contains( "3 loaded files hidden", notice );
		Assert.Contains( "depth 2 · breadth 10", notice );

		DependencyGraph untruncated = new( [ 1 ], [ n1, n2 ], [ new GraphEdge( 1, 2 ) ], Truncated: false );
		string singleHidden = GraphViewRules.FormatGraphNotice( untruncated, hiddenNodes: 1, GraphLimits.None );
		Assert.Equal( "1 loaded file hidden (path filter).", singleHidden );
	}

	[Theory]
	[InlineData( 51, 50, "Depth", true, "Depth capped at 50 (server limit)." )]
	[InlineData( -1, 50, "Depth", true, "Depth cannot be negative; reset to 0." )]
	[InlineData( double.NaN, 50, "Depth", true, "Depth reset to 0 (no local limit)." )]
	[InlineData( 1000, GraphViewRules.MaxBreadthLimit, "Breadth", false, "Breadth capped at 999." )]
	[InlineData( 100, GraphViewRules.MaxBranchDepthLimit, "Branches", false, "Branches capped at 99." )]
	public void ClampLimit_OutOfRangeValues_ProducePreservedFeedbackText(
		double input,
		int max,
		string label,
		bool isServerCapped,
		string expectedFeedback )
	{
		var result = GraphViewRules.ClampLimit( input, max, label, isServerCapped );
		Assert.True( result.WasAdjusted );
		Assert.Equal( expectedFeedback, result.Feedback );
		Assert.False( string.IsNullOrEmpty( result.Feedback ) );
	}

	[Fact]
	public void DependencyGraphViewModel_HandleLimitChanged_ChecksSuppressionBeforeMutatingFeedback()
	{
		string? repoRoot = null;
		for( DirectoryInfo? dir = new( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
		{
			if( File.Exists( Path.Combine( dir.FullName, "HackPDM.Full.sln" ) ) )
			{
				repoRoot = dir.FullName;
				break;
			}
		}
		Assert.NotNull( repoRoot );

		string vmPath = Path.Combine( repoRoot!, "Src", "HackPDM.Full", "Graph", "DependencyGraphViewModel.cs" );
		Assert.True( File.Exists( vmPath ), $"Expected DependencyGraphViewModel.cs at '{vmPath}'." );
		string source = File.ReadAllText( vmPath );

		int handleIdx = source.IndexOf( "private void HandleLimitChanged(", StringComparison.Ordinal );
		Assert.True( handleIdx >= 0, "HandleLimitChanged method not found." );

		int guardIdx = source.IndexOf( "if( _suppressLimitReload || IsDisposed )", handleIdx, StringComparison.Ordinal );
		int feedbackIdx = source.IndexOf( "LimitFeedbackText =", handleIdx, StringComparison.Ordinal );
		Assert.True( guardIdx > handleIdx, "Expected suppression/disposal guard in HandleLimitChanged." );
		Assert.True( feedbackIdx > guardIdx, "HandleLimitChanged must check _suppressLimitReload/IsDisposed before assigning LimitFeedbackText so recursive clamped updates do not clear HasLimitFeedback." );
	}
}
