using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using System.Windows.Input;

using HackPDM.Core.Contracts;
using HackPDM.Core.Odoo;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>
/// Converts typed PDM contracts (via <see cref="PdmContractsJsonContext"/>), command results,
/// and live view-model values into JSON without placing WinUI reflection inside Core.
/// </summary>
public static class AutomationValueSerializer
{
	public static JsonSerializerOptions Options { get; } = CreateOptions();

	public sealed record SnapshotLimits( int MaxDepth = 6, int MaxItems = 500, int MaxStringLength = 64 * 1024, int MaxBytes = 0 )
	{
		public static SnapshotLimits Default { get; } = new();
		public static SnapshotLimits Shallow { get; } = new( MaxDepth: 2, MaxItems: 50, MaxStringLength: 4096 );
	}

	private static readonly ConcurrentDictionary<Type, PropertyInfo[]> PropertyCache = new();
	private static readonly JsonNode NotScalar = JsonValue.Create( 0 )!;
	private static readonly HashSet<Type> ScalarTypes =
	[
		typeof( string ), typeof( decimal ), typeof( DateTime ), typeof( DateTimeOffset ),
		typeof( TimeSpan ), typeof( Guid ), typeof( Uri ), typeof( Version ),
	];
	private static readonly Type[] OpaqueBaseTypes =
	[
		typeof( DependencyObject ), typeof( Window ), typeof( DispatcherQueue ), typeof( DispatcherQueueTimer ),
		typeof( Delegate ), typeof( ICommand ), typeof( MemberInfo ), typeof( Stream ),
		typeof( Task ), typeof( CancellationTokenSource ), typeof( WaitHandle ),
		typeof( CancellationToken ), typeof( IntPtr ), typeof( UIntPtr ), typeof( Assembly ),
		typeof( Regex ),
	];
	private static readonly HashSet<Assembly> OpaqueAssemblies =
	[
		typeof( DependencyObject ).Assembly,
		typeof( Window ).Assembly,
		typeof( DispatcherQueue ).Assembly,
	];

	private static JsonSerializerOptions CreateOptions()
	{
		JsonSerializerOptions options = new( JsonSerializerDefaults.Web )
		{
			WriteIndented = false,
			ReferenceHandler = ReferenceHandler.IgnoreCycles,
			DefaultIgnoreCondition = JsonIgnoreCondition.Never,
			NumberHandling = JsonNumberHandling.AllowReadingFromString,
			MaxDepth = 64,
		};
		options.Converters.Add( new JsonStringEnumConverter() );
		options.MakeReadOnly( populateMissingResolver: true );
		return options;
	}

	public static JsonNode? ToNode( object? value, SnapshotLimits? limits = null )
		=> Walk( value, 0, limits ?? SnapshotLimits.Default, new( ReferenceEqualityComparer.Instance ) );

	public static string Serialize( object? value, SnapshotLimits? limits = null )
		=> ToNode( value, limits )?.ToJsonString( Options ) ?? "null";

	public static JsonArray ToJsonArray( IEnumerable<JsonNode?> nodes ) => [ .. nodes ];

	public static JsonArray ToValueArray<T>( IEnumerable<T> values )
		=> [ .. values.Select( static v => (JsonNode?)JsonValue.Create( v ) ) ];

	public static bool IsScalar( Type type )
	{
		type = Nullable.GetUnderlyingType( type ) ?? type;
		return type.IsPrimitive || type.IsEnum || ScalarTypes.Contains( type );
	}

	public static bool IsOpaque( Type type )
		=> OpaqueAssemblies.Contains( type.Assembly )
			|| Array.Exists( OpaqueBaseTypes, b => b.IsAssignableFrom( type ) );

	private static JsonNode? Walk( object? value, int depth, SnapshotLimits limits, HashSet<object> visiting )
	{
		if( value is null )
			return null;
		JsonNode? known = TryWalkKnown( value, limits );
		if( !ReferenceEquals( known, NotScalar ) )
			return known;

		Type type = value.GetType();
		if( IsOpaque( type ) )
			return $"<{type.Name}>";

		if( PdmContractsJsonContext.Default.GetTypeInfo( type ) is JsonTypeInfo contractInfo )
			return JsonSerializer.SerializeToNode( value, contractInfo );

		if( depth >= limits.MaxDepth )
			return value is IEnumerable and not IDictionary ? "<…>" : SafeToString( value );
		if( !type.IsValueType && !visiting.Add( value ) )
			return "<cycle>";

		try
		{
			return value switch
			{
				IDictionary dict => WalkDictionary( dict, depth + 1, limits, visiting ),
				IEnumerable items => WalkSequence( items, depth + 1, limits, visiting ),
				ITuple tuple when type.IsValueType => WalkValueTuple( value, type, tuple, depth + 1, limits, visiting ),
				_ => WalkObject( value, type, depth + 1, limits, visiting ),
			};
		}
		finally
		{
			if( !type.IsValueType )
				visiting.Remove( value );
		}
	}

