using System.Text.Json;
using System.Text.Json.Nodes;

using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Odoo;
using HackPDM.Core.Pdm;
using HackPDM.Core.Primitives;
using HackPDM.Core.Queries;
using HackPDM.Core.Services;

namespace HackPDM.Adapters.AutomationBridge;

public static partial class PdmAutomationCommands
{
	public enum GraphDirectionArg
	{
		Children,
		Parents,
		Both,
	}

	private static readonly (int MinLen, int Offset, byte B0, byte B1, string Mime)[] ImageSignatures =
	[
		(4, 0, 0x89, 0x50, "image/png"),
		(3, 0, 0xFF, 0xD8, "image/jpeg"),
		(2, 0, 0x42, 0x4D, "image/bmp"),
		(3, 0, 0x47, 0x49, "image/gif"),
		(12, 8, 0x57, 0x45, "image/webp"),
	];

	private static void RegisterSession( AutomationRegistry r, PdmAutomationServices services )
	{
		CommandGroup session = r.Group( "session", Read );

		session.Add( "status", "Session status",
			"Whether the client is signed in to Odoo, as whom, against which server/database, the workstation node, the vault root, and recent status messages.",
			static s => s.Integer(
				"messages", "How many recent status messages to include", @default: 20, minimum: 0, maximum: 200 ),
			async ( a, _, token ) =>
			{
				int messages = a.Int( "messages", 20 );
				PdmSessionSnapshot snap = services.Session.Current;
				SessionStatusDto? status = ( await services.Reads.GetSessionStatusAsync( token ).ConfigureAwait( false ) )
					is { IsSuccess: true, Value: { } s } ? s : null;
				LookupTablesDto? lookups = snap.IsAuthenticated
					&& await services.Reads.GetLookupTablesAsync( new LookupTablesQuery( ForceReload: false ), token ).ConfigureAwait( false )
					is { IsSuccess: true, Value: { } l } ? l : null;

				ISettingsProvider? settings = services.Settings;
				return new
				{
					loggedIn = snap.IsAuthenticated,
					account = services.LoginSession?.Account ?? snap.Username,
					uid = snap.UserId,
					server = new
					{
						url = snap.OdooUrl,
						address = settings?.Get<string>( nameof( OdooConnectionSettings.OdooAddress ) ),
						port = settings?.Get<string>( nameof( OdooConnectionSettings.OdooPort ) ),
						https = settings?.Get( nameof( OdooConnectionSettings.OdooUseHttps ), true ) ?? true,
						database = snap.Database,
						user = snap.Username,
					},
					versionMismatch = snap.VersionMismatchMessage,
					node = snap.NodeId is int nid ? new { id = nid, name = snap.NodeName } : null,
					rootDirectory = snap.RootDirectoryId is int rid ? new { id = rid, name = "root" } : null,
					vault = snap.VaultRootPath,
					isPdmAdmin = status?.IsPdmAdmin ?? snap.IsPdmAdmin,
					credentialStoreDegraded = status?.CredentialStoreDegraded ?? snap.CredentialStoreDegraded,
					clientVersion = ClientUpdate.CurrentText,
					lookups = new
					{
						types = lookups?.FileTypes.Count ?? 0,
						categories = lookups?.Categories.Count ?? 0,
						properties = lookups?.Properties.Count ?? 0,
						filters = lookups?.EntryFilters.Count ?? 0,
					},
					recentMessages = services.LoginSession?.LastErrors.TakeLast( messages )
						.Select( static m => new
						{
							time = m.Timestamp, status = m.Status.ToString(), category = m.Category, message = m.Message,
						} )
						.ToList(),
				};
			} );

		session.Add( "lookups", "Server lookup tables",
			"The lookup tables loaded at sign-in: file types, categories, properties, and entry name filters.",
			static s => s.StringArray( "tables", "Subset of: types, categories, properties, filters (default all)" ),
			async ( a, _, token ) =>
			{
				LookupTablesDto dto = UnwrapPdm( await services.Reads.GetLookupTablesAsync(
					new LookupTablesQuery( ForceReload: false ), token ).ConfigureAwait( false ) );
				HashSet<string> want = new( a.StringList( "tables" ), StringComparer.OrdinalIgnoreCase );
				Dictionary<string, object?> tables = new( StringComparer.OrdinalIgnoreCase );
				if( want.Count == 0 || want.Contains( "types" ) )
					tables[ "types" ] = dto.FileTypes;
				if( want.Count == 0 || want.Contains( "categories" ) )
					tables[ "categories" ] = dto.Categories;
				if( want.Count == 0 || want.Contains( "properties" ) )
					tables[ "properties" ] = dto.Properties;
				if( want.Count == 0 || want.Contains( "filters" ) )
					tables[ "filters" ] = dto.EntryFilters;
				return tables;
			}, Read | AutomationHints.RequiresLogin );
	}

