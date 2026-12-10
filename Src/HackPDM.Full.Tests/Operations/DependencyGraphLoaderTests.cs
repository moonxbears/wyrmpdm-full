namespace HackPDM.Tests.Operations;

public class DependencyGraphLoaderTests
{
	[Fact]
	public void Parse_JsonElement_ReadsRichNodesMalformedItemsEdgesAndRoots()
	{
		using JsonDocument doc = JsonDocument.Parse( """
			{
			  "roots": [1, "bad-root", null],
			  "truncated": true,
			  "nodes": [
			    {
			      "id": 1,
			      "name": "top.sldasm",
			      "ext": "SLDASM",
			      "size": 5000000000,
			      "category": false,
			      "version_id": 10,
			      "deleted": false,
			      "checked_out": true,
			      "path": "root\\top.sldasm",
			      "checkout_user": "Ann",
			      "type": "SolidWorks assembly",
			      "modified": "2026-11-01 08:30:00",
			      "versions": 3
			    },
			    {
			      "id": 2,
			      "name": "bolt.sldprt",
			      "size": 12.0
			    },
			    {
			      "name": "no id"
			    },
			    "not a row"
			  ],
			  "edges": [[1, 2], [1], "bad", [1, "x"]]
			}
			""" );

		DependencyGraph graph = DependencyGraphLoader.Parse( doc.RootElement );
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

	[Theory]
	[InlineData( "{}" )]
	[InlineData( "null" )]
	[InlineData( "[]" )]
	[InlineData( "42" )]
	public void Parse_EmptyOrNonObjectReply_ReturnsEmptyGraph( string json )
	{
		using JsonDocument doc = JsonDocument.Parse( json );
		DependencyGraph graph = DependencyGraphLoader.Parse( doc.RootElement );
		Assert.Empty( graph.Roots );
		Assert.Empty( graph.Nodes );
		Assert.Empty( graph.Edges );
		Assert.False( graph.Truncated );
	}

	[Theory]
	[InlineData( GraphDirection.Children, "children" )]
	[InlineData( GraphDirection.Parents, "parents" )]
	[InlineData( GraphDirection.Both, "both" )]
	public void ToOdooDirection_MapsAllDirections( GraphDirection direction, string expected )
	{
		Assert.Equal( expected, DependencyGraphLoader.ToOdooDirection( direction ) );
	}

	[Fact]
	public void ServerLimits_AreHostedOnDependencyGraphLoader_AndReExportedByGraphViewRules()
	{
		Assert.Equal( 50, DependencyGraphLoader.ServerMaxDepth );
		Assert.Equal( 2000, DependencyGraphLoader.ServerMaxNodes );
		Assert.Equal( DependencyGraphLoader.ServerMaxDepth, GraphViewRules.ServerMaxDepth );
		Assert.Equal( DependencyGraphLoader.ServerMaxNodes, GraphViewRules.ServerMaxNodes );
	}

	[Fact]
	public void DependencyGraphService_NullGuards_ThrowImmediately()
	{
		Assert.Throws<ArgumentNullException>( static () => new DependencyGraphService( ( IPdmReadClient )null! ) );
		Assert.Throws<ArgumentNullException>( static () => new DependencyGraphService( ( IOdooReadOnlyGateway )null! ) );
		Assert.Throws<ArgumentException>( static () => new DependencyGraphService( new FakeReadClient( null! ) ) );
	}

	[Fact]
	public async Task LoadAsync_NullArguments_ThrowArgumentNullException()
	{
		FakeReadOnlyGateway gateway = new();
		await Assert.ThrowsAsync<ArgumentNullException>( static () => DependencyGraphLoader.LoadAsync( null!, [ 1 ], GraphDirection.Children ) );
		await Assert.ThrowsAsync<ArgumentNullException>( () => DependencyGraphLoader.LoadAsync( gateway, null!, GraphDirection.Children ) );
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
		using JsonDocument doc = JsonDocument.Parse( """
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
			Handler = ( _, _, _, _, _ ) => Task.FromResult( PdmResult<JsonElement>.Success( doc.RootElement.Clone() ) ),
		};
		DependencyGraphService service = new( new FakeReadClient( gateway ) );

		PdmResult<DependencyGraph> result = await service.LoadAsync( [ 1 ], GraphDirection.Children );
		Assert.True( result.IsSuccess );
		Assert.Single( gateway.Calls );
		Assert.Equal( "hp.entry", gateway.Calls[ 0 ].Model );
		Assert.Equal( "dependency_graph", gateway.Calls[ 0 ].Method );
		Assert.Equal( "children", gateway.Calls[ 0 ].Args[ 1 ] );
		Assert.Equal( 2, result.Value!.Nodes.Count );
		Assert.Equal( [ new GraphEdge( 1, 2 ) ], result.Value.Edges );
	}

	[Theory]
	[InlineData( PdmErrorCode.UpstreamError, "Odoo RPC timed out." )]
	[InlineData( PdmErrorCode.Cancelled, "Request was cancelled." )]
	public async Task DependencyGraphService_PropagatesGatewayFailures( PdmErrorCode code, string message )
	{
		FakeReadOnlyGateway gateway = new()
		{
			Handler = ( _, _, _, _, _ ) => Task.FromResult( PdmResult<JsonElement>.Failure( code, message ) ),
		};
		DependencyGraphService service = new( gateway );

		PdmResult<DependencyGraph> result = await service.LoadAsync( [ 10 ], GraphDirection.Parents );
		Assert.False( result.IsSuccess );
		Assert.NotNull( result.Error );
		Assert.Equal( code, result.Error!.Code );
		Assert.Equal( message, result.Error.Message );
		Assert.Single( gateway.Calls );
		Assert.Equal( "parents", gateway.Calls[ 0 ].Args[ 1 ] );
	}
}