	private static JsonNode? TryWalkKnown( object value, SnapshotLimits limits ) => value switch
	{
		JsonNode node => node.DeepClone(),
		JsonElement element => element.ValueKind is JsonValueKind.Undefined ? null : JsonNode.Parse( element.GetRawText() ),
		JsonDocument doc => JsonNode.Parse( doc.RootElement.GetRawText() ),
		string s => s.Length > limits.MaxStringLength ? $"{s[ ..limits.MaxStringLength ]}… ({s.Length} chars)" : s,
		bool b => b,
		char or Enum or Guid or Uri or Version => value.ToString(),
		ulong ul => JsonValue.Create( (decimal)ul ),
		int or long or short or byte or sbyte or uint or ushort => JsonValue.Create( Convert.ToInt64( value, CultureInfo.InvariantCulture ) ),
		float f => float.IsFinite( f ) ? JsonValue.Create( f ) : f.ToString( CultureInfo.InvariantCulture ),
		double dbl => double.IsFinite( dbl ) ? JsonValue.Create( dbl ) : dbl.ToString( CultureInfo.InvariantCulture ),
		decimal dec => dec,
		DateTime dt => dt.ToString( "O", CultureInfo.InvariantCulture ),
		DateTimeOffset dto => dto.ToString( "O", CultureInfo.InvariantCulture ),
		TimeSpan ts => ts.ToString( "c", CultureInfo.InvariantCulture ),
		FileSystemInfo fsi => fsi.FullName,
		byte[] bytes => limits.MaxBytes > 0 && bytes.Length <= limits.MaxBytes
			? Convert.ToBase64String( bytes )
			: $"<{bytes.Length} bytes>",
		Type t => t.FullName ?? t.Name,
		Exception ex => new JsonObject { [ "type" ] = ex.GetType().Name, [ "message" ] = ex.Message },
		_ => NotScalar,
	};

	private static JsonObject WalkDictionary( IDictionary dict, int nextDepth, SnapshotLimits limits, HashSet<object> visiting )
	{
		JsonObject obj = [];
		int n = 0;
		foreach( DictionaryEntry entry in dict )
		{
			if( n++ >= limits.MaxItems )
			{
				obj[ "…" ] = $"{dict.Count - limits.MaxItems} more";
				break;
			}
			string key = Convert.ToString( entry.Key, CultureInfo.InvariantCulture ) ?? "";
			obj[ key ] = Walk( entry.Value, nextDepth, limits, visiting );
		}
		return obj;
	}

	private static JsonArray WalkSequence( IEnumerable items, int nextDepth, SnapshotLimits limits, HashSet<object> visiting )
	{
		JsonArray array = [];
		int n = 0;
		int? total = items is ICollection col ? col.Count : null;
		foreach( object? item in items )
		{
			if( n++ >= limits.MaxItems )
			{
				array.Add( total is int t ? $"… {t - limits.MaxItems} more" : "… more" );
				break;
			}
			array.Add( Walk( item, nextDepth, limits, visiting ) );
		}
		return array;
	}

	private static JsonObject WalkValueTuple(
		object value, Type type, ITuple tuple, int nextDepth, SnapshotLimits limits, HashSet<object> visiting )
	{
		JsonObject obj = [];
		FieldInfo[] fields = type.GetFields( BindingFlags.Public | BindingFlags.Instance );
		if( fields.Length > 0 )
		{
			foreach( FieldInfo field in fields )
				obj[ field.Name ] = Walk( field.GetValue( value ), nextDepth, limits, visiting );
		}
		else
		{
			for( int i = 0; i < tuple.Length; i++ )
				obj[ $"Item{i + 1}" ] = Walk( tuple[ i ], nextDepth, limits, visiting );
		}
		return obj;
	}

	private static JsonNode WalkObject( object value, Type type, int nextDepth, SnapshotLimits limits, HashSet<object> visiting )
	{
		JsonObject result = [];
		foreach( PropertyInfo prop in PropertiesOf( type ) )
		{
			if( IsOpaque( prop.PropertyType ) )
				continue;
			object? propValue;
			try
			{
				propValue = prop.GetValue( value );
			}
			catch( Exception ex )
			{
				result[ prop.Name ] = $"<error: {( ex.InnerException ?? ex ).Message}>";
				continue;
			}
			result[ prop.Name ] = Walk( propValue, nextDepth, limits, visiting );
		}
		return result.Count == 0 ? SafeToString( value ) : result;
	}

	public static PropertyInfo[] PropertiesOf( Type type )
		=> PropertyCache.GetOrAdd( type, static t => t
			.GetProperties( BindingFlags.Public | BindingFlags.Instance )
			.Where( static p => p.CanRead
				&& p.GetIndexParameters().Length == 0
				&& p.GetMethod is { IsPublic: true }
				&& p.GetCustomAttribute<JsonIgnoreAttribute>() is not { Condition: JsonIgnoreCondition.Always } )
			.OrderBy( static p => p.Name, StringComparer.Ordinal )
			.ToArray() );

	private static string SafeToString( object value )
		=> AutomationSafe.TryGet( () => value.ToString() ) ?? value.GetType().Name;

	public static object? ConvertTo( JsonElement value, Type target )
	{
		Type underlying = Nullable.GetUnderlyingType( target ) ?? target;
		if( value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined )
			return target.IsValueType && Nullable.GetUnderlyingType( target ) is null ? Activator.CreateInstance( target ) : null;
		if( underlying.IsEnum )
		{
			return value.ValueKind == JsonValueKind.Number
				? Enum.ToObject( underlying, value.GetInt64() )
				: Enum.Parse( underlying, value.GetString() ?? "", ignoreCase: true );
		}
		if( underlying == typeof( object ) )
			return OdooValues.FromJson( value );
		if( underlying == typeof( string ) && value.ValueKind != JsonValueKind.String )
			return value.GetRawText();
		if( PdmContractsJsonContext.Default.GetTypeInfo( target ) is JsonTypeInfo contractInfo )
			return value.Deserialize( contractInfo );
		return value.Deserialize( target, Options );
	}
}