	private static void RegisterDirectoriesAndEntries( AutomationRegistry r, PdmAutomationServices services )
	{
		CommandGroup dirs = r.Group( "dirs", OdooRead );

		dirs.Add( "tree", "Directory tree",
			"The merged server + local folder tree of the vault.",
			static s => s.Path( "Start at this folder, relative to the vault root, '/'-separated" )
				.Integer( "max_depth", "Levels of children to include", @default: 3, minimum: 0, maximum: 64 )
				.Boolean( "include_deleted", "Include deleted folders", @default: false ),
			async ( a, _, token ) =>
			{
				DirectoryTreeNodeDto root = UnwrapPdm( await services.Reads.GetDirectoryTreeAsync(
					new DirectoryTreeQuery( IncludeDeleted: a.Bool( "include_deleted", false ) ), ct: token ).ConfigureAwait( false ) );
				string[] segments = a.PathSegments();
				DirectoryTreeNodeDto start = segments.Length == 0 ? root : FindTreeNodeBySegments( root, segments )
					?? throw AutomationException.NotFound( $"folder '{a.String( "path" )}' not found" );
				return TreeDtoToJson( start, string.Join( '/', segments ), a.Int( "max_depth", 3 ) );
			} );

		dirs.Add( "find", "Find a folder",
			"Searches hp.directory by (partial) name or full path and returns ids and full paths.",
			static s => s.String( "name", "Name or path fragment (case-insensitive)", required: true )
				.Limit( 50, "Maximum results", 1000 ),
			async ( a, _, token ) =>
			{
				IReadOnlyList<DirectorySummaryDto> matches = UnwrapPdm( await services.Reads.FindDirectoriesAsync(
					new FindDirectoriesQuery( PathPrefix: a.RequiredString( "name" ) ), token ).ConfigureAwait( false ) );
				return matches.Take( a.Int( "limit", 50 ) ).Select( static d => new
				{
					id = d.Id,
					name = d.Name,
					complete_name = d.CompleteName,
					parent_id = d.ParentId,
				} ).ToList();
			} );

		CommandGroup entries = r.Group( "entries", OdooRead );

		entries.Add( "list", "List folder contents",
			"Lists the files of one vault folder merged with the local working folder.",
			static s => s.DirectoryId()
				.Path( "Folder path relative to the vault root, '/'-separated (alternative to directory_id)" )
				.Boolean( "include_deleted", "Include logically deleted entries", @default: false )
				.String( "name_filter", "Only names containing this (case-insensitive)" )
				.Limit( 500, "Maximum rows", 50_000 ),
			async ( a, _, token ) =>
			{
				(int? dirId, string treePath) = await ResolveDirectoryAsync( a, services, token ).ConfigureAwait( false );
				EntryListPageDto page = UnwrapPdm( await services.Reads.ListDirectoryEntriesAsync(
					new ListEntriesQuery(
						DirectoryId: dirId,
						DirectoryCompleteName: treePath,
						IncludeLocalOnly: true,
						IncludeDeleted: a.Bool( "include_deleted", false ),
						IncludeFiltered: false ),
					ct: token ).ConfigureAwait( false ) );

				string? filter = a.String( "name_filter" );
				List<object> rows = page.Entries
					.Where( e => filter is null || ( e.Name?.Contains( filter, StringComparison.OrdinalIgnoreCase ) ?? false ) )
					.Take( a.Int( "limit", 500 ) )
					.Select( EntryDtoToJson )
					.ToList();
				return new
				{
					directoryId = dirId,
					treePath,
					page.RemoteCount,
					page.LocalOnlyCount,
					page.LocalAndRemoteCount,
					returned = rows.Count,
					total = page.Entries.Count,
					rows,
				};
			} );

		Action<SchemaBuilder> entrySchema = static s => s
			.Integer( "entry_id", "hp.entry id", required: true )
			.Integer( "latest_version_id", "Its latest hp.version id, if known (saves a lookup)" );

		entries.Add( "history", "Entry history", "All committed versions of an entry.", entrySchema,
			async ( a, _, ct ) => UnwrapPdm( await services.Reads.GetEntryHistoryAsync(
				new EntryDetailQuery( a.RequiredInt( "entry_id" ), a.Int( "latest_version_id" ) ), ct ).ConfigureAwait( false ) ) );

		entries.Add( "parents", "Where used", "Versions that reference the entry's latest version (or all versions).",
			s =>
			{
				entrySchema( s );
				s.Boolean( "all_versions", "Query parents across all versions of the entry", @default: false );
			},
			async ( a, _, ct ) => UnwrapPdm( await services.Reads.GetEntryParentsAsync(
				new EntryDetailQuery( a.RequiredInt( "entry_id" ), a.Int( "latest_version_id" ), a.Bool( "all_versions", false ) ), ct ).ConfigureAwait( false ) ) );

		entries.Add( "children", "Dependencies", "Versions the entry's latest version references.", entrySchema,
			async ( a, _, ct ) => UnwrapPdm( await services.Reads.GetEntryChildrenAsync(
				new EntryDetailQuery( a.RequiredInt( "entry_id" ), a.Int( "latest_version_id" ) ), ct ).ConfigureAwait( false ) ) );

		entries.Add( "properties", "Entry properties", "Custom property values of the entry's versions.", entrySchema,
			async ( a, _, ct ) => UnwrapPdm( await services.Reads.GetEntryPropertiesAsync(
				new EntryDetailQuery( a.RequiredInt( "entry_id" ), a.Int( "latest_version_id" ) ), ct ).ConfigureAwait( false ) ) );

		entries.Add<IReadOnlyList<VersionDetailDto>>( "versions", "Version info", "Detailed fields of the entry's versions.", entrySchema,
			async ( a, _, ct ) =>
			{
				IReadOnlyList<VersionHistoryDto> hist = UnwrapPdm( await services.Reads.GetEntryHistoryAsync(
					new EntryDetailQuery( a.RequiredInt( "entry_id" ), a.Int( "latest_version_id" ) ), ct ).ConfigureAwait( false ) );
				int[] versionIds = [ .. hist.Select( static h => h.VersionId ).Where( static id => id > 0 ).Distinct() ];
				if( versionIds.Length == 0 )
					return [];
				IReadOnlyDictionary<int, VersionDetailDto> map = UnwrapPdm(
					await services.Reads.GetVersionsBatchAsync( versionIds, ct ).ConfigureAwait( false ) );
				return [ .. map.Values ];
			} );

		entries.Add( "preview", "Preview image",
			"The preview image stored for a version (or extracted from a local file), base64-encoded, or null when there is none.",
			static s => s.VersionId().String( "local_path", "Instead: an absolute local file path" ),
			async ( a, _, token ) =>
			{
				byte[]? bytes;
				if( a.NonEmpty( "local_path" ) is { } local )
				{
					bytes = await services.EntryDetails.GetLocalPreviewImageAsync( local, token ).ConfigureAwait( false );
				}
				else
				{
					PreviewImageDto? dto = UnwrapPdm( await services.Reads.GetPreviewImageAsync(
						new PreviewImageQuery( VersionId: a.RequiredInt( "version_id" ) ), token ).ConfigureAwait( false ) );
					bytes = dto?.ImageBytes;
				}
				return bytes is null ? null : new { mimeType = SniffImageType( bytes ), size = bytes.Length, base64 = Convert.ToBase64String( bytes ) };
			}, Read | AutomationHints.OpenWorld );

		entries.Add( "upload_preview", "Upload preview image",
			"Replaces the preview image of a version with the given PNG/JPEG/BMP/GIF/WebP (base64 or a local file path).",
			static s => s.VersionId( required: true )
				.Strings( ("base64", "Image bytes, base64"), ("file", "Or: absolute path of an image file") ),
			async ( a, _, token ) =>
			{
				LockWorkflow( services, "Upload Preview Image" );
				byte[] bytes = await ReadPreviewBytesAsync( a, token ).ConfigureAwait( false );
				PreviewUploadOutcomeDto uploaded = UnwrapPdm( await services.Workflow()
					.UploadPreviewImageAsync( new UploadPreviewImageCommand( a.RequiredInt( "version_id" ), ImageBytes: bytes ), token )
					.ConfigureAwait( false ) );
				return (object)new { uploaded = uploaded.Uploaded };
			}, OdooWrite | AutomationHints.Destructive );

		entries.Add( "directory_entry_ids", "Entry ids in a folder",
			"All hp.entry ids in a directory, optionally including subfolders and deleted entries.",
			static s => s.DirectoryId( required: true ).Booleans(
				("recursive", "Include subfolders", false), ("include_deleted", "Include deleted entries", false) ),
			async ( a, _, token ) =>
			{
				token.ThrowIfCancellationRequested();
				int dirId = a.RequiredInt( "directory_id" );
				bool recursive = a.Bool( "recursive", false );
				bool includeDeleted = a.Bool( "include_deleted", false );
				if( !includeDeleted )
				{
					return UnwrapPdm( await services.Reads.GetDirectoryEntryIdsAsync(
						new DirectoryEntryIdsQuery( dirId, recursive ), token ).ConfigureAwait( false ) );
				}
				RestorePlanDto plan = UnwrapPdm( await services.Workflow().PlanRestoreDeletedAsync(
					new PlanRestoreRequest( DirectoryId: dirId, Recursive: recursive ), token ).ConfigureAwait( false ) );
				return plan.RestorableEntryIds;
			} );

		CommandGroup files = r.Group( "files", AutomationHints.OpenWorld );

		files.Add( "open", "Open a file",
			"Opens a local file with the desktop's default application, or the latest remote version of an entry.",
			static s => s.Path( "Absolute local file path" ).Integer( "entry_id", "Instead: hp.entry id to open the latest remote version of" ),
			async ( a, _, token ) =>
			{
				token.ThrowIfCancellationRequested();
				int? entryId = a.Int( "entry_id" );
				LockWorkflow( services, entryId is not null ? "Preview Latest Remote" : "Open File" );
				if( entryId is int id )
				{
					await services.EntryFiles.OpenLatestRemoteAsync( id, token ).ConfigureAwait( false );
					return new { opened = true };
				}
				string path = a.RequiredString( "path" );
				token.ThrowIfCancellationRequested();
				bool opened = services.DesktopShell is { } shell
					? shell.OpenFile( path )
					: services.EntryFiles.OpenFile( path );
				return new { opened };
			} );

		files.Add( "open_folder", "Open a folder",
			"Opens a local folder in the desktop's file manager.",
			static s => s.Path( "Absolute local folder path", required: true ),
			( a, _ ) =>
			{
				LockWorkflow( services, "Open Folder" );
				string path = a.RequiredString( "path" );
				bool opened = services.DesktopShell is { } shell
					? shell.OpenFolder( path )
					: services.EntryFiles.OpenFolder( path );
				return new { opened };
			} );

		files.Add( "list_local", "List local folder",
			"Files and subfolders physically present in a local folder (no server call).",
			static s => s.Path( "Absolute local folder path (default: vault root)" ).Limit( 1000, "Maximum items", min: null ),
			( a, _ ) =>
			{
				string path = a.NonEmpty( "path" ) ?? services.Session.Current.VaultRootPath;
				DirectoryInfo dir = new( path );
				if( !dir.Exists )
					throw AutomationException.NotFound( $"'{path}' does not exist" );
				return dir.EnumerateFileSystemInfos()
					.Take( a.Int( "limit", 1000 ) )
					.Select( static i => new
					{
						name = i.Name,
						path = i.FullName,
						isDirectory = i is DirectoryInfo,
						size = ( i as FileInfo )?.Length,
						modified = i.LastWriteTime,
						serverPath = PwaPaths.ToServerName( i.FullName ),
					} )
					.ToList();
			}, Read );
	}

