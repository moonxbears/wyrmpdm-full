using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

namespace HackPDM.Full.Graph;

/// <summary>Which dependencies a graph shows, from the selected files.</summary>
public enum GraphDirection
{
	/// <summary>The files the selected files use; the selected files are on the left.</summary>
	Children,
	/// <summary>The files that use the selected files; the selected files are on the right.</summary>
	Parents,
	/// <summary>Both; the selected files are in the middle.</summary>
	Both,
}

/// <summary>One file in a dependency graph.</summary>
/// <param name="Id">The hp.entry id.</param>
/// <param name="Name">The file name, with its extension.</param>
/// <param name="Ext">The extension, lower case, without the dot.</param>
/// <param name="Size">The latest version's size in bytes.</param>
/// <param name="Category">The file type's category name; empty when none.</param>
/// <param name="VersionId">The latest hp.version id; 0 when none.</param>
/// <param name="Deleted">Whether the file is logically deleted.</param>
/// <param name="CheckedOut">Whether someone has it checked out.</param>
/// <param name="Path">The server path ("root\a\b.sldprt").</param>
[Bindable( true )]
public sealed record GraphNode( int Id, string Name, string Ext, long Size, string Category, int VersionId, bool Deleted, bool CheckedOut, string Path )
{
	/// <summary>Who has it checked out; empty when nobody.</summary>
	public string CheckoutUser { get; init; } = "";
	/// <summary>The file type's description ("SolidWorks part"); empty when unknown.</summary>
	public string TypeName { get; init; } = "";
	/// <summary>When the latest version's file was last changed, as the server writes it (UTC, "yyyy-MM-dd HH:mm:ss"); empty when unknown.</summary>
	public string Modified { get; init; } = "";
	/// <summary>How many versions the file has.</summary>
	public int Versions { get; init; }
}

/// <summary>A dependency: <paramref name="Parent"/>'s latest version uses <paramref name="Child"/>.</summary>
[Bindable( true )]
public readonly record struct GraphEdge( int Parent, int Child );

/// <summary>The files around the selected ones (<see cref="Roots"/>) and how they depend on each other.</summary>
/// <param name="Roots">The selected files' ids, in selection order.</param>
/// <param name="Nodes">Every file in the graph, the roots included.</param>
/// <param name="Edges">Parent-to-child dependencies between those files.</param>
/// <param name="Truncated">Whether the server stopped early (too deep or too many files).</param>
[Bindable( true )]
public sealed record DependencyGraph( IReadOnlyList<int> Roots, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges, bool Truncated )
{
	/// <summary>A graph with nothing in it.</summary>
	public static DependencyGraph Empty { get; } = new( [], [], [], false );
}

/// <summary>Loads dependency graphs from the server (<c>hp.entry.dependency_graph</c>) via <see cref="IOdooReadOnlyGateway"/>.</summary>
public static class DependencyGraphLoader
{
	internal const int DependencyGraphTimeoutMs = 30_000;

	public static string ToOdooDirection( GraphDirection direction ) => direction switch
	{
		GraphDirection.Children => "children",
		GraphDirection.Parents => "parents",
		_ => "both",
	};

	/// <summary>The files the selected files use, are used by, or both, via <see cref="IOdooReadOnlyGateway"/>.</summary>
	public static async Task<PdmResult<DependencyGraph>> LoadAsync(
		IOdooReadOnlyGateway gateway,
		IReadOnlyList<int> entryIds,
		GraphDirection direction,
		CancellationToken token = default )
	{
		ArgumentNullException.ThrowIfNull( gateway );
		ArgumentNullException.ThrowIfNull( entryIds );

		if( entryIds.Count == 0 )
			return PdmResult<DependencyGraph>.Success( DependencyGraph.Empty );

		string dir = ToOdooDirection( direction );
		PdmResult<JsonElement> reply = await gateway.ExecuteReadOnlyAsync(
			"hp.entry",
			"dependency_graph",
			[ entryIds, dir ],
			DependencyGraphTimeoutMs,
			token ).ConfigureAwait( false );

		if( !reply.IsSuccess )
			return PdmResult<DependencyGraph>.Failure( reply.Error ?? new PdmError( PdmErrorCode.UpstreamError, "Empty dependency graph response." ) );

		return PdmResult<DependencyGraph>.Success( Parse( reply.Value ) );
	}

