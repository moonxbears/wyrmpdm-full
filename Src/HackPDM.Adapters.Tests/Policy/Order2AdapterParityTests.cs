using System.IO.Pipelines;
using System.Text;
using System.Text.Json;

using Google.Rpc;

using Grpc.Core;

using HackPDM.Adapters.Common;
using HackPDM.Adapters.GraphQl;
using HackPDM.Adapters.Grpc;
using HackPDM.Adapters.Grpc.V1;
using HackPDM.Adapters.Mcp;
using HackPDM.Adapters.Rest;
using HackPDM.Adapters.Tests.Grpc;

using HotChocolate;
using HotChocolate.Execution;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

using WyrmPDM.Sdk;

using ProtoV1 = HackPDM.Adapters.Grpc.V1;

namespace HackPDM.Adapters.Tests.Policy;

public sealed class Order2AdapterParityTests
{
	[Fact]
	public async Task P0_3_PolicyGuard_RejectsDeleteUnmodifiedLocalFiles_AndForceOtherMachine_AcrossAllFiveAdapterHosts()
	{
		PdmExecutionPolicy denyDestructive = PdmExecutionPolicy.HeadlessSafeDefault with { RequirePlanConfirmationToken = false };
		PdmExecutionPolicy allowDestructive = PdmExecutionPolicy.HeadlessSafeDefault with { AllowDestructive = true, RequirePlanConfirmationToken = false };

		// 1. PolicyGuardedWorkflowService (Core / WyrmPdmClient)
		{
			FakeSessionContext session = new( denyDestructive );
			SpyWorkflowService wf = new();
			PolicyGuardedWorkflowService guarded = new( wf, session, new PdmPolicyGate(), new CompositeOperationCatalog() );

			PdmResult<DeleteOutcomeDto> delDenied = await guarded.ExecuteLogicalDeleteAsync(
				new ExecuteLogicalDeleteCommand( [ 1 ], ExpectedPlanDigest: "digest-del", DeleteUnmodifiedLocalFiles: true ) );
			Assert.False( delDenied.IsSuccess );
			Assert.Equal( PdmErrorCode.PolicyDenied, delDenied.Error?.Code );

			PdmResult<UnCheckoutOutcomeDto> uncoDenied = await guarded.ExecuteUnCheckoutAsync(
				new ExecuteUnCheckoutCommand( [ 2 ], ExpectedPlanDigest: "digest-unco", ForceOtherMachine: true ) );
			Assert.False( uncoDenied.IsSuccess );
			Assert.Equal( PdmErrorCode.PolicyDenied, uncoDenied.Error?.Code );
			Assert.Empty( wf.InvokedOperations );

			session.Policy = allowDestructive;
			PdmResult<DeleteOutcomeDto> delOk = await guarded.ExecuteLogicalDeleteAsync(
				new ExecuteLogicalDeleteCommand( [ 1 ], ExpectedPlanDigest: "digest-del", DeleteUnmodifiedLocalFiles: true ) );
			Assert.True( delOk.IsSuccess );
			Assert.True( wf.LastLogicalDelete?.DeleteUnmodifiedLocalFiles );

			PdmResult<UnCheckoutOutcomeDto> uncoOk = await guarded.ExecuteUnCheckoutAsync(
				new ExecuteUnCheckoutCommand( [ 2 ], ExpectedPlanDigest: "digest-unco", ForceOtherMachine: true ) );
			Assert.True( uncoOk.IsSuccess );
			Assert.True( wf.LastUnCheckout?.ForceOtherMachine );
		}

		// 2. REST (RestWorkflowDispatcher)
		{
			FakeSessionContext session = new( denyDestructive );
			SpyWorkflowService wf = new();
			PdmAdapterHost host = CreateHost( session, new SpyReadClient(), wf, denyDestructive );
			await using InMemoryRestHarness harness = await InMemoryRestHarness.CreateAsync( host );

			InMemoryHttpResponse delDenied = await harness.SendAsync(
				"POST",
				"/api/v1/workflows/logical-delete/execute",
				queryString: "?wait=true",
				bodyJson: JsonSerializer.Serialize(
					new ExecuteLogicalDeleteCommand( [ 1 ], ExpectedPlanDigest: "digest-del", DeleteUnmodifiedLocalFiles: true ),
					PdmContractsJsonContext.Default.ExecuteLogicalDeleteCommand ) );
			Assert.Equal( 403, delDenied.StatusCode );
			Assert.Contains( "policy-denied", delDenied.BodyText, StringComparison.Ordinal );

			InMemoryHttpResponse uncoDenied = await harness.SendAsync(
				"POST",
				"/api/v1/workflows/uncheckout/execute",
				queryString: "?wait=true",
				bodyJson: JsonSerializer.Serialize(
					new ExecuteUnCheckoutCommand( [ 2 ], ExpectedPlanDigest: "digest-unco", ForceOtherMachine: true ),
					PdmContractsJsonContext.Default.ExecuteUnCheckoutCommand ) );
			Assert.Equal( 403, uncoDenied.StatusCode );
			Assert.Contains( "policy-denied", uncoDenied.BodyText, StringComparison.Ordinal );
			Assert.Empty( wf.InvokedOperations );

			session.Policy = allowDestructive;
			InMemoryHttpResponse delOk = await harness.SendAsync(
				"POST",
				"/api/v1/workflows/logical-delete/execute",
				queryString: "?wait=true",
				bodyJson: JsonSerializer.Serialize(
					new ExecuteLogicalDeleteCommand( [ 1 ], ExpectedPlanDigest: "digest-del", DeleteUnmodifiedLocalFiles: true ),
					PdmContractsJsonContext.Default.ExecuteLogicalDeleteCommand ) );
			Assert.Equal( 200, delOk.StatusCode );
			Assert.True( wf.LastLogicalDelete?.DeleteUnmodifiedLocalFiles );

			InMemoryHttpResponse uncoOk = await harness.SendAsync(
				"POST",
				"/api/v1/workflows/uncheckout/execute",
				queryString: "?wait=true",
				bodyJson: JsonSerializer.Serialize(
					new ExecuteUnCheckoutCommand( [ 2 ], ExpectedPlanDigest: "digest-unco", ForceOtherMachine: true ),
					PdmContractsJsonContext.Default.ExecuteUnCheckoutCommand ) );
			Assert.Equal( 200, uncoOk.StatusCode );
			Assert.True( wf.LastUnCheckout?.ForceOtherMachine );
		}

		// 3. gRPC (PdmWorkflowGrpcService)
		{
			FakeSessionContext session = new( denyDestructive );
			SpyWorkflowService wf = new();
			await using GrpcTestHost host = await GrpcTestHost.StartAsync( session, new SpyReadClient(), wf );
			ProtoV1.PdmWorkflowService.PdmWorkflowServiceClient grpcClient = new( host.Channel );

			RpcException delEx = await Assert.ThrowsAsync<RpcException>( async () =>
				await grpcClient.ExecuteLogicalDelete( new ExecuteLogicalDeleteRequest
				{
					EntryIds = { 1 },
					ExpectedPlanDigest = "digest-del",
					DeleteUnmodifiedLocalFiles = true,
				} ).ResponseStream.MoveNext( CancellationToken.None ) );
			Assert.Equal( StatusCode.PermissionDenied, delEx.StatusCode );
			Assert.True( GrpcErrorMapper.TryExtractErrorInfo( delEx, out ErrorInfo? delInfo ) );
			Assert.Equal( "POLICY_DENIED", delInfo!.Reason );

			RpcException uncoEx = await Assert.ThrowsAsync<RpcException>( async () =>
				await grpcClient.ExecuteUnCheckout( new ExecuteUnCheckoutRequest
				{
					EntryIds = { 2 },
					ExpectedPlanDigest = "digest-unco",
					ForceOtherMachine = true,
				} ).ResponseStream.MoveNext( CancellationToken.None ) );
			Assert.Equal( StatusCode.PermissionDenied, uncoEx.StatusCode );
			Assert.True( GrpcErrorMapper.TryExtractErrorInfo( uncoEx, out ErrorInfo? uncoInfo ) );
			Assert.Equal( "POLICY_DENIED", uncoInfo!.Reason );
			Assert.Empty( wf.InvokedOperations );

			session.Policy = allowDestructive;
			using AsyncServerStreamingCall<DeleteOperationEvent> delStream = grpcClient.ExecuteLogicalDelete( new ExecuteLogicalDeleteRequest
			{
				EntryIds = { 1 },
				ExpectedPlanDigest = "digest-del",
				DeleteUnmodifiedLocalFiles = true,
			} );
			while( await delStream.ResponseStream.MoveNext( CancellationToken.None ) )
			{
			}
			Assert.True( wf.LastLogicalDelete?.DeleteUnmodifiedLocalFiles );

			using AsyncServerStreamingCall<UnCheckoutOperationEvent> uncoStream = grpcClient.ExecuteUnCheckout( new ExecuteUnCheckoutRequest
			{
				EntryIds = { 2 },
				ExpectedPlanDigest = "digest-unco",
				ForceOtherMachine = true,
			} );
			while( await uncoStream.ResponseStream.MoveNext( CancellationToken.None ) )
			{
			}
			Assert.True( wf.LastUnCheckout?.ForceOtherMachine );
		}

		// 4. GraphQL (Mutation)
		{
			FakeSessionContext session = new( denyDestructive );
			SpyWorkflowService wf = new();
			PdmAdapterHost host = CreateHost( session, new SpyReadClient(), wf, denyDestructive );
			IRequestExecutor executor = await new ServiceCollection().AddWyrmPdmGraphQl( host ).BuildRequestExecutorAsync();

			IOperationResult delRes = Assert.IsAssignableFrom<IOperationResult>(
				await executor.ExecuteAsync(
					"""
					mutation {
					  executeLogicalDelete(input: { entryIds: [1], expectedPlanDigest: "digest-del", deleteUnmodifiedLocalFiles: true }) {
					    operationId
					    error { code }
					  }
					}
					""" ) );
			Assert.Contains( "\"code\":\"POLICY_DENIED\"", CompactJson( delRes ), StringComparison.Ordinal );

			IOperationResult uncoRes = Assert.IsAssignableFrom<IOperationResult>(
				await executor.ExecuteAsync(
					"""
					mutation {
					  executeUnCheckout(input: { entryIds: [2], expectedPlanDigest: "digest-unco", forceOtherMachine: true }) {
					    operationId
					    error { code }
					  }
					}
					""" ) );
			Assert.Contains( "\"code\":\"POLICY_DENIED\"", CompactJson( uncoRes ), StringComparison.Ordinal );
			Assert.Empty( wf.InvokedOperations );
		}

		// 5. MCP (McpToolExecutor)
		{
			FakeSessionContext session = new( allowDestructive ); // Session allows destructive so tools are visible; serverPolicy denies unless overridden
			SpyWorkflowService wf = new();
			await using McpHarness mcp = await McpHarness.StartAsync( session, new SpyReadClient(), wf, denyDestructive );

			CallToolResult delDenied = await mcp.Client.CallToolAsync(
				"pdm_execute_logical_delete",
				new Dictionary<string, object?>
				{
					[ "entryIds" ] = new[] { 1 },
					[ "expectedPlanDigest" ] = "digest-del",
					[ "deleteUnmodifiedLocalFiles" ] = true,
				} );
			Assert.True( delDenied.IsError );
			McpErrorPayload? delErr = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( delDenied.Content ) ).Text,
				McpJsonContext.Default.McpErrorPayload );
			Assert.Equal( "policy_denied", delErr?.Code );