	private static void RegisterSearchAndGraph( AutomationRegistry r, PdmAutomationServices services )
	{
		CommandGroup search = r.Group( "search", OdooRead );

		search.Add( "entries", "Search the vault",
			"Searches vault entries by file name and/or property values.",
			static s => s.String( "file_name", "Name or fragment; empty to match all", @default: "" )
				.String( "comparer", "Odoo operator for the name", @default: "ilike", @enum: [ "ilike", "=ilike", "like", "=like", "=", "not ilike" ] )
				.Booleans(
					("checked_out_to_me", "Only entries checked out to the signed-in user", false),
					("deleted", "Only entries logically deleted on the server", false),
					("local_only", "Only local files that are not on the server", false),
					("all_versions", "Search across all historical versions", false),
					("present_locally", "Only entries present in the local vault", false) )
				.Integer( "max_results", "Maximum results", @default: 200, minimum: 1, maximum: 100_000 )
				.ObjectArray(
					"properties",
					"Property filters: {property_id, operator, value}",
					static item => item.Integer( "property_id", "", required: true )
						.Enum<Operators>( "operator", "" )
						.String( "value", "", required: true ) ),
			async ( a, _, token ) =>
			{
				List<SearchPropertiesRow> propFilters = ParseSearchProperties( a, services );
				bool checkedOutToMe = a.Bool( "checked_out_to_me", false );
				bool deleted = a.Bool( "deleted", false );
				bool localOnly = a.Bool( "local_only", false );
				bool allVersions = a.Bool( "all_versions", false );
				bool presentLocally = a.Bool( "present_locally", false );
				string fileName = a.String( "file_name" ) ?? "";
				string comparer = a.String( "comparer" ) ?? "ilike";
				int maxResults = a.Int( "max_results", 200 );

				if( !checkedOutToMe && !localOnly && propFilters.Count <= 1 && comparer == "ilike" )
				{
					SearchPropertiesRow? singleProp = propFilters.Count == 1 ? propFilters[ 0 ] : null;
					SearchResultsDto results = UnwrapPdm( await services.Reads.SearchEntriesAsync(
						new SearchEntriesQuery(
							NamePattern: string.IsNullOrEmpty( fileName ) ? null : fileName,
							PropertyName: singleProp?.Name,
							PropertyValue: singleProp?.Value,
							PropertyOperator: singleProp is not null ? singleProp.Comparer.ToOdoo() : "ilike",
							IncludeDeleted: deleted,
							Limit: maxResults,
							PresentLocally: presentLocally,
							AllVersions: allVersions ),
						token ).ConfigureAwait( false ) );
					return (object)results.Items.Select( static item => new
					{
						id = (int?)item.EntryId,
						name = item.Name,
						directory = item.DirectoryCompleteName,
						treeSegments = (IReadOnlyList<string>)PwaPaths.SegmentsBelowRoot( item.DirectoryCompleteName ),
					} ).ToList();
				}

				EntrySearchQuery query = new(
					fileName, comparer, checkedOutToMe, deleted, localOnly, maxResults, propFilters,
					AllVersions: allVersions, PresentLocally: presentLocally );
				Result<List<SearchRow>> rows = await services.Search.SearchWithStatusAsync( query, token ).ConfigureAwait( false );
				if( !rows.Ok )
					throw AutomationException.ServerError( rows.Error );
				return (object)rows.Value!.Select( row => new
				{
					id = row.Id,
					name = row.Name,
					directory = row.Directory,
					treeSegments = (IReadOnlyList<string>)services.Search.TreeSegmentsBelowRoot( row ),
				} ).ToList();
			} );

		search.Add( "properties", "Searchable properties",
			"The properties that search.entries can filter on.",
			async ( _, _, token ) =>
			{
				IReadOnlyList<SearchablePropertyDto> props = UnwrapPdm(
					await services.Reads.GetSearchablePropertiesAsync( token ).ConfigureAwait( false ) );
				return props.Select( static p => new
				{
					id = p.Id,
					name = p.Name,
					isTextOrDate = !string.Equals( p.PropType, "number", StringComparison.OrdinalIgnoreCase )
						&& !string.Equals( p.PropType, "yesno", StringComparison.OrdinalIgnoreCase ),
				} ).ToList();
			},
			Read | AutomationHints.RequiresLogin );

		r.Group( "graph", OdooRead ).Add( "load", "Dependency graph",
			"Loads the dependency graph around the given entries via the read-only gateway.",
			static s => s.EntryIds( "Root hp.entry ids", required: true )
				.Enum<GraphDirectionArg>( "direction", "Children, Parents or Both", @default: "Children" ),
			async ( a, _, token ) =>
			{
				IReadOnlyList<int> entryIds = a.IntList( "entry_ids", required: true );
				GraphDirectionArg dir = a.Enum<GraphDirectionArg>( "direction" ) ?? GraphDirectionArg.Children;
				string dirArg = dir switch
				{
					GraphDirectionArg.Children => "children",
					GraphDirectionArg.Parents => "parents",
					_ => "both",
				};

				JsonElement reply = UnwrapPdm( await services.Reads.ReadOnlyGateway.ExecuteReadOnlyAsync(
					"hp.entry",
					"dependency_graph",
					[ entryIds, dirArg ],
					timeoutMs: 90_000,
					ct: token ).ConfigureAwait( false ) );

				return ParseDependencyGraphJson( reply, entryIds );
			} );
	}