	/// <summary>Builds a <see cref="DependencyGraph"/> from the server's JSON reply; missing or malformed parts are left out.</summary>
	public static DependencyGraph Parse( JsonElement reply )
	{
		if( reply.ValueKind != JsonValueKind.Object )
			return DependencyGraph.Empty;

		List<GraphNode> nodes = [];
		if( reply.TryGetProperty( "nodes", out JsonElement rawNodes ) && rawNodes.ValueKind == JsonValueKind.Array )
		{
			foreach( JsonElement n in rawNodes.EnumerateArray() )
			{
				if( n.ValueKind != JsonValueKind.Object || JsonInt( n, "id" ) is not int id )
					continue;
				nodes.Add( new GraphNode(
					id,
					JsonText( n, "name" ) ?? "",
					( JsonText( n, "ext" ) ?? "" ).ToLowerInvariant(),
					JsonLong( n, "size" ),
					JsonText( n, "category" ) ?? "",
					JsonInt( n, "version_id" ) ?? 0,
					JsonBool( n, "deleted" ),
					JsonBool( n, "checked_out" ),
					JsonText( n, "path" ) ?? "" )
				{
					CheckoutUser = JsonText( n, "checkout_user" ) ?? "",
					TypeName = JsonText( n, "type" ) ?? "",
					Modified = JsonText( n, "modified" ) ?? "",
					Versions = JsonInt( n, "versions" ) ?? 0,
				} );
			}
		}

		List<GraphEdge> edges = [];
		if( reply.TryGetProperty( "edges", out JsonElement rawEdges ) && rawEdges.ValueKind == JsonValueKind.Array )
		{
			foreach( JsonElement pair in rawEdges.EnumerateArray() )
			{
				if( pair.ValueKind == JsonValueKind.Array
					&& pair.GetArrayLength() == 2
					&& AsJsonInt( pair[ 0 ] ) is int parent
					&& AsJsonInt( pair[ 1 ] ) is int child )
				{
					edges.Add( new GraphEdge( parent, child ) );
				}
			}
		}

		List<int> roots = [];
		if( reply.TryGetProperty( "roots", out JsonElement rawRoots ) && rawRoots.ValueKind == JsonValueKind.Array )
		{
			foreach( JsonElement item in rawRoots.EnumerateArray() )
			{
				if( AsJsonInt( item ) is int id )
					roots.Add( id );
			}
		}

		bool truncated = reply.TryGetProperty( "truncated", out JsonElement truncEl ) && truncEl.ValueKind == JsonValueKind.True;
		return new DependencyGraph( roots, nodes, edges, truncated );
	}

