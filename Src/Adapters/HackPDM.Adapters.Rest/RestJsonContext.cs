using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using HackPDM.Adapters.Common;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

namespace HackPDM.Adapters.Rest;

public sealed record RestAcceptedOperationDto(
	string OperationId,
	string OperationName,
	OperationJobStatus Status,
	string StatusUrl,
	string EventsUrl );

public sealed record RestOperationSnapshotDto(
	string OperationId,
	string OperationName,
	string CallId,
	string CallerPrincipal,
	string Transport,
	OperationJobStatus Status,
	DateTimeOffset StartedAtUtc,
	DateTimeOffset? CompletedAtUtc,
	PdmProgressEvent? LatestProgress,
	PdmError? Error,
	JsonElement? Outcome )
{
	public static RestOperationSnapshotDto FromSnapshot( OperationJobSnapshot snapshot )
	{
		JsonElement? outcomeElement = null;
		if( snapshot.Outcome is not null )
		{
			if( snapshot.Outcome is JsonElement je )
			{
				outcomeElement = je;
			}
			else if( RestJsonSerialization.TrySerializeToElement( snapshot.Outcome, out JsonElement serialized ) )
			{
				outcomeElement = serialized;
			}
		}

		return new RestOperationSnapshotDto(
			snapshot.OperationId,
			snapshot.OperationName,
			snapshot.CallId,
			snapshot.CallerPrincipal,
			snapshot.Transport,
			snapshot.Status,
			snapshot.StartedAtUtc,
			snapshot.CompletedAtUtc,
			snapshot.LatestProgress,
			snapshot.Error,
			outcomeElement );
	}
}

public sealed record RestPartialFailureDto(
	JsonElement? PartialValue,
	PdmError Error );

public sealed record RestOperationActionDto(
	string OperationId,
	string Action,
	OperationJobStatus Status );

[JsonSourceGenerationOptions(
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	UseStringEnumConverter = true,
	GenerationMode = JsonSourceGenerationMode.Default )]
[JsonSerializable( typeof( RestAcceptedOperationDto ) )]
[JsonSerializable( typeof( RestOperationSnapshotDto ) )]
[JsonSerializable( typeof( RestPartialFailureDto ) )]
[JsonSerializable( typeof( RestOperationActionDto ) )]
[JsonSerializable( typeof( OperationJobStatus ) )]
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
[JsonSerializable( typeof( JsonElement ) )]
public sealed partial class RestJsonContext : JsonSerializerContext;

internal static class RestJsonSerialization
{
	public static JsonSerializerOptions Options { get; } = CreateOptions();

	private static JsonSerializerOptions CreateOptions() => new( PdmContractsJsonContext.Default.Options )
	{
		TypeInfoResolver = JsonTypeInfoResolver.Combine(
			PdmContractsJsonContext.Default,
			RestJsonContext.Default ),
	};

	public static bool TrySerializeToElement( object value, out JsonElement element )
	{
		Type runtimeType = value.GetType();
		if( Options.TryGetTypeInfo( runtimeType, out JsonTypeInfo? typeInfo ) )
		{
			element = JsonSerializer.SerializeToElement( value, typeInfo );
			return true;
		}
		element = default;
		return false;
	}

	public static bool TrySerializeToElement<T>( T value, out JsonElement element )
	{
		if( Options.TryGetTypeInfo( typeof( T ), out JsonTypeInfo? typeInfo ) && typeInfo is JsonTypeInfo<T> typed )
		{
			element = JsonSerializer.SerializeToElement( value, typed );
			return true;
		}
		element = default;
		return false;
	}
}