	private static void RegisterPathsSettingsLogs( AutomationRegistry r, PdmAutomationServices services )
	{
		r.Group( "paths", Read ).Add( "convert", "Convert paths",
			"Converts between a server path and the absolute local path in the vault.",
			static s => s.Strings( ("server_path", "Server-side path"), ("local_path", "Absolute local path") ),
			static ( a, _ ) =>
			{
				if( a.NonEmpty( "server_path" ) is { } server )
					return new { serverPath = server, localPath = PwaPaths.ToAbsolute( server ), relative = PwaPaths.ToRelative( server ) };
				string local = a.RequiredString( "local_path" );
				return new { serverPath = PwaPaths.ToServerName( local ), localPath = local, insideVault = PwaPaths.IsInside( local ), serverDirectory = PwaPaths.ToServerDirectory( local ) };
			} );

		r.Group( "config", Read ).Add( "get", "Client configuration",
			"Current client configuration: vault path, Odoo connection (no password), and HackPDM defaults.",
			( _, _ ) =>
			{
				PdmSessionSnapshot snap = services.Session.Current;
				ISettingsProvider? settings = services.Settings;
				return new
				{
					vault = snap.VaultRootPath,
					temporaryPath = snap.TempRootPath,
					hack = HackDefaults.Instance,
					odoo = new
					{
						OdooAddress = settings?.Get<string>( nameof( OdooConnectionSettings.OdooAddress ) ),
						OdooPort = settings?.Get<string>( nameof( OdooConnectionSettings.OdooPort ) ),
						OdooUrl = snap.OdooUrl,
						OdooUseHttps = settings?.Get( nameof( OdooConnectionSettings.OdooUseHttps ), true ) ?? true,
						OdooDb = snap.Database,
						OdooUser = snap.Username,
						OdooCredentialTarget = settings?.Get<string>( nameof( OdooConnectionSettings.OdooCredentialTarget ) ),
					},
					appDataPaths = new
					{
						config = HackPDM.Core.Configuration.AppDataPaths.Config,
						data = HackPDM.Core.Configuration.AppDataPaths.Data,
					},
					logDirectory = HackLogger.LogDirectory,
				};
			} );

		if( services.Settings is { } settings )
		{
			CommandGroup cfg = r.Group( "settings", Read );

			cfg.Add( "get", "Read a setting",
				"Reads one key from the app settings store (settings.json).",
				static s => s.String( "key", "Setting key", required: true ),
				( a, _ ) =>
				{
					string key = a.RequiredString( "key" );
					return new { key, exists = settings.Contains( key ), value = settings.Get<JsonElement?>( key ) };
				} );

			cfg.Add( "set", "Write a setting",
				"Writes one key to the app settings store.",
				static s => s.String( "key", "Setting key", required: true )
					.Any( "value", "New value (any JSON)", required: true ),
				( a, _ ) =>
				{
					string key = a.RequiredString( "key" );
					JsonElement value = a.Required( "value" );
					using IDisposable lease = services.Workflow().OperationLock.AcquireOrThrow( "Save Settings" );
					settings.Set( key, value );
					return new { key, written = true };
				}, AutomationHints.Idempotent | AutomationHints.Destructive );
		}

		r.Group( "logs", Read ).Add( "tail", "Read the client log",
			"The last lines of today's client log file.",
			static s => s.Integer( "lines", "Number of lines", @default: 200, minimum: 1, maximum: 5000 )
				.String( "contains", "Only lines containing this (case-insensitive)" ),
			static async ( a, _, token ) =>
			{
				await HackLogger.FlushAsync( token ).ConfigureAwait( false );
				DirectoryInfo dir = new( HackLogger.LogDirectory );
				FileInfo? latest = dir.Exists
					? dir.GetFiles( "hackpdm-*.log" ).OrderByDescending( static f => f.LastWriteTimeUtc ).FirstOrDefault()
					: null;
				if( latest is null )
					return new { file = (string?)null, lines = Array.Empty<string>() };
				string[] lines = await ReadTailLinesAsync(
					latest.FullName, Math.Clamp( a.Int( "lines", 200 ), 1, 5000 ), a.String( "contains" ), token )
					.ConfigureAwait( false );
				return new { file = (string?)latest.FullName, lines };
			} );
	}

