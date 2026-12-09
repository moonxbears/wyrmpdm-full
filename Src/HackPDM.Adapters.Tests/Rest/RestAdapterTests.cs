using System.Security.Claims;
using System.Text;
using System.Text.Json;

using HackPDM.Adapters.Common;
using HackPDM.Adapters.Rest;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace HackPDM.Adapters.Tests.Rest;

public sealed class RestAdapterTests
{
	[Fact]
	public void ConfigureWyrmPdmRestServices_InsertsPdmContractsJsonContext_AtIndexZero()
	{
		PdmAdapterHost host = CreateHost();
		WebApplicationBuilder builder = WebApplication.CreateBuilder();
		builder.Services.ConfigureWyrmPdmRestServices( host );

		using ServiceProvider sp = builder.Services.BuildServiceProvider();
		Microsoft.AspNetCore.Http.Json.JsonOptions jsonOpts = sp.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value;

		Assert.NotEmpty( jsonOpts.SerializerOptions.TypeInfoResolverChain );
		Assert.Same( PdmContractsJsonContext.Default, jsonOpts.SerializerOptions.TypeInfoResolverChain[ 0 ] );
		Assert.Contains( RestJsonContext.Default, jsonOpts.SerializerOptions.TypeInfoResolverChain );
	}

	[Fact]
	public async Task RestEndpoints_ExecuteReadQueries_AndGraphProjection_WithSourceGenJson()
	{
		PdmAdapterHost host = CreateHost();
		await using InMemoryRestHarness harness = await InMemoryRestHarness.CreateAsync( host );

		InMemoryHttpResponse sessionRes = await harness.SendAsync( "GET", "/api/v1/session" );
		Assert.Equal( 200, sessionRes.StatusCode );
		SessionStatusDto? sessionDto = JsonSerializer.Deserialize( sessionRes.BodyText, PdmContractsJsonContext.Default.SessionStatusDto );
		Assert.NotNull( sessionDto );
		Assert.True( sessionDto!.IsAuthenticated );
		Assert.Equal( "tester", sessionDto.Username );

		InMemoryHttpResponse probeRes = await harness.SendAsync( "GET", "/api/v1/server/probe", "?url=https://odoo.test" );
		Assert.Equal( 200, probeRes.StatusCode );
		ServerProbeDto? probeDto = JsonSerializer.Deserialize( probeRes.BodyText, PdmContractsJsonContext.Default.ServerProbeDto );
		Assert.True( probeDto!.Reachable );

		InMemoryHttpResponse treeRes = await harness.SendAsync( "GET", "/api/v1/directories/tree", "?maxDepth=1" );
		Assert.Equal( 200, treeRes.StatusCode );
		Assert.Contains( "\"completeName\":\"root\"", treeRes.BodyText, StringComparison.Ordinal );

		InMemoryHttpResponse entriesRes = await harness.SendAsync( "GET", "/api/v1/directories/10/entries", "?limit=2" );
		Assert.Equal( 200, entriesRes.StatusCode );

		InMemoryHttpResponse historyRes = await harness.SendAsync( "GET", "/api/v1/entries/5/history" );
		Assert.Equal( 200, historyRes.StatusCode );

		InMemoryHttpResponse badFacetRes = await harness.SendAsync( "GET", "/api/v1/entries/5/invalid-facet" );
		Assert.Equal( 400, badFacetRes.StatusCode );
		Assert.Contains( "invalid-input", badFacetRes.BodyText, StringComparison.Ordinal );

		InMemoryHttpResponse searchRes = await harness.SendAsync(
			"POST",
			"/api/v1/search/entries",
			bodyJson: JsonSerializer.Serialize( new SearchEntriesQuery( NamePattern: "part" ), PdmContractsJsonContext.Default.SearchEntriesQuery ) );
		Assert.Equal( 200, searchRes.StatusCode );

		InMemoryHttpResponse graphRes = await harness.SendAsync( "GET", "/api/v1/graph/dependencies", "?entryIds=10,20&direction=Children" );
		Assert.Equal( 200, graphRes.StatusCode );
		DependencyGraph? graphDto = JsonSerializer.Deserialize( graphRes.BodyText, RestJsonContext.Default.DependencyGraph );
		Assert.NotNull( graphDto );
		Assert.Equal( [ 10, 20 ], graphDto!.Roots );

		InMemoryHttpResponse previewRes = await harness.SendAsync( "GET", "/api/v1/versions/42/preview" );
		Assert.Equal( 200, previewRes.StatusCode );
		Assert.Equal( new byte[] { 0x89, 0x50, 0x4E, 0x47 }, previewRes.BodyBytes );
		Assert.True( previewRes.Headers.ContainsKey( "ETag" ) );

		InMemoryHttpResponse contentRes = await harness.SendAsync( "GET", "/api/v1/versions/42/content" );
		Assert.Equal( 200, contentRes.StatusCode );
		Assert.Equal( "CAD-BYTES", contentRes.BodyText );
		Assert.Equal( "\"abc123\"", contentRes.Headers[ "ETag" ] );
	}