			CallToolResult uncoDenied = await mcp.Client.CallToolAsync(
				"pdm_execute_uncheckout",
				new Dictionary<string, object?>
				{
					[ "entryIds" ] = new[] { 2 },
					[ "expectedPlanDigest" ] = "digest-unco",
					[ "forceOtherMachine" ] = true,
				} );
			Assert.True( uncoDenied.IsError );
			McpErrorPayload? uncoErr = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( uncoDenied.Content ) ).Text,
				McpJsonContext.Default.McpErrorPayload );
			Assert.Equal( "policy_denied", uncoErr?.Code );
			Assert.Empty( wf.InvokedOperations );
		}
	}

	[Fact]
	public async Task TrailingOptionalDtoFields_PropagateAcrossWyrmPdmClient_Rest_Grpc_GraphQl_AndMcp()
	{
		PdmExecutionPolicy fullPolicy = PdmExecutionPolicy.DesktopDefault with { RequirePlanConfirmationToken = false };
		FakeSessionContext session = new( fullPolicy );
		SpyReadClient reads = new();
		SpyWorkflowService wf = new();

		// 1. WyrmPdmClient
		{
			PdmAdapterHost host = CreateHost( session, reads, wf, fullPolicy );
			await using IWyrmPdmClient client = WyrmPdmClient.FromHost( host, "sdk-tester" );

			SessionStatusDto st = ( await client.Vault.GetSessionStatusAsync() ).GetValueOrThrow();
			Assert.True( st.IsPdmAdmin );
			Assert.True( st.CredentialStoreDegraded );

			DirectoryTreeNodeDto tree = ( await client.Vault.GetDirectoryTreeAsync( new DirectoryTreeQuery( IncludeDeleted: true ) ) ).GetValueOrThrow();
			Assert.True( reads.LastTreeQuery?.IncludeDeleted );
			Assert.True( tree.Children[ 0 ].IsDeleted );

			EntryListPageDto page = ( await client.Vault.ListDirectoryEntriesAsync( new ListEntriesQuery( DirectoryId: 10, IncludeDeleted: true ) ) ).GetValueOrThrow();
			Assert.Equal( 77, page.Entries[ 0 ].CheckoutNodeId );
			Assert.Equal( "WS-CAD-02", page.Entries[ 0 ].CheckoutNodeName );

			await client.Vault.SearchEntriesAsync( new SearchEntriesQuery( PresentLocally: true, AllVersions: true ) );
			Assert.True( reads.LastSearchQuery?.PresentLocally );
			Assert.True( reads.LastSearchQuery?.AllVersions );

			UnCheckoutOutcomeDto unco = ( await client.Workflows.ExecuteUnCheckoutAsync( new ExecuteUnCheckoutCommand( [ 5 ] ) ) ).GetValueOrThrow();
			Assert.Equal( 2, unco.FailedCount );

			RestoreOutcomeDto restore = ( await client.Workflows.ExecuteRestoreDeletedAsync( new ExecuteRestoreCommand( DirectoryIds: [ 201, 202 ] ) ) ).GetValueOrThrow();
			Assert.Equal( [ 201, 202 ], restore.RestoredDirectoryIds );
			Assert.Equal( 2, restore.RestoredDirectoryCount );
		}

		// 2. REST
		{
			reads.ResetQueries();
			PdmAdapterHost host = CreateHost( session, reads, wf, fullPolicy );
			await using InMemoryRestHarness harness = await InMemoryRestHarness.CreateAsync( host );

			SessionStatusDto? st = JsonSerializer.Deserialize(
				( await harness.SendAsync( "GET", "/api/v1/session" ) ).BodyText,
				PdmContractsJsonContext.Default.SessionStatusDto );
			Assert.True( st?.IsPdmAdmin );
			Assert.True( st?.CredentialStoreDegraded );

			DirectoryTreeNodeDto? tree = JsonSerializer.Deserialize(
				( await harness.SendAsync( "GET", "/api/v1/directories/tree", "?includeDeleted=true" ) ).BodyText,
				PdmContractsJsonContext.Default.DirectoryTreeNodeDto );
			Assert.True( reads.LastTreeQuery?.IncludeDeleted );
			Assert.True( tree?.Children[ 0 ].IsDeleted );

			EntryListPageDto? entries = JsonSerializer.Deserialize(
				( await harness.SendAsync( "GET", "/api/v1/directories/10/entries", "?includeDeleted=true" ) ).BodyText,
				PdmContractsJsonContext.Default.EntryListPageDto );
			Assert.Equal( 77, entries?.Entries[ 0 ].CheckoutNodeId );
			Assert.Equal( "WS-CAD-02", entries?.Entries[ 0 ].CheckoutNodeName );

			await harness.SendAsync(
				"POST",
				"/api/v1/search/entries",
				bodyJson: JsonSerializer.Serialize( new SearchEntriesQuery( PresentLocally: true, AllVersions: true ), PdmContractsJsonContext.Default.SearchEntriesQuery ) );
			Assert.True( reads.LastSearchQuery?.PresentLocally );
			Assert.True( reads.LastSearchQuery?.AllVersions );

			UnCheckoutOutcomeDto? unco = JsonSerializer.Deserialize(
				( await harness.SendAsync(
					"POST",
					"/api/v1/workflows/uncheckout/execute",
					"?wait=true",
					JsonSerializer.Serialize( new ExecuteUnCheckoutCommand( [ 5 ] ), PdmContractsJsonContext.Default.ExecuteUnCheckoutCommand ) ) ).BodyText,
				PdmContractsJsonContext.Default.UnCheckoutOutcomeDto );
			Assert.Equal( 2, unco?.FailedCount );

			RestoreOutcomeDto? restore = JsonSerializer.Deserialize(
				( await harness.SendAsync(
					"POST",
					"/api/v1/workflows/restore-deleted/execute",
					"?wait=true",
					JsonSerializer.Serialize( new ExecuteRestoreCommand( DirectoryIds: [ 201, 202 ] ), PdmContractsJsonContext.Default.ExecuteRestoreCommand ) ) ).BodyText,
				PdmContractsJsonContext.Default.RestoreOutcomeDto );
			Assert.Equal( [ 201, 202 ], restore?.RestoredDirectoryIds );
			Assert.Equal( 2, restore?.RestoredDirectoryCount );
		}

		// 3. gRPC (ProtoMappers & Services)
		{
			reads.ResetQueries();
			await using GrpcTestHost host = await GrpcTestHost.StartAsync( session, reads, wf );
			PdmQueryService.PdmQueryServiceClient q = new( host.Channel );
			ProtoV1.PdmWorkflowService.PdmWorkflowServiceClient w = new( host.Channel );

			SessionStatusReply st = await q.GetSessionStatusAsync( new Empty() );
			Assert.True( st.IsPdmAdmin );
			Assert.True( st.CredentialStoreDegraded );

			DirectoryTreeNode tree = await q.GetDirectoryTreeAsync( new DirectoryTreeRequest { IncludeDeleted = true } );
			Assert.True( reads.LastTreeQuery?.IncludeDeleted );
			Assert.True( tree.Children[ 0 ].IsDeleted );

			EntryListPage entries = await q.ListEntriesAsync( new ListEntriesRequest { DirectoryId = 10, IncludeDeleted = true } );
			Assert.Equal( 77, entries.Entries[ 0 ].CheckoutNodeId );
			Assert.Equal( "WS-CAD-02", entries.Entries[ 0 ].CheckoutNodeName );

			await q.SearchEntriesAsync( new SearchEntriesRequest { PresentLocally = true, AllVersions = true } );
			Assert.True( reads.LastSearchQuery?.PresentLocally );
			Assert.True( reads.LastSearchQuery?.AllVersions );

			UnCheckoutOutcome? uncoOutcome = null;
			using AsyncServerStreamingCall<UnCheckoutOperationEvent> uncoCall = w.ExecuteUnCheckout( new ExecuteUnCheckoutRequest { EntryIds = { 5 } } );
			while( await uncoCall.ResponseStream.MoveNext( CancellationToken.None ) )
			{
				if( uncoCall.ResponseStream.Current.PayloadCase == UnCheckoutOperationEvent.PayloadOneofCase.Outcome )
					uncoOutcome = uncoCall.ResponseStream.Current.Outcome;
			}
			Assert.Equal( 2, uncoOutcome?.FailedCount );

			RestoreOutcome? restoreOutcome = null;
			using AsyncServerStreamingCall<RestoreOperationEvent> restoreCall = w.ExecuteRestoreDeleted( new ExecuteRestoreRequest { DirectoryIds = { 201, 202 } } );
			while( await restoreCall.ResponseStream.MoveNext( CancellationToken.None ) )
			{
				if( restoreCall.ResponseStream.Current.PayloadCase == RestoreOperationEvent.PayloadOneofCase.Outcome )
					restoreOutcome = restoreCall.ResponseStream.Current.Outcome;
			}
			Assert.Equal( new[] { 201, 202 }, restoreOutcome?.RestoredDirectoryIds );
			Assert.Equal( 2, restoreOutcome?.RestoredDirectoryCount );
		}

		// 4. GraphQL
		{
			reads.ResetQueries();
			PdmAdapterHost host = CreateHost( session, reads, wf, fullPolicy );
			IRequestExecutor executor = await new ServiceCollection().AddWyrmPdmGraphQl( host ).BuildRequestExecutorAsync();

			IOperationResult qRes = Assert.IsAssignableFrom<IOperationResult>(
				await executor.ExecuteAsync(
					"""
					query {
					  sessionStatus { isPdmAdmin credentialStoreDegraded }
					  directoryTree(includeDeleted: true) { id isDeleted children { id isDeleted } }
					  entries(directoryId: 10, includeDeleted: true) { entries { entryId checkoutNodeId checkoutNodeName } }
					  searchEntries(input: { presentLocally: true, allVersions: true }) { totalCount }
					}
					""" ) );
			Assert.Empty( qRes.Errors ?? [] );
			string qJson = CompactJson( qRes );
			Assert.Contains( "\"isPdmAdmin\":true", qJson, StringComparison.Ordinal );
			Assert.Contains( "\"credentialStoreDegraded\":true", qJson, StringComparison.Ordinal );
			Assert.Contains( "\"isDeleted\":true", qJson, StringComparison.Ordinal );
			Assert.Contains( "\"checkoutNodeId\":77", qJson, StringComparison.Ordinal );
			Assert.Contains( "\"checkoutNodeName\":\"WS-CAD-02\"", qJson, StringComparison.Ordinal );
			Assert.True( reads.LastTreeQuery?.IncludeDeleted );
			Assert.True( reads.LastSearchQuery?.PresentLocally );
			Assert.True( reads.LastSearchQuery?.AllVersions );

			IOperationResult uncoMut = Assert.IsAssignableFrom<IOperationResult>(
				await executor.ExecuteAsync(
					"mutation { executeUnCheckout(input: { entryIds: [5] }) { operationId error { code } } }" ) );
			Assert.Empty( uncoMut.Errors ?? [] );
			string uncoOpId = JsonDocument.Parse( uncoMut.ToJson() ).RootElement
				.GetProperty( "data" ).GetProperty( "executeUnCheckout" ).GetProperty( "operationId" ).GetString()!;
			PdmResult<UnCheckoutOutcomeDto>? uncoJob = await host.Jobs.WaitAsync<UnCheckoutOutcomeDto>( uncoOpId );
			Assert.Equal( 2, uncoJob!.Value.Value!.FailedCount );

			IOperationResult restoreMut = Assert.IsAssignableFrom<IOperationResult>(
				await executor.ExecuteAsync(
					"mutation { executeRestoreDeleted(input: { directoryIds: [201, 202] }) { operationId error { code } } }" ) );
			Assert.Empty( restoreMut.Errors ?? [] );
			string restoreOpId = JsonDocument.Parse( restoreMut.ToJson() ).RootElement
				.GetProperty( "data" ).GetProperty( "executeRestoreDeleted" ).GetProperty( "operationId" ).GetString()!;
			PdmResult<RestoreOutcomeDto>? restoreJob = await host.Jobs.WaitAsync<RestoreOutcomeDto>( restoreOpId );
			Assert.Equal( [ 201, 202 ], restoreJob!.Value.Value!.RestoredDirectoryIds );
			Assert.Equal( 2, restoreJob.Value.Value!.RestoredDirectoryCount );
		}

		// 5. MCP
		{
			reads.ResetQueries();
			await using McpHarness mcp = await McpHarness.StartAsync( session, reads, wf, fullPolicy );

			CallToolResult stRes = await mcp.Client.CallToolAsync( "pdm_session_status" );
			SessionStatusDto? st = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( stRes.Content ) ).Text,
				PdmContractsJsonContext.Default.SessionStatusDto );
			Assert.True( st?.IsPdmAdmin );
			Assert.True( st?.CredentialStoreDegraded );

			CallToolResult treeRes = await mcp.Client.CallToolAsync(
				"pdm_directory_tree",
				new Dictionary<string, object?> { [ "includeDeleted" ] = true } );
			DirectoryTreeNodeDto? tree = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( treeRes.Content ) ).Text,
				PdmContractsJsonContext.Default.DirectoryTreeNodeDto );
			Assert.True( reads.LastTreeQuery?.IncludeDeleted );
			Assert.True( tree?.Children[ 0 ].IsDeleted );

			CallToolResult entriesRes = await mcp.Client.CallToolAsync(
				"pdm_list_entries",
				new Dictionary<string, object?> { [ "directoryId" ] = 10, [ "includeDeleted" ] = true } );
			EntryListPageDto? entries = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( entriesRes.Content ) ).Text,
				PdmContractsJsonContext.Default.EntryListPageDto );
			Assert.Equal( 77, entries?.Entries[ 0 ].CheckoutNodeId );
			Assert.Equal( "WS-CAD-02", entries?.Entries[ 0 ].CheckoutNodeName );

			await mcp.Client.CallToolAsync(
				"pdm_search_entries",
				new Dictionary<string, object?> { [ "presentLocally" ] = true, [ "allVersions" ] = true } );
			Assert.True( reads.LastSearchQuery?.PresentLocally );
			Assert.True( reads.LastSearchQuery?.AllVersions );

			CallToolResult uncoRes = await mcp.Client.CallToolAsync(
				"pdm_execute_uncheckout",
				new Dictionary<string, object?> { [ "entryIds" ] = new[] { 5 } } );
			UnCheckoutOutcomeDto? unco = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( uncoRes.Content ) ).Text,
				PdmContractsJsonContext.Default.UnCheckoutOutcomeDto );
			Assert.Equal( 2, unco?.FailedCount );

			CallToolResult restoreRes = await mcp.Client.CallToolAsync(
				"pdm_execute_restore_deleted",
				new Dictionary<string, object?> { [ "directoryIds" ] = new[] { 201, 202 } } );
			RestoreOutcomeDto? restore = JsonSerializer.Deserialize(
				Assert.IsType<TextContentBlock>( Assert.Single( restoreRes.Content ) ).Text,
				PdmContractsJsonContext.Default.RestoreOutcomeDto );
			Assert.Equal( [ 201, 202 ], restore?.RestoredDirectoryIds );
			Assert.Equal( 2, restore?.RestoredDirectoryCount );
		}
	}

	private static PdmAdapterHost CreateHost(
		FakeSessionContext session,
		SpyReadClient reads,
		SpyWorkflowService wf,
		PdmExecutionPolicy policy )
		=> new PdmAdapterHostBuilder()
			.WithPolicy( policy )
			.WithSessionContext( session )
			.WithReadClient( reads )
			.WithWorkflowService( wf )
			.Build();

	private static string CompactJson( IOperationResult result )
	{
		using JsonDocument doc = JsonDocument.Parse( result.ToJson() );
		return JsonSerializer.Serialize( doc.RootElement );
	}

	private sealed class SpyReadClient : IPdmReadClient
	{
		private readonly FakeReadClient _inner = new();
		public DirectoryTreeQuery? LastTreeQuery { get; private set; }
		public SearchEntriesQuery? LastSearchQuery { get; private set; }

		public void ResetQueries()
		{
			LastTreeQuery = null;
			LastSearchQuery = null;
		}

		public IOdooReadOnlyGateway ReadOnlyGateway => _inner.ReadOnlyGateway;
		public Task<PdmResult<ServerProbeDto>> ProbeServerAsync( ProbeServerQuery query, CancellationToken ct = default ) => _inner.ProbeServerAsync( query, ct );

		public Task<PdmResult<SessionStatusDto>> GetSessionStatusAsync( CancellationToken ct = default )
			=> Task.FromResult( PdmResult<SessionStatusDto>.Success(
				new SessionStatusDto( true, 42, "alice", "pdm", "https://odoo.test", 7, "NODE", 1, "C:\\vault", "C:\\temp",
					VersionMismatchMessage: null, IsPdmAdmin: true, CredentialStoreDegraded: true ) ) );

		public Task<PdmResult<LookupTablesDto>> GetLookupTablesAsync( LookupTablesQuery query, CancellationToken ct = default ) => _inner.GetLookupTablesAsync( query, ct );
		public Task<PdmResult<bool>> IsCurrentUserPdmAdminAsync( CancellationToken ct = default ) => Task.FromResult( PdmResult<bool>.Success( true ) );

		public Task<PdmResult<DirectoryTreeNodeDto>> GetDirectoryTreeAsync( DirectoryTreeQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			LastTreeQuery = query;
			DirectoryTreeNodeDto tree = new(
				1, "root", "root", null, 1,
				[ new DirectoryTreeNodeDto( 2, "deleted_dir", "root\\deleted_dir", 1, 0, [], IsDeleted: true ) ],
				IsDeleted: false );
			return Task.FromResult( PdmResult<DirectoryTreeNodeDto>.Success( tree ) );
		}

		public Task<PdmResult<IReadOnlyList<DirectorySummaryDto>>> FindDirectoriesAsync( FindDirectoriesQuery query, CancellationToken ct = default ) => _inner.FindDirectoriesAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<int>>> GetDirectoryEntryIdsAsync( DirectoryEntryIdsQuery query, CancellationToken ct = default ) => _inner.GetDirectoryEntryIdsAsync( query, ct );

		public Task<PdmResult<EntryListPageDto>> ListDirectoryEntriesAsync( ListEntriesQuery query, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			EntryDto entry = new(
				"part.sldprt", "root\\part.sldprt", ".sldprt", "Part", "CAD", "bob", "C:\\vault\\part.sldprt",
				EntryId: 100, DirectoryId: 10, LatestVersionId: 200, Revision: 3, SizeBytes: 1024, Checksum: "abc",
				LocalDate: null, RemoteDate: null, Status: FileStatus.Co, Deleted: false, LocalOnly: false,
				CheckedOutToCurrentUser: false, CheckoutNodeId: 77, CheckoutNodeName: "WS-CAD-02" );
			return Task.FromResult( PdmResult<EntryListPageDto>.Success( new EntryListPageDto( [ entry ], 1, 0, 1 ) ) );
		}

		public Task<PdmResult<EntryDto?>> RefreshEntryStatusAsync( RefreshEntryQuery query, CancellationToken ct = default ) => _inner.RefreshEntryStatusAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionHistoryDto>>> GetEntryHistoryAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryHistoryAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryParentsAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryParentsAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionRelationDto>>> GetEntryChildrenAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryChildrenAsync( query, ct );
		public Task<PdmResult<IReadOnlyList<VersionPropertyDto>>> GetEntryPropertiesAsync( EntryDetailQuery query, CancellationToken ct = default ) => _inner.GetEntryPropertiesAsync( query, ct );
		public Task<PdmResult<IReadOnlyDictionary<int, VersionDetailDto>>> GetVersionsBatchAsync( IReadOnlyList<int> versionIds, CancellationToken ct = default ) => _inner.GetVersionsBatchAsync( versionIds, ct );
		public Task<PdmResult<IReadOnlyDictionary<int, EntryDetailsBundleDto>>> GetEntryDetailsBatchAsync( BatchEntryDetailsQuery query, CancellationToken ct = default ) => _inner.GetEntryDetailsBatchAsync( query, ct );

		public Task<PdmResult<SearchResultsDto>> SearchEntriesAsync( SearchEntriesQuery query, CancellationToken ct = default )
		{
			LastSearchQuery = query;
			return Task.FromResult( PdmResult<SearchResultsDto>.Success( new SearchResultsDto( [], 0, false ) ) );
		}

		public Task<PdmResult<IReadOnlyList<SearchablePropertyDto>>> GetSearchablePropertiesAsync( CancellationToken ct = default ) => _inner.GetSearchablePropertiesAsync( ct );
		public Task<PdmResult<PreviewImageDto?>> GetPreviewImageAsync( PreviewImageQuery query, CancellationToken ct = default ) => _inner.GetPreviewImageAsync( query, ct );
		public Task<PdmResult<VersionContentStream>> OpenVersionContentStreamAsync( ReadVersionContentQuery query, CancellationToken ct = default ) => _inner.OpenVersionContentStreamAsync( query, ct );
		public Task<PdmResult<DownloadResumeDto?>> GetResumableDownloadAsync( CancellationToken ct = default ) => _inner.GetResumableDownloadAsync( ct );
	}

	private sealed class SpyWorkflowService : IPdmWorkflowService
	{
		private readonly FakeWorkflowService _inner = new();
		public IReadOnlyList<string> InvokedOperations => _inner.InvokedOperations;
		public ExecuteLogicalDeleteCommand? LastLogicalDelete { get; private set; }
		public ExecuteUnCheckoutCommand? LastUnCheckout { get; private set; }
		public IPdmOperationLock OperationLock => _inner.OperationLock;
		public bool HasActiveCommit => _inner.HasActiveCommit;
		public Task<PdmResult<SessionStatusDto>> SignInAsync( SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.SignInAsync( command, progress, ct );
		public Task<PdmResult> SignOutAsync( CancellationToken ct = default ) => _inner.SignOutAsync( ct );
		public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync( Core.Contracts.PlanGetLatestRequest request, CancellationToken ct = default ) => _inner.PlanGetLatestAsync( request, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync( ExecuteGetLatestCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteGetLatestAsync( command, progress, pause, ct );
		public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync( Core.Contracts.PlanCheckoutRequest request, CancellationToken ct = default ) => _inner.PlanCheckoutAsync( request, ct );
		public Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync( ExecuteCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteCheckoutAsync( command, progress, pause, ct );
		public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync( Core.Contracts.PlanUnCheckoutRequest request, CancellationToken ct = default ) => _inner.PlanUnCheckoutAsync( request, ct );

		public async Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync( ExecuteUnCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			LastUnCheckout = command;
			await _inner.ExecuteUnCheckoutAsync( command, progress, ct ).ConfigureAwait( false );
			return PdmResult<UnCheckoutOutcomeDto>.Success( new UnCheckoutOutcomeDto( command.EntryIds, 0, 0, FailedCount: 2 ) );
		}

		public Task<PdmResult<CommitPlanDto>> PlanCommitAsync( Core.Contracts.PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.PlanCommitAsync( request, progress, ct );
		public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync( ExecuteCommitCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteCommitAsync( command, progress, pause, ct );
		public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync( Core.Contracts.PlanLogicalDeleteRequest request, CancellationToken ct = default ) => _inner.PlanLogicalDeleteAsync( request, ct );

		public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync( ExecuteLogicalDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			LastLogicalDelete = command;
			return _inner.ExecuteLogicalDeleteAsync( command, progress, ct );
		}

		public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync( Core.Contracts.PlanRestoreRequest request, CancellationToken ct = default ) => _inner.PlanRestoreDeletedAsync( request, ct );

		public async Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync( ExecuteRestoreCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			await _inner.ExecuteRestoreDeletedAsync( command, progress, ct ).ConfigureAwait( false );
			IReadOnlyList<int> dirIds = command.DirectoryIds ?? [];
			return PdmResult<RestoreOutcomeDto>.Success(
				new RestoreOutcomeDto( command.EntryIds ?? [], 0, RestoredDirectoryIds: dirIds, RestoredDirectoryCount: dirIds.Count ) );
		}

		public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync( Core.Contracts.PlanPermanentDeleteRequest request, CancellationToken ct = default ) => _inner.PlanPermanentDeleteAsync( request, ct );
		public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync( ExecutePermanentDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default ) => _inner.ExecutePermanentDeleteAsync( command, progress, ct );
		public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync( Core.Contracts.PlanVersionDownloadRequest request, CancellationToken ct = default ) => _inner.PlanVersionDownloadAsync( request, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync( ExecuteDownloadVersionsCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteDownloadVersionsAsync( command, progress, pause, ct );
		public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync( UploadPreviewImageCommand command, CancellationToken ct = default ) => _inner.UploadPreviewImageAsync( command, ct );
		public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync( Core.Contracts.PlanLocalDeleteRequest request, CancellationToken ct = default ) => _inner.PlanLocalDeleteAsync( request, ct );
		public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync( ExecuteLocalDeleteCommand command, CancellationToken ct = default ) => _inner.ExecuteLocalDeleteAsync( command, ct );
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync( IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default ) => _inner.ExecuteResumeDownloadAsync( progress, pause, ct );
		public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default ) => _inner.ClearResumableDownloadAsync( ct );
		public bool PrepareForShutdown() => _inner.PrepareForShutdown();
		public Task WaitActiveCommitCleanupAsync( TimeSpan timeout ) => _inner.WaitActiveCommitCleanupAsync( timeout );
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
			CancellationToken ct = default )
		{
			byte[]? payload = bodyJson is not null ? Encoding.UTF8.GetBytes( bodyJson ) : null;
			string? contentType = bodyJson is not null ? "application/json" : null;
			return _server.DispatchAsync( method, path, queryString, payload, contentType, ct );
		}

		public ValueTask DisposeAsync() => _app.DisposeAsync();
	}

	private sealed class InMemoryWebServer : IServer
	{
		private Func<string, string, string?, byte[]?, string?, CancellationToken, Task<InMemoryHttpResponse>>? _dispatcher;
		public IFeatureCollection Features { get; } = new FeatureCollection();

		public Task StartAsync<TContext>( IHttpApplication<TContext> application, CancellationToken cancellationToken ) where TContext : notnull
		{
			_dispatcher = async ( method, path, queryString, payload, contentType, ct ) =>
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

		public Task<InMemoryHttpResponse> DispatchAsync( string method, string path, string? queryString, byte[]? payload, string? contentType, CancellationToken ct )
			=> _dispatcher!( method, path, queryString, payload, contentType, ct );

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

	private sealed class McpHarness : IAsyncDisposable
	{
		private readonly ServiceProvider _sp;
		private readonly CancellationTokenSource _serverCts;
		private readonly Task _serverRunTask;
		public McpClient Client { get; }

		private McpHarness( ServiceProvider sp, CancellationTokenSource serverCts, Task serverRunTask, McpClient client )
		{
			_sp = sp;
			_serverCts = serverCts;
			_serverRunTask = serverRunTask;
			Client = client;
		}

		public static async Task<McpHarness> StartAsync(
			FakeSessionContext session,
			IPdmReadClient reads,
			IPdmWorkflowService workflow,
			PdmExecutionPolicy serverPolicy )
		{
			PdmAdapterHost host = new PdmAdapterHostBuilder()
				.WithPolicy( serverPolicy )
				.WithSessionContext( session )
				.WithReadClient( reads )
				.WithWorkflowService( workflow )
				.Build();

			Pipe clientToServer = new();
			Pipe serverToClient = new();

			ServiceCollection services = new();
			services
				.AddMcpServer()
				.WithStreamServerTransport( clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream() )
				.ConfigureWyrmPdmMcpServer( host, serverPolicy, "mcp-parity-test" );

			ServiceProvider sp = services.BuildServiceProvider();
			ModelContextProtocol.Server.McpServer server = sp.GetRequiredService<ModelContextProtocol.Server.McpServer>();

			CancellationTokenSource serverCts = new();
			Task serverRunTask = server.RunAsync( serverCts.Token );

			McpClient client = await McpClient.CreateAsync(
				new StreamClientTransport( clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream(), NullLoggerFactory.Instance ),
				loggerFactory: NullLoggerFactory.Instance,
				cancellationToken: CancellationToken.None );

			return new McpHarness( sp, serverCts, serverRunTask, client );
		}

		public async ValueTask DisposeAsync()
		{
			await Client.DisposeAsync().ConfigureAwait( false );
			await _serverCts.CancelAsync().ConfigureAwait( false );
			try
			{
				await _serverRunTask.ConfigureAwait( false );
			}
			catch( OperationCanceledException )
			{
			}
			_serverCts.Dispose();
			await _sp.DisposeAsync().ConfigureAwait( false );
		}
	}
}