	private static object ParseDependencyGraphJson( JsonElement reply, IReadOnlyList<int> requestedEntryIds )
	{
		if( reply.ValueKind != JsonValueKind.Object )
			return new { Roots = requestedEntryIds, Nodes = Array.Empty<object>(), Edges = Array.Empty<object>(), Truncated = false };

		int[] roots = reply.TryGetProperty( "roots", out JsonElement rootsEl ) && rootsEl.ValueKind == JsonValueKind.Array
			? [ .. rootsEl.EnumerateArray().Where( static x => x.TryGetInt32( out _ ) ).Select( static x => x.GetInt32() ) ]
			: [ .. requestedEntryIds ];

		List<object> nodes = [];
		if( reply.TryGetProperty( "nodes", out JsonElement nodesEl ) && nodesEl.ValueKind == JsonValueKind.Array )
		{
			foreach( JsonElement n in nodesEl.EnumerateArray() )
			{
				if( n.ValueKind != JsonValueKind.Object || !TryGetInt( n, "id", out int id ) )
					continue;
				nodes.Add( new
				{
					Id = id,
					Name = GetString( n, "name" ) ?? "",
					Ext = ( GetString( n, "ext" ) ?? "" ).ToLowerInvariant(),
					Size = GetLong( n, "size" ),
					Category = GetString( n, "category" ) ?? "",
					VersionId = TryGetInt( n, "version_id", out int vid ) ? vid : 0,
					Deleted = GetBool( n, "deleted" ),
					CheckedOut = GetBool( n, "checked_out" ),
					Path = GetString( n, "path" ) ?? "",
					CheckoutUser = GetString( n, "checkout_user" ) ?? "",
					TypeName = GetString( n, "type" ) ?? "",
					Modified = GetString( n, "modified" ) ?? "",
					Versions = TryGetInt( n, "versions", out int vers ) ? vers : 0,
				} );
			}
		}

