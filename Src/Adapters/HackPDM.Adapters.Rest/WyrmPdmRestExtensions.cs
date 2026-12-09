using System.Security.Cryptography;

using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace HackPDM.Adapters.Rest;

public static class WyrmPdmRestExtensions
{
	public static IServiceCollection ConfigureWyrmPdmRestServices(
		this IServiceCollection services,
		PdmAdapterHost existingHost )
	{
		ArgumentNullException.ThrowIfNull( services );
		ArgumentNullException.ThrowIfNull( existingHost );

		RegisterSharedRestServices( services );
		services.AddSingleton( existingHost );
		services.AddSingleton( existingHost.Session );
		services.AddSingleton( existingHost.OperationLock );
		services.AddSingleton( existingHost.Reads );
		services.AddSingleton( existingHost.Workflow );
		services.AddSingleton( existingHost.Graph );
		services.AddSingleton( existingHost.Events );
		services.AddSingleton( existingHost.PolicyGate );
		services.AddSingleton( existingHost.Catalog );
		services.AddSingleton( existingHost.Jobs );
		services.AddSingleton( existingHost.LocalFiles );
		return services;
	}

	public static IServiceCollection ConfigureWyrmPdmRestServices(
		this IServiceCollection services,
		Action<PdmAdapterHostBuilder>? configureHost = null )
	{
		ArgumentNullException.ThrowIfNull( services );

		RegisterSharedRestServices( services );

		services.AddSingleton( _ =>
		{
			PdmAdapterHostBuilder builder = new();
			configureHost?.Invoke( builder );
			return builder.Build();
		} );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().Session );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().OperationLock );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().Reads );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().Workflow );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().Graph );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().Events );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().PolicyGate );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().Catalog );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().Jobs );
		services.AddSingleton( sp => sp.GetRequiredService<PdmAdapterHost>().LocalFiles );
		return services;
	}

	private static void RegisterSharedRestServices( IServiceCollection services )
	{
		services.AddProblemDetails();
		services.AddOpenApi();
		services.ConfigureHttpJsonOptions( static options =>
		{
			options.SerializerOptions.TypeInfoResolverChain.Insert( 0, PdmContractsJsonContext.Default );
			options.SerializerOptions.TypeInfoResolverChain.Insert( 1, RestJsonContext.Default );
		} );
	}

	public static IEndpointRouteBuilder MapWyrmPdmRestEndpoints(
		this IEndpointRouteBuilder endpoints,
		bool mapOpenApi = true )
	{
		ArgumentNullException.ThrowIfNull( endpoints );

		if( mapOpenApi )
			endpoints.MapOpenApi();

		RouteGroupBuilder api = endpoints
			.MapGroup( "/api/v1" )
			.AddEndpointFilter<PdmPolicyEndpointFilter>();

		api.MapGet( "/session", async ( IPdmReadClient reads, HttpContext ctx, CancellationToken ct ) =>
			PdmHttpResultMapper.ToHttpResult( await reads.GetSessionStatusAsync( ct ).ConfigureAwait( false ), ctx ) )
			.WithMetadata( new PdmOperationMetadata( "pdm.session_status" ) )
			.WithName( "GetSessionStatus" );

		api.MapGet( "/server/probe", async ( string url, bool? allowPlainHttp, IPdmReadClient reads, HttpContext ctx, CancellationToken ct ) =>
			PdmHttpResultMapper.ToHttpResult(
				await reads.ProbeServerAsync( new ProbeServerQuery( url, allowPlainHttp ?? false ), ct ).ConfigureAwait( false ), ctx ) )
			.WithMetadata( new PdmOperationMetadata( "pdm.probe_server" ) )
			.WithName( "ProbeServer" );

		api.MapGet( "/directories/tree", async ( string? path, int? maxDepth, bool? includeEntryCounts, bool? includeDeleted, IPdmReadClient reads, HttpContext ctx, CancellationToken ct ) =>
		{
			PdmResult<DirectoryTreeNodeDto> res = await reads.GetDirectoryTreeAsync(
				new DirectoryTreeQuery( includeEntryCounts ?? false, includeDeleted ?? false ), null, ct ).ConfigureAwait( false );
			if( res.IsSuccess && res.Value is not null )
			{
				DirectoryTreeNodeDto node = FilterTree( res.Value, path, maxDepth );
				res = PdmResult<DirectoryTreeNodeDto>.Success( node, res.Warnings );
			}
			return PdmHttpResultMapper.ToHttpResult( res, ctx );
		} )
			.WithMetadata( new PdmOperationMetadata( "pdm.directory_tree" ) )
			.WithName( "GetDirectoryTree" );

		api.MapGet( "/directories/{id:int}/entries", async (
			int id,
			bool? includeLocalOnly,
			bool? includeDeleted,
			bool? includeFiltered,
			int? limit,
			IPdmReadClient reads,
			HttpContext ctx,
			CancellationToken ct ) =>
		{
			PdmResult<EntryListPageDto> res = await reads.ListDirectoryEntriesAsync(
				new ListEntriesQuery(
					DirectoryId: id,
					IncludeLocalOnly: includeLocalOnly ?? true,
					IncludeDeleted: includeDeleted ?? false,
					IncludeFiltered: includeFiltered ?? true ),
				null,
				ct ).ConfigureAwait( false );

			if( res.IsSuccess && res.Value is not null && limit is int maxRows and >= 0 && res.Value.Entries.Count > maxRows )
			{
				EntryListPageDto trimmed = res.Value with { Entries = res.Value.Entries.Take( maxRows ).ToArray() };
				res = PdmResult<EntryListPageDto>.Success( trimmed, res.Warnings );
			}
			return PdmHttpResultMapper.ToHttpResult( res, ctx );
		} )
			.WithMetadata( new PdmOperationMetadata( "pdm.list_entries" ) )
			.WithName( "ListDirectoryEntries" );

		api.MapGet( "/entries/{id:int}/{facet}", async (
			int id,
			string facet,
			int? versionId,
			bool? allVersions,
			IPdmReadClient reads,
			HttpContext ctx,
			CancellationToken ct ) =>
		{
			EntryDetailQuery query = new( id, versionId, allVersions ?? false );
			return facet.ToLowerInvariant() switch
			{
				"history" => PdmHttpResultMapper.ToHttpResult( await reads.GetEntryHistoryAsync( query, ct ).ConfigureAwait( false ), ctx ),
				"parents" => PdmHttpResultMapper.ToHttpResult( await reads.GetEntryParentsAsync( query, ct ).ConfigureAwait( false ), ctx ),
				"children" => PdmHttpResultMapper.ToHttpResult( await reads.GetEntryChildrenAsync( query, ct ).ConfigureAwait( false ), ctx ),
				"properties" => PdmHttpResultMapper.ToHttpResult( await reads.GetEntryPropertiesAsync( query, ct ).ConfigureAwait( false ), ctx ),
				_ => PdmHttpResultMapper.ToProblemResult(
					new PdmError( PdmErrorCode.InvalidInput, $"Unknown entry facet '{facet}'. Expected history, parents, children, or properties." ), ctx ),
			};
		} )
			.WithMetadata( new PdmOperationMetadata( "pdm.entry_details" ) )
			.WithName( "GetEntryFacet" );

		api.MapGet( "/versions/{id:int}/preview", async ( int id, IPdmReadClient reads, HttpContext ctx, CancellationToken ct ) =>
		{
			PdmResult<PreviewImageDto?> res = await reads.GetPreviewImageAsync( new PreviewImageQuery( VersionId: id ), ct ).ConfigureAwait( false );
			if( !res.IsSuccess )
				return PdmHttpResultMapper.ToProblemResult( res.Error, ctx );
			if( res.Value is null || res.Value.ImageBytes.Length == 0 )
				return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.NotFound, $"Preview image not found for version {id}." ), ctx );

			string etag = $"\"{Convert.ToHexStringLower( SHA256.HashData( res.Value.ImageBytes ) )}\"";
			ctx.Response.Headers.ETag = etag;
			return TypedResults.Bytes( res.Value.ImageBytes, res.Value.MimeType );
		} )
			.WithMetadata( new PdmOperationMetadata( "pdm.get_preview" ) )
			.WithName( "GetVersionPreview" );

		api.MapGet( "/versions/{id:int}/content", async ( int id, IPdmReadClient reads, HttpContext ctx, CancellationToken ct ) =>
		{
			PdmResult<VersionContentStream> res = await reads.OpenVersionContentStreamAsync( new ReadVersionContentQuery( id ), ct ).ConfigureAwait( false );
			if( !res.IsSuccess || res.Value is null )
				return PdmHttpResultMapper.ToProblemResult( res.Error ?? new PdmError( PdmErrorCode.NotFound, $"Version {id} not found." ), ctx );

			VersionContentStream content = res.Value;
			ctx.Response.RegisterForDisposeAsync( content );
			if( !string.IsNullOrWhiteSpace( content.Checksum ) )
				ctx.Response.Headers.ETag = $"\"{content.Checksum}\"";

			return TypedResults.Stream( content.Stream, "application/octet-stream", content.FileName );
		} )
			.WithMetadata( new PdmOperationMetadata( "pdm.read_version_content" ) )
			.WithName( "GetVersionContent" );

		api.MapPost( "/search/entries", async ( SearchEntriesQuery query, IPdmReadClient reads, HttpContext ctx, CancellationToken ct ) =>
			PdmHttpResultMapper.ToHttpResult( await reads.SearchEntriesAsync( query, ct ).ConfigureAwait( false ), ctx ) )
			.WithMetadata( new PdmOperationMetadata( "pdm.search_entries" ) )
			.WithName( "SearchEntries" );

		api.MapGet( "/graph/dependencies", async ( string? entryIds, string? direction, IDependencyGraphService graph, HttpContext ctx, CancellationToken ct ) =>
		{
			int[] parsedIds = ParseEntryIds( entryIds );
			if( parsedIds.Length == 0 )
				return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Query parameter 'entryIds' must contain at least one integer ID." ), ctx );

			GraphDirection parsedDirection = Enum.TryParse( direction, ignoreCase: true, out GraphDirection d )
				? d
				: GraphDirection.Both;

			return PdmHttpResultMapper.ToHttpResult( await graph.LoadAsync( parsedIds, parsedDirection, ct ).ConfigureAwait( false ), ctx );
		} )
			.WithMetadata( new PdmOperationMetadata( "pdm.dependency_graph" ) )
			.WithName( "GetDependencyGraph" );

		api.MapPost( "/workflows/{op}/plan", (
			string op,
			HttpContext ctx,
			IPdmWorkflowService workflow,
			CancellationToken ct ) => RestWorkflowDispatcher.HandlePlanAsync( op, ctx, workflow, ct ) )
			.WithMetadata( new PdmWorkflowRouteMetadata( IsPlan: true ) )
			.WithName( "PlanWorkflow" );

		api.MapPost( "/workflows/{op}/execute", (
			string op,
			bool? wait,
			HttpContext ctx,
			IPdmWorkflowService workflow,
			IPdmSessionContext session,
			CompositeOperationCatalog catalog,
			OperationJobRegistry jobs,
			CancellationToken ct ) => RestWorkflowDispatcher.HandleExecuteAsync( op, wait, ctx, workflow, session, catalog, jobs, ct ) )
			.WithMetadata( new PdmWorkflowRouteMetadata( IsPlan: false ) )
			.WithName( "ExecuteWorkflow" );

		api.MapPut( "/versions/{id:int}/preview", async ( int id, HttpContext ctx, IPdmWorkflowService workflow, CancellationToken ct ) =>
		{
			const int MaxPreviewBytes = 16 * 1024 * 1024;
			using MemoryStream ms = new();
			byte[] buffer = new byte[ 81920 ];
			int read;
			while( ( read = await ctx.Request.Body.ReadAsync( buffer, ct ).ConfigureAwait( false ) ) > 0 )
			{
				if( ms.Length + read > MaxPreviewBytes )
					return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.InvalidInput, "Preview image exceeds 16 MiB limit." ), ctx );
				ms.Write( buffer, 0, read );
			}
			UploadPreviewImageCommand cmd = new( VersionId: id, ImageBytes: ms.ToArray() );
			return PdmHttpResultMapper.ToHttpResult( await workflow.UploadPreviewImageAsync( cmd, ct ).ConfigureAwait( false ), ctx );
		} )
			.WithMetadata( new PdmOperationMetadata( "pdm.upload_preview" ) )
			.WithName( "UploadVersionPreview" );

		api.MapGet( "/operations/{opId}", ( string opId, OperationJobRegistry jobs, HttpContext ctx ) =>
		{
			if( !jobs.TryGet( opId, out OperationJobSnapshot snapshot ) )
				return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.NotFound, $"Operation '{opId}' was not found." ), ctx );

			return TypedResults.Ok( RestOperationSnapshotDto.FromSnapshot( snapshot ) );
		} )
			.WithName( "GetOperationStatus" );

		api.MapGet( "/operations/{opId}/events", ( string opId, int? afterIndex, OperationJobRegistry jobs, HttpContext ctx, CancellationToken ct ) =>
		{
			if( !jobs.TryGet( opId, out _ ) )
				return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.NotFound, $"Operation '{opId}' was not found." ), ctx );

			return TypedResults.ServerSentEvents( jobs.StreamProgressAsync( opId, afterIndex, ct ), eventType: "progress" );
		} )
			.WithName( "StreamOperationEvents" );

		api.MapPost( "/operations/{opId}/{action}", ( string opId, string action, OperationJobRegistry jobs, HttpContext ctx ) =>
		{
			if( !jobs.TryGet( opId, out OperationJobSnapshot snapshot ) )
				return PdmHttpResultMapper.ToProblemResult( new PdmError( PdmErrorCode.NotFound, $"Operation '{opId}' was not found." ), ctx );

			bool accepted;
			switch( action.ToLowerInvariant() )
			{
				case "cancel":
					accepted = jobs.Cancel( opId );
					break;
				case "pause":
					accepted = jobs.Pause( opId );
					break;
				case "resume":
					accepted = jobs.Resume( opId );
					break;
				default:
					return PdmHttpResultMapper.ToProblemResult(
						new PdmError( PdmErrorCode.InvalidInput, $"Unknown operation control action '{action}'. Expected cancel, pause, or resume." ), ctx );
			}

			if( !accepted )
			{
				return PdmHttpResultMapper.ToProblemResult(
					new PdmError( PdmErrorCode.Conflict, $"Cannot '{action}' operation '{opId}' while in state '{snapshot.Status}'." ), ctx );
			}

			jobs.TryGet( opId, out OperationJobSnapshot updated );
			string location = $"/api/v1/operations/{opId}";
			return TypedResults.Accepted( location, new RestOperationActionDto( opId, action.ToLowerInvariant(), updated.Status ) );
		} )
			.WithName( "ControlOperation" );

		api.MapGet( "/events/stream", ( string? kinds, long? afterSequence, IPdmEventStream events, CancellationToken ct ) =>
		{
			HashSet<PdmDomainEventKind>? kindFilter = null;
			if( !string.IsNullOrWhiteSpace( kinds ) )
			{
				foreach( string token in kinds.Split( ',', StringSplitOptions.RemoveEmptyEntries ) )
				{
					if( Enum.TryParse( token.Trim(), ignoreCase: true, out PdmDomainEventKind parsed ) )
					{
						kindFilter ??= [];
						kindFilter.Add( parsed );
					}
				}
			}
			PdmEventFilter filter = new( kindFilter, afterSequence );
			return TypedResults.ServerSentEvents( events.SubscribeAsync( filter, ct ), eventType: "domain_event" );
		} )
			.WithName( "StreamDomainEvents" );

		return endpoints;
	}

	private static int[] ParseEntryIds( string? raw )
	{
		if( string.IsNullOrWhiteSpace( raw ) )
			return [];
		List<int> ids = [];
		foreach( string token in raw.Split( ',', StringSplitOptions.RemoveEmptyEntries ) )
		{
			if( int.TryParse( token.Trim(), out int id ) )
				ids.Add( id );
		}
		return [ .. ids ];
	}

	private static DirectoryTreeNodeDto FilterTree( DirectoryTreeNodeDto root, string? path, int? maxDepth )
	{
		DirectoryTreeNodeDto target = root;
		if( !string.IsNullOrWhiteSpace( path ) )
		{
			DirectoryTreeNodeDto? matched = FindByPath( root, path.Trim() );
			if( matched is not null )
				target = matched;
		}
		return maxDepth is int depth and >= 0 ? TrimDepth( target, depth ) : target;
	}

	private static DirectoryTreeNodeDto? FindByPath( DirectoryTreeNodeDto node, string path )
	{
		if( string.Equals( node.CompleteName, path, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( node.Name, path, StringComparison.OrdinalIgnoreCase ) )
		{
			return node;
		}

		foreach( DirectoryTreeNodeDto child in node.Children )
		{
			if( FindByPath( child, path ) is { } found )
				return found;
		}
		return null;
	}

	private static DirectoryTreeNodeDto TrimDepth( DirectoryTreeNodeDto node, int remainingDepth )
	{
		if( remainingDepth <= 0 )
			return node with { Children = [] };

		return node with
		{
			Children = [ .. node.Children.Select( c => TrimDepth( c, remainingDepth - 1 ) ) ],
		};
	}
}