	/// <summary>Builds a <see cref="DependencyGraph"/> from a dictionary reply; missing or malformed parts are left out.</summary>
	public static DependencyGraph Parse( IReadOnlyDictionary<string, object?> reply )
	{
		ArgumentNullException.ThrowIfNull( reply );

		List<GraphNode> nodes = [];
		if( reply.GetValueOrDefault( "nodes" ) is IEnumerable<object?> rawNodes )
		{
			foreach( object? row in rawNodes )
			{
				if( row is not IReadOnlyDictionary<string, object?> n || DictInt( n, "id" ) is not int id )
					continue;
				nodes.Add( new GraphNode(
					id,
					DictText( n, "name" ) ?? "",
					( DictText( n, "ext" ) ?? "" ).ToLowerInvariant(),
					DictLong( n, "size" ),
					DictText( n, "category" ) ?? "",
					DictInt( n, "version_id" ) ?? 0,
					DictBool( n, "deleted" ),
					DictBool( n, "checked_out" ),
					DictText( n, "path" ) ?? "" )
				{
					CheckoutUser = DictText( n, "checkout_user" ) ?? "",
					TypeName = DictText( n, "type" ) ?? "",
					Modified = DictText( n, "modified" ) ?? "",
					Versions = DictInt( n, "versions" ) ?? 0,
				} );
			}
		}

		List<GraphEdge> edges = [];
		if( reply.GetValueOrDefault( "edges" ) is IEnumerable<object?> rawEdges )
		{
			foreach( object? pair in rawEdges )
			{
				if( pair is IList<object?> { Count: 2 } p
					&& AsObjInt( p[ 0 ] ) is int parent
					&& AsObjInt( p[ 1 ] ) is int child )
				{
					edges.Add( new GraphEdge( parent, child ) );
				}
			}
		}

		return new DependencyGraph( DictIds( reply.GetValueOrDefault( "roots" ) ), nodes, edges, reply.GetValueOrDefault( "truncated" ) is true );
	}

	private static string? JsonText( JsonElement obj, string key )
		=> obj.TryGetProperty( key, out JsonElement el ) && el.ValueKind == JsonValueKind.String
			? el.GetString()
			: null;

	private static int? JsonInt( JsonElement obj, string key )
		=> obj.TryGetProperty( key, out JsonElement el ) ? AsJsonInt( el ) : null;

	private static long JsonLong( JsonElement obj, string key )
	{
		if( !obj.TryGetProperty( key, out JsonElement el ) || el.ValueKind != JsonValueKind.Number )
			return 0;
		if( el.TryGetInt64( out long l ) )
			return l;
		return el.TryGetDouble( out double d ) ? (long)d : 0;
	}

	private static bool JsonBool( JsonElement obj, string key )
		=> obj.TryGetProperty( key, out JsonElement el ) && el.ValueKind == JsonValueKind.True;

	private static int? AsJsonInt( JsonElement el )
	{
		if( el.ValueKind != JsonValueKind.Number )
			return null;
		if( el.TryGetInt32( out int i ) )
			return i;
		if( el.TryGetInt64( out long l ) && l is >= int.MinValue and <= int.MaxValue )
			return (int)l;
		return null;
	}

	private static string? DictText( IReadOnlyDictionary<string, object?> dict, string key )
		=> dict.GetValueOrDefault( key ) switch
		{
			string s => s,
			false or null => null,
			object o => Convert.ToString( o, CultureInfo.InvariantCulture ),
		};

	private static int? DictInt( IReadOnlyDictionary<string, object?> dict, string key )
		=> AsObjInt( dict.GetValueOrDefault( key ) );

	private static long DictLong( IReadOnlyDictionary<string, object?> dict, string key )
		=> dict.GetValueOrDefault( key ) switch
		{
			long l => l,
			int i => i,
			double d => (long)d,
			float f => (long)f,
			decimal m => (long)m,
			_ => 0L,
		};

	private static bool DictBool( IReadOnlyDictionary<string, object?> dict, string key )
		=> dict.GetValueOrDefault( key ) is true;

	private static int? AsObjInt( object? value ) => value switch
	{
		int i => i,
		long l when l is >= int.MinValue and <= int.MaxValue => (int)l,
		double d when d is >= int.MinValue and <= int.MaxValue => (int)d,
		decimal m when m is >= int.MinValue and <= int.MaxValue => (int)m,
		_ => null,
	};

	private static IReadOnlyList<int> DictIds( object? value )
	{
		if( value is not IEnumerable<object?> seq )
			return [];
		List<int> ids = [];
		foreach( object? item in seq )
		{
			if( AsObjInt( item ) is int id )
				ids.Add( id );
		}
		return ids;
	}
}
