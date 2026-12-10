using System.Globalization;

using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace HackPDM.Adapters.Mcp;

public sealed class McpResourceHandler(
	PdmAdapterHost host,
	PdmExecutionPolicy serverPolicy,
	string transportName = "mcp" )
{
	public const string SessionStatusUri = "wyrmpdm://session/status";
	public const string VaultTreeUri = "wyrmpdm://vault/tree";
	public const string DirectoryEntriesTemplate = "wyrmpdm://vault/directories/{directoryId}/entries";
	public const string EntryHistoryTemplate = "wyrmpdm://vault/entries/{entryId}/history";
	public const string EntryPropertiesTemplate = "wyrmpdm://vault/entries/{entryId}/properties";
	public const string VersionPreviewTemplate = "wyrmpdm://vault/versions/{versionId}/preview";
	public const string EntryGraphTemplate = "wyrmpdm://vault/entries/{entryId}/graph";

	private readonly PdmAdapterHost _host = host ?? throw new ArgumentNullException( nameof( host ) );
	private readonly PdmExecutionPolicy _serverPolicy = serverPolicy ?? throw new ArgumentNullException( nameof( serverPolicy ) );
	private readonly string _transportName = string.IsNullOrWhiteSpace( transportName ) ? "mcp" : transportName;

	public ValueTask<ListResourcesResult> ListResourcesAsync(
		RequestContext<ListResourcesRequestParams> context,
		CancellationToken ct )
	{
		return ValueTask.FromResult( new ListResourcesResult {
			Resources =
			[
				new Resource
				{
					Uri = SessionStatusUri,
					Name = "session_status",
					Title = "PDM Session Status",
					Description = "Current authenticated PDM session, node, and vault root.",
					MimeType = "application/json",
				},
				new Resource
				{
					Uri = VaultTreeUri,
					Name = "vault_tree",
					Title = "Vault Directory Tree",
					Description = "Odoo PDM vault directory hierarchy.",
					MimeType = "application/json",
				},
			],
		} );
	}

	public ValueTask<ListResourceTemplatesResult> ListResourceTemplatesAsync(
		RequestContext<ListResourceTemplatesRequestParams> context,
		CancellationToken ct )
	{
		List<ResourceTemplate> templates =
		[
			new ResourceTemplate
			{
				UriTemplate = DirectoryEntriesTemplate,
				Name = "directory_entries",
				Title = "Directory Entries",
				Description = "Lists entries in a PDM directory.",
				MimeType = "application/json",
			},
			new ResourceTemplate
			{
				UriTemplate = EntryHistoryTemplate,
				Name = "entry_history",
				Title = "Entry Version History",
				Description = "Version history for a PDM entry.",
				MimeType = "application/json",
			},
			new ResourceTemplate
			{
				UriTemplate = EntryPropertiesTemplate,
				Name = "entry_properties",
				Title = "Entry Properties",
				Description = "Metadata properties for a PDM entry.",
				MimeType = "application/json",
			},
			new ResourceTemplate
			{
				UriTemplate = VersionPreviewTemplate,
				Name = "version_preview",
				Title = "Version Preview Image",
				Description = "Binary preview thumbnail image for a version.",
				MimeType = "image/png",
			},
		];

		if( this._host.Catalog.TryGet( "pdm.dependency_graph", out _ ) ) {
			templates.Add( new ResourceTemplate {
				UriTemplate = EntryGraphTemplate,
				Name = "entry_dependency_graph",
				Title = "Entry Dependency Graph",
				Description = "Recursive parent/child dependency graph for an entry (supports ?direction=Children|Parents|Both).",
				MimeType = "application/json",
			} );
		}

		return ValueTask.FromResult( new ListResourceTemplatesResult {
			ResourceTemplates = templates,
		} );
	}

	public async ValueTask<ReadResourceResult> ReadResourceAsync(
		RequestContext<ReadResourceRequestParams> context,
		CancellationToken ct )
	{
		string? rawUri = context.Params?.Uri;
		if( string.IsNullOrWhiteSpace( rawUri )
			|| !Uri.TryCreate( rawUri, UriKind.Absolute, out Uri? uri )
			|| !string.Equals( uri.Scheme, "wyrmpdm", StringComparison.OrdinalIgnoreCase ) ) {
			throw new McpProtocolException( $"Invalid wyrmpdm resource URI '{rawUri}'.", ModelContextProtocol.McpErrorCode.InvalidParams );
		}

		string principal = context.User?.Identity?.Name ?? "mcp-client";
		PdmCallContext callContext = AdapterCallContextFactory.Create( this._transportName, principal, this._serverPolicy );
		using IDisposable callScope = this._host.CallContext.Push( callContext );

		string hostName = uri.Host.ToLowerInvariant();
		string[] segments = uri.AbsolutePath.Split( '/', StringSplitOptions.RemoveEmptyEntries );

		if( hostName == "session" && segments.Length == 1 && segments[ 0 ].Equals( "status", StringComparison.OrdinalIgnoreCase ) ) {
			this.AuthorizeOperation( "pdm.session_status", callContext );
			SessionStatusDto dto = Unwrap( await this._host.Reads.GetSessionStatusAsync( ct ).ConfigureAwait( false ), rawUri );
			return TextResult( rawUri, McpJsonSerialization.Serialize( dto ) );
		}

		if( hostName == "vault" && segments.Length == 1 && segments[ 0 ].Equals( "tree", StringComparison.OrdinalIgnoreCase ) ) {
			this.AuthorizeOperation( "pdm.directory_tree", callContext );
			DirectoryTreeNodeDto dto = Unwrap( await this._host.Reads.GetDirectoryTreeAsync( new DirectoryTreeQuery(), null, ct ).ConfigureAwait( false ), rawUri );
			return TextResult( rawUri, McpJsonSerialization.Serialize( dto ) );
		}

		if( hostName == "vault"
			&& segments.Length == 3
			&& segments[ 0 ].Equals( "directories", StringComparison.OrdinalIgnoreCase )
			&& segments[ 2 ].Equals( "entries", StringComparison.OrdinalIgnoreCase )
			&& int.TryParse( segments[ 1 ], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dirId ) ) {
			this.AuthorizeOperation( "pdm.list_entries", callContext );
			EntryListPageDto dto = Unwrap( await this._host.Reads.ListDirectoryEntriesAsync( new ListEntriesQuery( dirId ), null, ct ).ConfigureAwait( false ), rawUri );
			return TextResult( rawUri, McpJsonSerialization.Serialize( dto ) );
		}

		if( hostName == "vault"
			&& segments.Length == 3
			&& segments[ 0 ].Equals( "entries", StringComparison.OrdinalIgnoreCase )
			&& int.TryParse( segments[ 1 ], NumberStyles.Integer, CultureInfo.InvariantCulture, out int entryId ) ) {
			string facet = segments[ 2 ].ToLowerInvariant();
			switch( facet ) {
				case "history": {
					this.AuthorizeOperation( "pdm.entry_details", callContext );
					IReadOnlyList<VersionHistoryDto> dto = Unwrap( await this._host.Reads.GetEntryHistoryAsync( new EntryDetailQuery( entryId ), ct ).ConfigureAwait( false ), rawUri );
					return TextResult( rawUri, McpJsonSerialization.Serialize( dto ) );
				}
				case "properties": {
					this.AuthorizeOperation( "pdm.entry_details", callContext );
					IReadOnlyList<VersionPropertyDto> dto = Unwrap( await this._host.Reads.GetEntryPropertiesAsync( new EntryDetailQuery( entryId ), ct ).ConfigureAwait( false ), rawUri );
					return TextResult( rawUri, McpJsonSerialization.Serialize( dto ) );
				}
				case "graph": {
					this.AuthorizeOperation( "pdm.dependency_graph", callContext );
					GraphDirection dir = ParseDirectionQuery( uri.Query );
					DependencyGraph dto = Unwrap( await this._host.Graph.LoadAsync( [ entryId ], dir, ct ).ConfigureAwait( false ), rawUri );
					return TextResult( rawUri, McpJsonSerialization.Serialize( dto ) );
				}
			}
		}

		if( hostName == "vault"
			&& segments.Length == 3
			&& segments[ 0 ].Equals( "versions", StringComparison.OrdinalIgnoreCase )
			&& segments[ 2 ].Equals( "preview", StringComparison.OrdinalIgnoreCase )
			&& int.TryParse( segments[ 1 ], NumberStyles.Integer, CultureInfo.InvariantCulture, out int versionId ) ) {
			this.AuthorizeOperation( "pdm.get_preview", callContext );
			PreviewImageDto? preview = Unwrap( await this._host.Reads.GetPreviewImageAsync( new PreviewImageQuery( VersionId: versionId ), ct ).ConfigureAwait( false ), rawUri );
			if( preview is null || preview.ImageBytes.Length == 0 ) {
				throw new McpProtocolException( $"Preview image not found for version {versionId}.", ModelContextProtocol.McpErrorCode.ResourceNotFound );
			}

			return new ReadResourceResult {
				Contents = [ BlobResourceContents.FromBytes( preview.ImageBytes, rawUri, preview.MimeType ) ],
			};
		}

		throw new McpProtocolException( $"Resource not found: '{rawUri}'.", ModelContextProtocol.McpErrorCode.ResourceNotFound );
	}

	private void AuthorizeOperation( string operationName, PdmCallContext callContext )
	{
		if( !this._host.Catalog.TryGet( operationName, out OperationDescriptor descriptor ) ) {
			throw new McpProtocolException( $"Resource operation '{operationName}' is not enabled.", ModelContextProtocol.McpErrorCode.ResourceNotFound );
		}

		PdmResult auth = PdmPolicyCommandGuard.Authorize( this._host.PolicyGate, descriptor, callContext, this._host.Session );
		if( !auth.IsSuccess ) {
			throw new McpProtocolException(
				PdmErrorCatalog.SanitizeMessage( auth.Error ),
				ModelContextProtocol.McpErrorCode.InvalidRequest );
		}
	}

	private static T Unwrap<T>( PdmResult<T> result, string uri )
	{
		if( result.IsSuccess ) {
			return result.Value!;
		}

		ModelContextProtocol.McpErrorCode code = result.Error?.Code == PdmErrorCode.NotFound
			? ModelContextProtocol.McpErrorCode.ResourceNotFound
			: ModelContextProtocol.McpErrorCode.InternalError;
		throw new McpProtocolException( $"{uri}: {PdmErrorCatalog.SanitizeMessage( result.Error )}", code );
	}

	private static ReadResourceResult TextResult( string uri, string json )
	{
		return new ReadResourceResult {
			Contents =
			[
				new TextResourceContents
				{
					Uri = uri,
					MimeType = "application/json",
					Text = json,
				},
			],
		};
	}

	private static GraphDirection ParseDirectionQuery( string query )
	{
		if( string.IsNullOrWhiteSpace( query ) ) {
			return GraphDirection.Both;
		}

		string trimmed = query.TrimStart( '?' );
		foreach( string pair in trimmed.Split( '&', StringSplitOptions.RemoveEmptyEntries ) ) {
			string[] kv = pair.Split( '=', 2 );
			if( kv.Length == 2
				&& string.Equals( kv[ 0 ], "direction", StringComparison.OrdinalIgnoreCase )
				&& Enum.TryParse( Uri.UnescapeDataString( kv[ 1 ] ), ignoreCase: true, out GraphDirection dir ) ) {
				return dir;
			}
		}
		return GraphDirection.Both;
	}
}