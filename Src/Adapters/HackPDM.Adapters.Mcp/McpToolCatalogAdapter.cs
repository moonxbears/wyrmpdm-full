using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using ModelContextProtocol.Protocol;

namespace HackPDM.Adapters.Mcp;

public sealed class McpToolCatalogAdapter
{
	private readonly IOperationCatalog _catalog;
	private readonly FrozenDictionary<string, OperationDescriptor> _byToolName;
	private readonly IReadOnlyList<(OperationDescriptor Descriptor, Tool McpTool)> _allTools;

	public McpToolCatalogAdapter( IOperationCatalog catalog )
	{
		ArgumentNullException.ThrowIfNull( catalog );
		_catalog = catalog;

		List<(OperationDescriptor, Tool)> list = [];
		Dictionary<string, OperationDescriptor> map = new( StringComparer.OrdinalIgnoreCase );

		foreach( OperationDescriptor descriptor in catalog.GetAll() )
		{
			Tool tool = BuildTool( descriptor );
			list.Add( (descriptor, tool) );
			map[ tool.Name ] = descriptor;
		}

		_allTools = list;
		_byToolName = map.ToFrozenDictionary( StringComparer.OrdinalIgnoreCase );
	}

	public static string ToMcpToolName( string operationName )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( operationName );
		return operationName.Replace( '.', '_' );
	}

	public static bool IsToolVisible( OperationDescriptor descriptor, PdmExecutionPolicy effectivePolicy )
	{
		ArgumentNullException.ThrowIfNull( descriptor );
		ArgumentNullException.ThrowIfNull( effectivePolicy );

		if( effectivePolicy.DeniedOperations?.Contains( descriptor.Name ) ?? false )
			return false;

		if( effectivePolicy.ReadOnly
			&& ( descriptor.Kind == OperationKind.Mutation
				|| !descriptor.Capabilities.HasFlag( PdmOperationCapabilities.ReadOnly ) ) )
		{
			return false;
		}

		if( !effectivePolicy.AllowDestructive
			&& descriptor.Capabilities.HasFlag( PdmOperationCapabilities.Destructive ) )
		{
			return false;
		}

		return true;
	}

	public IReadOnlyList<Tool> ListVisibleTools( PdmExecutionPolicy effectivePolicy )
	{
		ArgumentNullException.ThrowIfNull( effectivePolicy );
		List<Tool> visible = [];
		foreach( (OperationDescriptor descriptor, Tool tool) in _allTools )
		{
			if( IsToolVisible( descriptor, effectivePolicy ) )
				visible.Add( tool );
		}
		return visible;
	}

	public bool TryResolveOperation( string mcpToolName, out OperationDescriptor descriptor )
	{
		if( string.IsNullOrWhiteSpace( mcpToolName ) )
		{
			descriptor = null!;
			return false;
		}

		if( _byToolName.TryGetValue( mcpToolName, out OperationDescriptor? found ) )
		{
			descriptor = found;
			return true;
		}

		return _catalog.TryGet( mcpToolName, out descriptor );
	}

	public static Tool BuildTool( OperationDescriptor descriptor )
	{
		ArgumentNullException.ThrowIfNull( descriptor );

		PdmOperationCapabilities caps = descriptor.Capabilities;
		return new Tool
		{
			Name = ToMcpToolName( descriptor.Name ),
			Title = descriptor.Title,
			Description = descriptor.Description,
			Annotations = new ToolAnnotations
			{
				Title = descriptor.Title,
				ReadOnlyHint = caps.HasFlag( PdmOperationCapabilities.ReadOnly ),
				DestructiveHint = caps.HasFlag( PdmOperationCapabilities.Destructive ),
				IdempotentHint = caps.HasFlag( PdmOperationCapabilities.Idempotent ),
				OpenWorldHint = caps.HasFlag( PdmOperationCapabilities.OpenWorld ),
			},
			InputSchema = BuildInputSchema( descriptor ),
		};
	}

	public static JsonElement BuildInputSchema( OperationDescriptor descriptor )
	{
		ArgumentNullException.ThrowIfNull( descriptor );

		JsonObject properties = new();
		JsonArray required = [];
		HashSet<string> seenNames = new( StringComparer.OrdinalIgnoreCase );

		foreach( OperationParameterDescriptor param in descriptor.Parameters )
		{
			seenNames.Add( param.Name );
			JsonObject propSchema = BuildParameterSchema( param );
			properties[ param.Name ] = propSchema;
			if( param.Required )
				required.Add( JsonValue.Create( param.Name ) );
		}

		if( descriptor.RequestClrType is { } reqType
			&& PdmContractsJsonContext.Default.GetTypeInfo( reqType ) is JsonTypeInfo typeInfo )
		{
			foreach( JsonPropertyInfo prop in typeInfo.Properties )
			{
				if( !seenNames.Add( prop.Name ) )
					continue;

				properties[ prop.Name ] = BuildPropertySchemaFromTypeInfo( prop );
			}
		}

		JsonObject root = new()
		{
			[ "type" ] = "object",
			[ "properties" ] = properties,
		};

		if( required.Count > 0 )
			root[ "required" ] = required;

		return JsonSerializer.SerializeToElement( root, McpJsonContext.Default.JsonObject );
	}

	private static JsonObject BuildParameterSchema( OperationParameterDescriptor param )
	{
		JsonObject schema = new();

		switch( param.TypeName.Trim().ToLowerInvariant() )
		{
			case "string":
				schema[ "type" ] = "string";
				break;
			case "integer":
				schema[ "type" ] = "integer";
				break;
			case "boolean":
				schema[ "type" ] = "boolean";
				break;
			case "integer[]":
				schema[ "type" ] = "array";
				schema[ "items" ] = new JsonObject { [ "type" ] = "integer" };
				break;
			case "string[]":
				schema[ "type" ] = "array";
				schema[ "items" ] = new JsonObject { [ "type" ] = "string" };
				break;
			default:
				schema[ "type" ] = "object";
				break;
		}

		if( !string.IsNullOrWhiteSpace( param.Description ) )
			schema[ "description" ] = param.Description;

		if( param.Minimum is int min )
			schema[ "minimum" ] = min;

		if( param.Maximum is int max )
			schema[ "maximum" ] = max;

		if( param.AllowedValues is { Count: > 0 } allowed )
		{
			JsonArray enumArr = [];
			foreach( string v in allowed )
				enumArr.Add( JsonValue.Create( v ) );
			schema[ "enum" ] = enumArr;
		}

		if( !string.IsNullOrWhiteSpace( param.DefaultJson ) )
		{
			try
			{
				schema[ "default" ] = JsonNode.Parse( param.DefaultJson );
			}
			catch( JsonException )
			{
			}
		}

		return schema;
	}

	private static JsonObject BuildPropertySchemaFromTypeInfo( JsonPropertyInfo prop )
	{
		Type clrType = Nullable.GetUnderlyingType( prop.PropertyType ) ?? prop.PropertyType;
		JsonObject schema = new();

		if( clrType == typeof( string ) )
		{
			schema[ "type" ] = "string";
		}
		else if( clrType == typeof( int ) || clrType == typeof( long ) )
		{
			schema[ "type" ] = "integer";
		}
		else if( clrType == typeof( bool ) )
		{
			schema[ "type" ] = "boolean";
		}
		else if( clrType == typeof( byte[] ) )
		{
			schema[ "type" ] = "string";
			schema[ "format" ] = "byte";
		}
		else if( clrType.IsEnum )
		{
			schema[ "type" ] = "string";
			JsonArray enumValues = [];
			foreach( string name in Enum.GetNames( clrType ) )
				enumValues.Add( JsonValue.Create( name ) );
			schema[ "enum" ] = enumValues;
		}
		else if( typeof( IEnumerable<int> ).IsAssignableFrom( clrType ) )
		{
			schema[ "type" ] = "array";
			schema[ "items" ] = new JsonObject { [ "type" ] = "integer" };
		}
		else if( typeof( IEnumerable<string> ).IsAssignableFrom( clrType ) )
		{
			schema[ "type" ] = "array";
			schema[ "items" ] = new JsonObject { [ "type" ] = "string" };
		}
		else
		{
			schema[ "type" ] = "object";
		}

		return schema;
	}
}
