namespace HackPDM.Tests.Operations;

public class DependencyGraphLoaderTests
{
	[Fact]
	public void Parse_ReadsNodesEdgesAndRoots()
	{
		Dictionary<string, object?> topNode = new()
		{
			[ "id" ] = 1L, [ "name" ] = "top.sldasm", [ "ext" ] = "sldasm", [ "size" ] = 5_000_000_000L,
			[ "category" ] = false, [ "version_id" ] = 10L, [ "deleted" ] = false, [ "checked_out" ] = true,
			[ "path" ] = @"root\top.sldasm", [ "checkout_user" ] = "Ann", [ "type" ] = "SolidWorks assembly",
			[ "modified" ] = "2026-11-01 08:30:00", [ "versions" ] = 3L,
		};
		Dictionary<string, object?> reply = new()
		{
			[ "roots" ] = new List<object?> { 1L }, [ "truncated" ] = true,
			[ "nodes" ] = new List<object?>
			{
				topNode, new Dictionary<string, object?> { [ "id" ] = 2L, [ "name" ] = "bolt.sldprt", [ "size" ] = 12.0 },
				new Dictionary<string, object?> { [ "name" ] = "no id" }, "not a row",
			},
			[ "edges" ] = new List<object?> { new List<object?> { 1L, 2L }, new List<object?> { 1L }, "bad" },
		};

		DependencyGraph graph = DependencyGraphLoader.Parse( reply );
		Assert.Equal( [ 1 ], graph.Roots );
		Assert.Equal( 2, graph.Nodes.Count );
		GraphNode top = graph.Nodes[ 0 ];
		Assert.Equal( "top.sldasm", top.Name );
		Assert.Equal( "sldasm", top.Ext );
		Assert.Equal( 5_000_000_000L, top.Size );
		Assert.Equal( "", top.Category );
		Assert.Equal( 10, top.VersionId );
		Assert.True( top.CheckedOut );
		Assert.Equal( "Ann", top.CheckoutUser );
		Assert.Equal( "SolidWorks assembly", top.TypeName );
		Assert.Equal( "2026-11-01 08:30:00", top.Modified );
		Assert.Equal( 3, top.Versions );
		GraphNode bolt = graph.Nodes[ 1 ];
		Assert.Equal( 12L, bolt.Size );
		Assert.Equal( "", bolt.CheckoutUser );
		Assert.Equal( 0, bolt.Versions );
		Assert.Equal( "", bolt.Ext );
		Assert.Equal( [ new GraphEdge( 1, 2 ) ], graph.Edges );
		Assert.True( graph.Truncated );
	}

	[Fact]
	public void Parse_EmptyReply()
	{
		DependencyGraph graph = DependencyGraphLoader.Parse( new Dictionary<string, object?>() );
		Assert.Empty( graph.Nodes );
		Assert.Empty( graph.Edges );
		Assert.False( graph.Truncated );
	}

	[Fact]
	public async Task Load_NoFiles_IsEmptyWithoutAsking()
	{
		FakeReadOnlyGateway gateway = new();
		DependencyGraphService service = new( new FakeReadClient( gateway ) );
		PdmResult<DependencyGraph> result = await service.LoadAsync( [], GraphDirection.Both );
		Assert.True( result.IsSuccess );
		Assert.Same( DependencyGraph.Empty, result.Value );
		Assert.Empty( gateway.Calls );
	}

	[Fact]
	public async Task DependencyGraphService_LoadsViaReadOnlyGateway_AndParsesJsonPayload()
	{
		using System.Text.Json.JsonDocument doc = System.Text.Json.JsonDocument.Parse( """
			{
			  "roots": [1],
			  "truncated": false,
			  "nodes": [
			    { "id": 1, "name": "frame.sldasm", "ext": "sldasm", "size": 1024, "version_id": 5, "checked_out": false },
			    { "id": 2, "name": "bolt.sldprt", "ext": "sldprt", "size": 256, "version_id": 6, "checked_out": true, "checkout_user": "Ada" }
			  ],
			  "edges": [[1, 2]]
			}
			""" );
		FakeReadOnlyGateway gateway = new()
		{
			Handler = ( _, _, _, _, _ ) => Task.FromResult( PdmResult<System.Text.Json.JsonElement>.Success( doc.RootElement.Clone() ) ),
		};
		DependencyGraphService service = new( new FakeReadClient( gateway ) );

		PdmResult<DependencyGraph> result = await service.LoadAsync( [ 1 ], GraphDirection.Children );
		Assert.True( result.IsSuccess );
		Assert.Single( gateway.Calls );
		Assert.Equal( "hp.entry", gateway.Calls[ 0 ].Model );
		Assert.Equal( "dependency_graph", gateway.Calls[ 0 ].Method );
		Assert.Equal( 2, result.Value!.Nodes.Count );
		Assert.Equal( [ new GraphEdge( 1, 2 ) ], result.Value.Edges );
	}
}