	[Fact]
	public async Task PolicyEndpointFilter_EnforcesScopes_AndMapsErrorsToRfc9457ProblemDetails()
	{
		RestFakeReadClient reads = new();
		RestFakeWorkflowService workflow = new();
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault with { AllowDestructive = true } );
		PdmAdapterHost host = CreateHost( session: session, reads: reads, workflow: workflow );
		await using InMemoryRestHarness harness = await InMemoryRestHarness.CreateAsync( host );

		// Narrowed read-only scope blocks mutation with 403 ProblemDetails
		InMemoryHttpResponse readScopeDenied = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/checkout/execute",
			bodyJson: "{}",
			headers: new Dictionary<string, string> { [ "X-Pdm-Scope" ] = AdapterCallContextFactory.ReadOnlyScope } );
		Assert.Equal( 403, readScopeDenied.StatusCode );
		Assert.Contains( "policy-denied", readScopeDenied.BodyText, StringComparison.Ordinal );
		Assert.Contains( "PolicyDenied", readScopeDenied.BodyText, StringComparison.Ordinal );

		// Plan remains allowed under pdm:read scope
		InMemoryHttpResponse planOk = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/checkout/plan",
			bodyJson: "{\"entryIds\":[1]}",
			headers: new Dictionary<string, string> { [ "X-Pdm-Scope" ] = AdapterCallContextFactory.ReadOnlyScope } );
		Assert.Equal( 200, planOk.StatusCode );

		// RequirePlanConfirmationToken blocks permanent delete execute without expectedPlanDigest (412)
		InMemoryHttpResponse missingDigest = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/permanent-delete/execute",
			bodyJson: "{\"entryIds\":[1],\"confirmPermanentDeletion\":true}" );
		Assert.Equal( 412, missingDigest.StatusCode );
		Assert.Contains( "precondition-failed", missingDigest.BodyText, StringComparison.Ordinal );

		// OperationInProgress maps to 409 + Retry-After header
		workflow.NextCheckoutError = new PdmError( PdmErrorCode.OperationInProgress, "Another commit is running" );
		InMemoryHttpResponse busyRes = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/checkout/execute",
			queryString: "?wait=true",
			bodyJson: "{\"entryIds\":[1]}" );
		Assert.Equal( 409, busyRes.StatusCode );
		Assert.Equal( "2", busyRes.Headers[ "Retry-After" ] );
		Assert.Contains( "operation-in-progress", busyRes.BodyText, StringComparison.Ordinal );

		// Unauthenticated session returns 401
		session.Current = session.Current with { IsAuthenticated = false, UserId = 0 };
		InMemoryHttpResponse unauthRes = await harness.SendAsync( "GET", "/api/v1/directories/tree" );
		Assert.Equal( 401, unauthRes.StatusCode );
		Assert.Contains( "unauthenticated", unauthRes.BodyText, StringComparison.Ordinal );
	}

	[Fact]
	public async Task ExecuteWorkflow_Returns202Accepted_WithJobStatus_Control_AndSseProgressStream()
	{
		RestFakeWorkflowService workflow = new() { DelayBeforeCompleteMs = 40 };
		PdmAdapterHost host = CreateHost( workflow: workflow );
		await using InMemoryRestHarness harness = await InMemoryRestHarness.CreateAsync( host );

		InMemoryHttpResponse accepted = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/checkout/execute",
			bodyJson: "{\"entryIds\":[11,12]}" );
		Assert.Equal( 202, accepted.StatusCode );
		Assert.True( accepted.Headers.TryGetValue( "Location", out string? location ) );
		Assert.StartsWith( "/api/v1/operations/", location!, StringComparison.Ordinal );

		RestAcceptedOperationDto? acceptedDto = JsonSerializer.Deserialize( accepted.BodyText, RestJsonContext.Default.RestAcceptedOperationDto );
		Assert.NotNull( acceptedDto );
		Assert.Equal( "pdm.execute_checkout", acceptedDto!.OperationName );

		// Stream SSE events for the operation (replays backlog + live events until terminal completion)
		InMemoryHttpResponse sseRes = await harness.SendAsync( "GET", acceptedDto.EventsUrl );
		Assert.Equal( 200, sseRes.StatusCode );
		Assert.StartsWith( "text/event-stream", sseRes.ContentType, StringComparison.OrdinalIgnoreCase );
		Assert.Contains( "event: progress", sseRes.BodyText, StringComparison.Ordinal );
		Assert.Contains( "pdm.execute_checkout", sseRes.BodyText, StringComparison.Ordinal );

		// Poll status after completion
		InMemoryHttpResponse statusRes = await harness.SendAsync( "GET", acceptedDto.StatusUrl );
		Assert.Equal( 200, statusRes.StatusCode );
		RestOperationSnapshotDto? snap = JsonSerializer.Deserialize( statusRes.BodyText, RestJsonContext.Default.RestOperationSnapshotDto );
		Assert.NotNull( snap );
		Assert.Equal( OperationJobStatus.Completed, snap!.Status );
		Assert.NotNull( snap.Outcome );

		// Cancel on completed job returns 409 Conflict
		InMemoryHttpResponse cancelCompleted = await harness.SendAsync( "POST", $"{acceptedDto.StatusUrl}/cancel" );
		Assert.Equal( 409, cancelCompleted.StatusCode );

		// ?wait=true returns 200 OK synchronously with outcome
		InMemoryHttpResponse waitRes = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/checkout/execute",
			queryString: "?wait=true",
			bodyJson: "{\"entryIds\":[13]}" );
		Assert.Equal( 200, waitRes.StatusCode );
		CheckoutOutcomeDto? outcome = JsonSerializer.Deserialize( waitRes.BodyText, PdmContractsJsonContext.Default.CheckoutOutcomeDto );
		Assert.Equal( [ 13 ], outcome!.CheckedOutEntryIds );

		// PUT preview upload
		InMemoryHttpResponse putPreview = await harness.SendAsync(
			"PUT",
			"/api/v1/versions/77/preview",
			bodyBytes: [ 1, 2, 3, 4 ] );
		Assert.Equal( 200, putPreview.StatusCode );
		PreviewUploadOutcomeDto? uploadDto = JsonSerializer.Deserialize( putPreview.BodyText, PdmContractsJsonContext.Default.PreviewUploadOutcomeDto );
		Assert.True( uploadDto!.Uploaded );
		Assert.Equal( 4, uploadDto.ByteLength );

		// Domain event SSE stream (/api/v1/events/stream) with replay via afterSequence
		using( host.OperationLock.TryAcquire( "test.op", "tester" ) )
		{
		}
		using CancellationTokenSource sseCts = new( TimeSpan.FromMilliseconds( 250 ) );
		try
		{
			InMemoryHttpResponse domainSse = await harness.SendAsync(
				"GET",
				"/api/v1/events/stream",
				"?afterSequence=0",
				ct: sseCts.Token );
			Assert.Equal( 200, domainSse.StatusCode );
			Assert.Contains( "event: domain_event", domainSse.BodyText, StringComparison.Ordinal );
			Assert.Contains( "OperationLockChanged", domainSse.BodyText, StringComparison.Ordinal );
		}
		catch( OperationCanceledException )
		{
			// Expected when SSE stream is cancelled after replay
		}
	}

	[Fact]
	public async Task OpenApiEndpoint_GeneratesDocument_CoveringV1Routes()
	{
		PdmAdapterHost host = CreateHost();
		await using InMemoryRestHarness harness = await InMemoryRestHarness.CreateAsync( host );

		InMemoryHttpResponse openapi = await harness.SendAsync( "GET", "/openapi/v1.json" );
		Assert.Equal( 200, openapi.StatusCode );

		using JsonDocument doc = JsonDocument.Parse( openapi.BodyText );
		JsonElement paths = doc.RootElement.GetProperty( "paths" );
		Assert.True( paths.TryGetProperty( "/api/v1/session", out _ ) );
		Assert.True( paths.TryGetProperty( "/api/v1/workflows/{op}/plan", out _ ) );
		Assert.True( paths.TryGetProperty( "/api/v1/workflows/{op}/execute", out _ ) );
		Assert.True( paths.TryGetProperty( "/api/v1/operations/{opId}/events", out _ ) );
		Assert.True( paths.TryGetProperty( "/api/v1/graph/dependencies", out _ ) );
	}

	[Fact]
	public async Task HeadlessSafeDefault_BlocksDestructiveWorkflowFlags_AndAllowsNonDestructive()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		RestFakeWorkflowService workflow = new();
		PdmAdapterHost host = CreateHost( session: session, workflow: workflow );
		await using InMemoryRestHarness harness = await InMemoryRestHarness.CreateAsync( host );

		InMemoryHttpResponse getLatestDenied = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/get-latest/execute",
			bodyJson: """{"entryIds":[1],"overwriteLocalModified":true}""" );
		Assert.Equal( 403, getLatestDenied.StatusCode );
		Assert.Contains( "policy-denied", getLatestDenied.BodyText, StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_get_latest", workflow.InvokedOperations );

		InMemoryHttpResponse unCheckoutDenied = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/uncheckout/execute",
			bodyJson: """{"entryIds":[1],"revertLocalChanges":true}""" );
		Assert.Equal( 403, unCheckoutDenied.StatusCode );
		Assert.Contains( "policy-denied", unCheckoutDenied.BodyText, StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_uncheckout", workflow.InvokedOperations );

		InMemoryHttpResponse downloadDenied = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/download-versions/execute",
			bodyJson: """{"versionIds":[55],"conflictResolution":"Overwrite"}""" );
		Assert.Equal( 403, downloadDenied.StatusCode );
		Assert.Contains( "policy-denied", downloadDenied.BodyText, StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_download_versions", workflow.InvokedOperations );

		InMemoryHttpResponse getLatestOk = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/get-latest/execute",
			queryString: "?wait=true",
			bodyJson: """{"entryIds":[1],"overwriteLocalModified":false}""" );
		Assert.Equal( 200, getLatestOk.StatusCode );
		Assert.Contains( "pdm.execute_get_latest", workflow.InvokedOperations );

		InMemoryHttpResponse unCheckoutOk = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/uncheckout/execute",
			queryString: "?wait=true",
			bodyJson: """{"entryIds":[1],"revertLocalChanges":false}""" );
		Assert.Equal( 200, unCheckoutOk.StatusCode );
		Assert.Contains( "pdm.execute_uncheckout", workflow.InvokedOperations );

		InMemoryHttpResponse downloadOk = await harness.SendAsync(
			"POST",
			"/api/v1/workflows/download-versions/execute",
			queryString: "?wait=true",
			bodyJson: """{"versionIds":[55],"conflictResolution":"Skip"}""" );
		Assert.Equal( 200, downloadOk.StatusCode );
		Assert.Contains( "pdm.execute_download_versions", workflow.InvokedOperations );
	}

	private static PdmAdapterHost CreateHost(
		FakeSessionContext? session = null,
		IPdmReadClient? reads = null,
		IPdmWorkflowService? workflow = null )
	{
		return new PdmAdapterHostBuilder()
			.WithPolicy( session?.Policy ?? PdmExecutionPolicy.DesktopDefault )
			.WithSessionContext( session ?? new FakeSessionContext( PdmExecutionPolicy.DesktopDefault ) )
			.WithReadClient( reads ?? new RestFakeReadClient() )
			.WithWorkflowService( workflow ?? new RestFakeWorkflowService() )
			.WithGraphService( new RestFakeGraphService() )
			.WithLocalFileWatcher( new NoOpWatcher() )
			.Build();
	}

	private sealed record InMemoryHttpResponse(
		int StatusCode,
		string? ContentType,
		IReadOnlyDictionary<string, string> Headers,
		byte[] BodyBytes )
	{
		public string BodyText => Encoding.UTF8.GetString( BodyBytes );
	}

	private sealed class InMemoryRestHarness : IAsyncDisposable
	{
		private readonly WebApplication _app;
		private readonly InMemoryWebServer _server;

		private InMemoryRestHarness( WebApplication app, InMemoryWebServer server )
		{
			_app = app;
			_server = server;
		}

		public static async Task<InMemoryRestHarness> CreateAsync( PdmAdapterHost host )
		{
			InMemoryWebServer server = new();
			WebApplicationBuilder builder = WebApplication.CreateBuilder();
			builder.Services.ConfigureWyrmPdmRestServices( host );
			builder.Services.RemoveAll<IServer>();
			builder.Services.AddSingleton<IServer>( server );

			WebApplication app = builder.Build();
			app.MapWyrmPdmRestEndpoints();
			await app.StartAsync().ConfigureAwait( false );
			return new InMemoryRestHarness( app, server );
		}

		public Task<InMemoryHttpResponse> SendAsync(
			string method,
			string path,
			string? queryString = null,
			string? bodyJson = null,
			byte[]? bodyBytes = null,
			IReadOnlyDictionary<string, string>? headers = null,
			CancellationToken ct = default )
		{
			byte[]? payload = bodyBytes ?? ( bodyJson is not null ? Encoding.UTF8.GetBytes( bodyJson ) : null );
			string? contentType = bodyJson is not null ? "application/json" : ( bodyBytes is not null ? "application/octet-stream" : null );
			return _server.DispatchAsync( method, path, queryString, payload, contentType, headers, ct );
		}

		public ValueTask DisposeAsync() => _app.DisposeAsync();
	}

	private sealed class InMemoryWebServer : IServer
	{
		private Func<string, string, string?, byte[]?, string?, IReadOnlyDictionary<string, string>?, CancellationToken, Task<InMemoryHttpResponse>>? _dispatcher;
		public IFeatureCollection Features { get; } = new FeatureCollection();

		public Task StartAsync<TContext>( IHttpApplication<TContext> application, CancellationToken cancellationToken ) where TContext : notnull
		{
			_dispatcher = async ( method, path, queryString, payload, contentType, headers, ct ) =>
			{
				DefaultHttpContext ctx = new();
				ctx.Request.Method = method;
				ctx.Request.Path = path;
				if( !string.IsNullOrEmpty( queryString ) )
					ctx.Request.QueryString = new QueryString( queryString );
				if( contentType is not null )
					ctx.Request.ContentType = contentType;
				if( payload is not null )
				{
					ctx.Request.Body = new MemoryStream( payload );
					ctx.Request.ContentLength = payload.Length;
				}
				if( headers is not null )
				{
					foreach( KeyValuePair<string, string> kv in headers )
						ctx.Request.Headers[ kv.Key ] = kv.Value;
				}

				MemoryStream responseStream = new();
				ctx.Response.Body = responseStream;

				FeatureCollection requestFeatures = new();
				requestFeatures.Set<IHttpRequestFeature>( ctx.Features.Get<IHttpRequestFeature>()! );
				requestFeatures.Set<IHttpResponseFeature>( ctx.Features.Get<IHttpResponseFeature>()! );
				requestFeatures.Set<IHttpRequestBodyDetectionFeature>( new SimpleRequestBodyDetectionFeature( payload is { Length: > 0 } ) );
				requestFeatures.Set<IHttpResponseBodyFeature>( new StreamResponseBodyFeature( responseStream ) );
				requestFeatures.Set<IHttpRequestLifetimeFeature>( new SimpleRequestLifetimeFeature( ct ) );

				TContext appCtx = application.CreateContext( requestFeatures );
				Exception? error = null;
				try
				{
					await application.ProcessRequestAsync( appCtx ).ConfigureAwait( false );
				}
				catch( Exception ex )
				{
					error = ex;
					if( ex is not OperationCanceledException )
						throw;
				}
				finally
				{
					application.DisposeContext( appCtx, error );
				}

				IHttpResponseFeature respFeature = requestFeatures.Get<IHttpResponseFeature>()!;
				Dictionary<string, string> outHeaders = new( StringComparer.OrdinalIgnoreCase );
				foreach( KeyValuePair<string, Microsoft.Extensions.Primitives.StringValues> h in respFeature.Headers )
					outHeaders[ h.Key ] = h.Value.ToString();

				return new InMemoryHttpResponse(
					respFeature.StatusCode,
					outHeaders.GetValueOrDefault( "Content-Type" ),
					outHeaders,
					responseStream.ToArray() );
			};
			return Task.CompletedTask;
		}

		public Task<InMemoryHttpResponse> DispatchAsync(
			string method,
			string path,
			string? queryString,
			byte[]? payload,
			string? contentType,
			IReadOnlyDictionary<string, string>? headers,
			CancellationToken ct )
		{
			if( _dispatcher is null )
				throw new InvalidOperationException( "Server has not started." );
			return _dispatcher( method, path, queryString, payload, contentType, headers, ct );
		}

		public Task StopAsync( CancellationToken cancellationToken ) => Task.CompletedTask;
		public void Dispose() { }

		private sealed class SimpleRequestBodyDetectionFeature( bool canHaveBody ) : IHttpRequestBodyDetectionFeature
		{
			public bool CanHaveBody { get; } = canHaveBody;
		}

		private sealed class SimpleRequestLifetimeFeature( CancellationToken ct ) : IHttpRequestLifetimeFeature
		{
			public CancellationToken RequestAborted { get; set; } = ct;
			public void Abort() { }
		}
	}

	private sealed class NoOpWatcher : ILocalFileWatcher
	{
		public event Action<IReadOnlyList<LocalFileChange>>? Changed { add { } remove { } }
		public event Action? Overflowed { add { } remove { } }
		public void Watch( string? folder ) { }
	}

	private sealed class RestFakeGraphService : IDependencyGraphService
	{
		public Task<PdmResult<DependencyGraph>> LoadAsync( IReadOnlyList<int> entryIds, GraphDirection direction, CancellationToken ct = default )
			=> Task.FromResult( PdmResult<DependencyGraph>.Success(
				new DependencyGraph( entryIds, [ new GraphNode( entryIds[ 0 ], "part.sldprt", "sldprt", 512, "CAD", 42, false, false, "root\\part.sldprt" ) ], [], false ) ) );
	}

	private sealed class RestFakeReadClient : IPdmReadClient
	{
		private readonly FakeReadClient _inner = new();
		public IOdooReadOnlyGateway ReadOnlyGateway => _inner.ReadOnlyGateway;
		public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default ) => _inner.ProbeServerAsync( query, ct );
		public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default )
			=> Task.FromResult( PdmResult<SessionStatusDto>.Success( new SessionStatusDto( true, 42, "tester", "pdm", "https://odoo.test", 7, "NODE", 1, ".", "." ) ) );
		public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default ) => _inner.GetLookupTablesAsync( query, ct );
		public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default ) => _inner.IsCurrentUserPdmAdminAsync( ct );
		public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.GetDirectoryTreeAsync( query, progress, ct );
		public Task<PdmResult<IReadOnlyList<DirectorySummaryDto>>> FindDirectoriesAsync( FindDirectoriesQuery query, CancellationToken ct = default ) => _inner.FindDirectoriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<int>>> GetDirectoryEntryIdsAsync( DirectoryEntryIdsQuery query, CancellationToken ct = default ) => _inner.GetDirectoryEntryIdsAsync( query, ct );
		public Task<PdmResult<EntryListPageDto>> ListDirectoryEntriesAsync( ListEntriesQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ListDirectoryEntriesAsync( query, progress, ct );
		public Task<PdmResult<EntryDto?>> RefreshEntryStatusAsync( RefreshEntryQuery query, CancellationToken ct = default ) => _inner.RefreshEntryStatusAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionHistoryDto>>> GetEntryHistoryAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryHistoryAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryParentsAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryParentsAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryChildrenAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryChildrenAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionPropertyDto>>> GetEntryPropertiesAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryPropertiesAsync( query, ct );
		public Task<PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>> GetVersionsBatchAsync( IReadOnlyList<int> versionIds, CancellationToken ct = default ) => _inner.GetVersionsBatchAsync( versionIds, ct );
		public Task<PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>> GetEntryDetailsBatchAsync( BatchEntryDetailsQuery query, CancellationToken ct = default ) => _inner.GetEntryDetailsBatchAsync( query, ct );
		public Task<PdmResult<SearchResultsDto>> SearchEntriesAsync( SearchEntriesQuery query, CancellationToken ct = default ) => _inner.SearchEntriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<SearchablePropertyDto>>> GetSearchablePropertiesAsync( CancellationToken ct = default ) => _inner.GetSearchablePropertiesAsync( ct );
		public Task<PdmResult<PreviewImageDto?>> GetPreviewImageAsync( PreviewImageQuery query, CancellationToken ct = default )
			=> Task.FromResult( PdmResult<PreviewImageDto?>.Success( new PreviewImageDto( query.VersionId ?? 42, [ 0x89, 0x50, 0x4E, 0x47 ], "image/png" ) ) );
		public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default )
		{
			MemoryStream stream = new( Encoding.UTF8.GetBytes( "CAD-BYTES" ) );
			return Task.FromResult( PdmResult<VersionContentStream>.Success( new VersionContentStream( query.VersionId, "part.sldprt", stream.Length, "abc123", stream ) ) );
		}
		public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default ) => _inner.GetResumableDownloadAsync( ct );
	}

	private sealed class RestFakeWorkflowService : IPdmWorkflowService
	{
		private readonly FakeWorkflowService _inner = new();
		public IReadOnlyList<string> InvokedOperations => _inner.InvokedOperations;
		public int DelayBeforeCompleteMs { get; set; }
		public PdmError? NextCheckoutError { get; set; }

		public IPdmOperationLock OperationLock => _inner.OperationLock;
		public bool HasActiveCommit => _inner.HasActiveCommit;
		public Task<PdmResult<SessionStatusDto>> SignInAsync( SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.SignInAsync( command, progress, ct );
		public Task<PdmResult> SignOutAsync( CancellationToken ct = default ) => _inner.SignOutAsync( ct );
		public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync( PlanGetLatestRequest request, CancellationToken ct = default ) => _inner.PlanGetLatestAsync( request, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync( ExecuteGetLatestCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteGetLatestAsync( command, progress, pause, ct );
		public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync( PlanCheckoutRequest request, CancellationToken ct = default ) => _inner.PlanCheckoutAsync( request, ct );
		public async Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync( ExecuteCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			if( NextCheckoutError is { } err )
			{
				NextCheckoutError = null;
				return PdmResult<CheckoutOutcomeDto>.Failure( err );
			}
			progress?.Report( new PdmProgressEvent( "job", "pdm.execute_checkout", PdmProgressKind.ItemProcessed, "Checkout", 1, 1, 0, 0, 0, "Checked out", DateTimeOffset.UtcNow ) );
			if( DelayBeforeCompleteMs > 0 )
				await Task.Delay( DelayBeforeCompleteMs, ct ).ConfigureAwait( false );
			return await _inner.ExecuteCheckoutAsync( command, progress, pause, ct ).ConfigureAwait( false );
		}
		public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync( PlanUnCheckoutRequest request, CancellationToken ct = default ) => _inner.PlanUnCheckoutAsync( request, ct );
		public Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync( ExecuteUnCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteUnCheckoutAsync( command, progress, ct );
		public Task<PdmResult<CommitPlanDto>> PlanCommitAsync( PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.PlanCommitAsync( request, progress, ct );
		public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync( ExecuteCommitCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteCommitAsync( command, progress, pause, ct );
		public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync( PlanLogicalDeleteRequest request, CancellationToken ct = default ) => _inner.PlanLogicalDeleteAsync( request, ct );
		public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync( ExecuteLogicalDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteLogicalDeleteAsync( command, progress, ct );
		public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync( PlanRestoreRequest request, CancellationToken ct = default ) => _inner.PlanRestoreDeletedAsync( request, ct );
		public Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync( ExecuteRestoreCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecuteRestoreDeletedAsync( command, progress, ct );
		public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync( PlanPermanentDeleteRequest request, CancellationToken ct = default ) => _inner.PlanPermanentDeleteAsync( request, ct );
		public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync( ExecutePermanentDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecutePermanentDeleteAsync( command, progress, ct );
		public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync( PlanVersionDownloadRequest request, CancellationToken ct = default ) => _inner.PlanVersionDownloadAsync( request, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync( ExecuteDownloadVersionsCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteDownloadVersionsAsync( command, progress, pause, ct );
		public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync( UploadPreviewImageCommand command, CancellationToken ct = default ) => _inner.UploadPreviewImageAsync( command, ct );
		public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync( PlanLocalDeleteRequest request, CancellationToken ct = default ) => _inner.PlanLocalDeleteAsync( request, ct );
		public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync( ExecuteLocalDeleteCommand command, CancellationToken ct = default ) => _inner.ExecuteLocalDeleteAsync( command, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync( IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteResumeDownloadAsync( progress, pause, ct );
		public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default ) => _inner.ClearResumableDownloadAsync( ct );
		public bool PrepareForShutdown() => _inner.PrepareForShutdown();
		public Task WaitActiveCommitCleanupAsync( TimeSpan timeout ) => _inner.WaitActiveCommitCleanupAsync( timeout );
	}
}
