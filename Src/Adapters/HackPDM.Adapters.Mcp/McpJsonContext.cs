using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

namespace HackPDM.Adapters.Mcp;

public sealed record McpErrorPayload(
	string Code,
	PdmErrorCode PdmErrorCode,
	string Message,
	string? Target = null,
	bool IsRetryable = false,
	IReadOnlyDictionary<string, string>? Details = null,
	IReadOnlyList<PdmItemError>? ItemErrors = null,
	JsonElement? PartialValue = null );

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	UseStringEnumConverter = true,
	GenerationMode = JsonSourceGenerationMode.Default )]
[JsonSerializable( typeof( McpErrorPayload ) )]
[JsonSerializable( typeof( PdmError ) )]
[JsonSerializable( typeof( PdmItemError ) )]
[JsonSerializable( typeof( PdmResult ) )]
[JsonSerializable( typeof( DependencyGraph ) )]
[JsonSerializable( typeof( GraphNode ) )]
[JsonSerializable( typeof( GraphEdge ) )]
[JsonSerializable( typeof( GraphDirection ) )]
[JsonSerializable( typeof( IReadOnlyList<DirectorySummaryDto> ) )]
[JsonSerializable( typeof( IReadOnlyList<int> ) )]
[JsonSerializable( typeof( IReadOnlyList<VersionHistoryDto> ) )]
[JsonSerializable( typeof( IReadOnlyList<VersionRelationDto> ) )]
[JsonSerializable( typeof( IReadOnlyList<VersionPropertyDto> ) )]
[JsonSerializable( typeof( IReadOnlyDictionary<int, VersionDetailDto> ) )]
[JsonSerializable( typeof( IReadOnlyDictionary<int, EntryDetailsBundleDto> ) )]
[JsonSerializable( typeof( IReadOnlyList<SearchablePropertyDto> ) )]
[JsonSerializable( typeof( IReadOnlyList<OperationDescriptor> ) )]
[JsonSerializable( typeof( JsonElement ) )]
[JsonSerializable( typeof( JsonObject ) )]
[JsonSerializable( typeof( JsonArray ) )]
public sealed partial class McpJsonContext : JsonSerializerContext;

internal static class McpJsonSerialization
{
	public static JsonSerializerOptions Options { get; } = CreateOptions();

	private static JsonSerializerOptions CreateOptions()
	{
		JsonSerializerOptions options = new( PdmContractsJsonContext.Default.Options )
		{
			TypeInfoResolver = JsonTypeInfoResolver.Combine(
				PdmContractsJsonContext.Default,
				McpJsonContext.Default ),
		};
		return options;
	}

	public static string Serialize<T>( T value )
	{
		if( Options.TryGetTypeInfo( typeof( T ), out JsonTypeInfo? typeInfo ) && typeInfo is JsonTypeInfo<T> typed )
			return JsonSerializer.Serialize( value, typed );

		throw new InvalidOperationException( $"No source-generated JsonTypeInfo found for '{typeof( T ).FullName}'." );
	}

	public static JsonElement SerializeToElement<T>( T value )
	{
		if( Options.TryGetTypeInfo( typeof( T ), out JsonTypeInfo? typeInfo ) && typeInfo is JsonTypeInfo<T> typed )
			return JsonSerializer.SerializeToElement( value, typed );

		throw new InvalidOperationException( $"No source-generated JsonTypeInfo found for '{typeof( T ).FullName}'." );
	}

	public static T? DeserializeArguments<T>( IDictionary<string, JsonElement>? arguments )
	{
		if( Options.TryGetTypeInfo( typeof( T ), out JsonTypeInfo? typeInfo ) && typeInfo is JsonTypeInfo<T> typed )
		{
			if( arguments is null || arguments.Count == 0 )
				return JsonSerializer.Deserialize( "{}", typed );

			using MemoryStream ms = new();
			using( Utf8JsonWriter writer = new( ms ) )
			{
				writer.WriteStartObject();
				foreach( KeyValuePair<string, JsonElement> kv in arguments )
				{
					writer.WritePropertyName( kv.Key );
					kv.Value.WriteTo( writer );
				}
				writer.WriteEndObject();
			}
			return JsonSerializer.Deserialize( ms.GetBuffer().AsSpan( 0, (int)ms.Length ), typed );
		}

		throw new InvalidOperationException( $"No source-generated JsonTypeInfo found for '{typeof( T ).FullName}'." );
	}
}