		List<object> edges = [];
		if( reply.TryGetProperty( "edges", out JsonElement edgesEl ) && edgesEl.ValueKind == JsonValueKind.Array )
		{
			foreach( JsonElement e in edgesEl.EnumerateArray() )
			{
				if( e.ValueKind != JsonValueKind.Object )
					continue;
				if( TryGetInt( e, "parent", out int parent ) && TryGetInt( e, "child", out int child ) )
					edges.Add( new { Parent = parent, Child = child } );
			}
		}

		bool truncated = GetBool( reply, "truncated" );
		return new { Roots = roots, Nodes = nodes, Edges = edges, Truncated = truncated };
	}

	private static bool TryGetInt( JsonElement el, string name, out int value )
	{
		value = 0;
		return el.TryGetProperty( name, out JsonElement p ) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32( out value );
	}

	private static long GetLong( JsonElement el, string name )
		=> el.TryGetProperty( name, out JsonElement p ) && p.ValueKind == JsonValueKind.Number && p.TryGetInt64( out long v ) ? v : 0L;

	private static string? GetString( JsonElement el, string name )
		=> el.TryGetProperty( name, out JsonElement p ) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

	private static bool GetBool( JsonElement el, string name )
		=> el.TryGetProperty( name, out JsonElement p ) && p.ValueKind == JsonValueKind.True;

	private static async Task<byte[]> ReadPreviewBytesAsync( AutomationArgs a, CancellationToken token )
	{
		if( a.NonEmpty( "file" ) is { } file )
		{
			if( !File.Exists( file ) )
				throw AutomationException.NotFound( $"'{file}' does not exist" );
			return await File.ReadAllBytesAsync( file, token ).ConfigureAwait( false );
		}
		string b64 = a.RequiredString( "base64" );
		try
		{
			return Convert.FromBase64String( b64 );
		}
		catch( FormatException )
		{
			throw AutomationArgs.Invalid( "base64", "valid base64-encoded image bytes" );
		}
	}

	private static async Task<string[]> ReadTailLinesAsync( string path, int keep, string? contains, CancellationToken token )
	{
		await using FileStream fs = new( path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete );
		using StreamReader reader = new( fs );
		Queue<string> tail = new( keep );
		while( await reader.ReadLineAsync( token ).ConfigureAwait( false ) is { } line )
		{
			if( contains is not null && !line.Contains( contains, StringComparison.OrdinalIgnoreCase ) )
				continue;
			if( tail.Count == keep )
				tail.Dequeue();
			tail.Enqueue( line );
		}
		return [ .. tail ];
	}

	private static DirectoryTreeNodeDto? FindTreeNodeBySegments( DirectoryTreeNodeDto root, string[] segments )
	{
		DirectoryTreeNodeDto? current = root;
		foreach( string seg in segments )
		{
			current = current.Children.FirstOrDefault(
				c => string.Equals( c.Name, seg, StringComparison.OrdinalIgnoreCase ) );
			if( current is null )
				return null;
		}
		return current;
	}

	private static async Task<(int? DirectoryId, string TreePath)> ResolveDirectoryAsync(
		AutomationArgs a, PdmAutomationServices services, CancellationToken token )
	{
		if( a.Int( "directory_id" ) is int id )
		{
			IReadOnlyList<DirectorySummaryDto> dirs = UnwrapPdm( await services.Reads.FindDirectoriesAsync(
				new FindDirectoriesQuery( Ids: [ id ] ), token ).ConfigureAwait( false ) );
			string? path = dirs.FirstOrDefault()?.CompleteName;
			return ( id, path ?? "root" );
		}
		DirectoryTreeNodeDto root = UnwrapPdm( await services.Reads.GetDirectoryTreeAsync(
			new DirectoryTreeQuery(), ct: token ).ConfigureAwait( false ) );
		string[] segments = a.PathSegments();
		DirectoryTreeNodeDto node = segments.Length == 0 ? root : FindTreeNodeBySegments( root, segments )
			?? throw AutomationException.NotFound( $"folder '{a.String( "path" )}' not found" );
		string treePath = segments.Length == 0 ? root.Name : root.Name + "\\" + string.Join( '\\', segments );
		return ( node.Id == 0 ? null : node.Id, treePath );
	}

	private static JsonObject TreeDtoToJson( DirectoryTreeNodeDto node, string path, int depth )
	{
		bool existsLocally = PwaPaths.ToAbsolute( node.CompleteName ) is { } abs && Directory.Exists( abs );
		JsonObject json = new()
		{
			[ "name" ] = node.Name,
			[ "path" ] = path,
			[ "directoryId" ] = node.Id,
			[ "existsLocally" ] = existsLocally,
			[ "isDeleted" ] = node.IsDeleted,
			[ "childCount" ] = node.Children.Count,
		};
		if( depth > 0 && node.Children.Count > 0 )
		{
			json[ "children" ] = AutomationValueSerializer.ToJsonArray( node.Children.Select( c => (JsonNode)TreeDtoToJson(
				c, path.Length == 0 ? c.Name : path + "/" + c.Name, depth - 1 ) ) );
		}
		return json;
	}

	private static string SniffImageType( byte[] b )
		=> ImageSignatures.FirstOrDefault( s => b.Length >= s.MinLen && b[ s.Offset ] == s.B0 && b[ s.Offset + 1 ] == s.B1 ).Mime
			?? "application/octet-stream";

	private static List<SearchPropertiesRow> ParseSearchProperties( AutomationArgs a, PdmAutomationServices services )
	{
		if( !a.TryGet( "properties", out JsonElement arr ) )
			return [];
		if( arr.ValueKind != JsonValueKind.Array )
			throw AutomationArgs.Invalid( "properties", "an array of property filters" );

		Dictionary<int, SearchPropertiesRow> known = services.Search.GetSearchableProperties().ToDictionary( static p => p.ID );
		List<SearchPropertiesRow> props = [];
		foreach( JsonElement p in arr.EnumerateArray() )
		{
			if( p.ValueKind != JsonValueKind.Object )
				throw AutomationArgs.Invalid( "properties", "an array of objects with property_id and value" );
			if( !p.TryGetProperty( "property_id", out JsonElement idEl ) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt32( out int id ) )
				throw AutomationArgs.Invalid( "properties", "objects with an integer 'property_id'" );
			AutomationArgs item = new( p );
			Operators op = Operators.ILike;
			if( item.TryGet( "operator", out JsonElement o ) )
			{
				string? rawOp = o.ValueKind == JsonValueKind.String ? o.GetString() : null;
				if( string.IsNullOrWhiteSpace( rawOp )
					|| !Enum.TryParse( rawOp, true, out op )
					|| !Enum.IsDefined( op )
					|| !string.Equals( Enum.GetName( op ), rawOp.Trim(), StringComparison.OrdinalIgnoreCase ) )
				{
					throw AutomationArgs.Invalid(
						"properties",
						$"valid operator ({string.Join( ", ", Enum.GetNames<Operators>() )})" );
				}
			}
			SearchPropertiesRow? meta = known.GetValueOrDefault( id );
			props.Add( new SearchPropertiesRow
			{
				ID = id,
				Name = meta?.Name,
				Comparer = op,
				Value = item.String( "value" ),
				IsTextOrDate = meta?.IsTextOrDate ?? true,
			} );
		}
		return props;
	}
}
