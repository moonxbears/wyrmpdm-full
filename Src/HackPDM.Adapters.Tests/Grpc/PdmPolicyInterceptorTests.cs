using System.Net;

using Google.Rpc;

using Grpc.Core;
using Grpc.Net.Client;

using HackPDM.Adapters.Grpc;
using HackPDM.Adapters.Grpc.V1;
using ProtoV1 = HackPDM.Adapters.Grpc.V1;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;

namespace HackPDM.Adapters.Tests.Grpc;

public sealed class PdmPolicyInterceptorTests
{
	[Fact]
	public async Task ReadOnlySession_AllowsQueriesPlansAndGraph_BlocksMutationsWithPermissionDenied()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.ReadOnlyDefault );
		FakeWorkflowService workflow = new();
		await using GrpcTestHost host = await GrpcTestHost.StartAsync( session, new FakeReadClient(), workflow );

		PdmQueryService.PdmQueryServiceClient queryClient = new( host.Channel );
		ProtoV1.PdmWorkflowService.PdmWorkflowServiceClient wfClient = new( host.Channel );
		PdmGraphService.PdmGraphServiceClient graphClient = new( host.Channel );

		// Queries and Plans succeed under ReadOnlyDefault
		DirectoryTreeNode tree = await queryClient.GetDirectoryTreeAsync( new DirectoryTreeRequest() );
		Assert.Equal( "root", tree.Name );

		ProtoV1.CheckoutPlan plan = await wfClient.PlanCheckoutAsync( new ProtoV1.PlanCheckoutRequest { EntryIds = { 10 } } );
		Assert.Equal( "digest-checkout", plan.PlanDigest );

		DependencyGraphReply graph = await graphClient.GetDependencyGraphAsync( new DependencyGraphRequest { EntryIds = { 10 } } );
		Assert.Empty( graph.Nodes );

		// Mutation is rejected before service method runs
		RpcException ex = await Assert.ThrowsAsync<RpcException>( async () =>
			await wfClient.ExecuteCheckout( new ExecuteCheckoutRequest { EntryIds = { 10 } } ).ResponseStream.MoveNext( CancellationToken.None ) );

		Assert.Equal( StatusCode.PermissionDenied, ex.StatusCode );
		Assert.True( GrpcErrorMapper.TryExtractErrorInfo( ex, out ErrorInfo? info ) );
		Assert.Equal( "POLICY_DENIED", info!.Reason );
		Assert.DoesNotContain( "pdm.execute_checkout", workflow.InvokedOperations );
	}

	[Fact]
	public async Task HeaderNarrowing_TightensPolicy_AndCannotRelaxSessionPolicy()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		FakeWorkflowService workflow = new();
		await using GrpcTestHost host = await GrpcTestHost.StartAsync( session, new FakeReadClient(), workflow );
		ProtoV1.PdmWorkflowService.PdmWorkflowServiceClient wfClient = new( host.Channel );

		// Even if client sends permissive headers, HeadlessSafeDefault (AllowDestructive=false) still denies LogicalDelete
		Metadata relaxedAttemptHeaders = new()
		{
			{ PdmPolicyInterceptor.CallerHeader, "rogue-caller" },
		};
		RpcException deniedDestructive = await Assert.ThrowsAsync<RpcException>( async () =>
			await wfClient.ExecuteLogicalDelete(
				new ExecuteLogicalDeleteRequest { EntryIds = { 5 } },
				headers: relaxedAttemptHeaders ).ResponseStream.MoveNext( CancellationToken.None ) );
		Assert.Equal( StatusCode.PermissionDenied, deniedDestructive.StatusCode );

		// Tightening with pdm:read scope blocks ExecuteCheckout even though session allows non-destructive mutations
		Metadata readOnlyHeaders = new()
		{
			{ PdmPolicyInterceptor.ScopesHeader, "pdm:read pdm:deny:pdm.plan_commit" },
		};
		RpcException readOnlyDenied = await Assert.ThrowsAsync<RpcException>( async () =>
			await wfClient.ExecuteCheckout(
				new ExecuteCheckoutRequest { EntryIds = { 5 } },
				headers: readOnlyHeaders ).ResponseStream.MoveNext( CancellationToken.None ) );
		Assert.Equal( StatusCode.PermissionDenied, readOnlyDenied.StatusCode );

		// Explicit denied operation via scope blocks PlanCommit
		RpcException deniedPlan = await Assert.ThrowsAsync<RpcException>( async () =>
			await wfClient.PlanCommitAsync( new ProtoV1.PlanCommitRequest(), headers: readOnlyHeaders ) );
		Assert.Equal( StatusCode.PermissionDenied, deniedPlan.StatusCode );
	}

	[Fact]
	public async Task RequirePlanConfirmationToken_BlocksPermanentDeleteWithoutDigest_AndAllowsWithDigest()
	{
		FakeSessionContext session = new( new PdmExecutionPolicy(
			ReadOnly: false,
			AllowDestructive: true,
			RequirePlanConfirmationToken: true ) );
		FakeWorkflowService workflow = new();
		await using GrpcTestHost host = await GrpcTestHost.StartAsync( session, new FakeReadClient(), workflow );
		ProtoV1.PdmWorkflowService.PdmWorkflowServiceClient wfClient = new( host.Channel );

		RpcException missingDigest = await Assert.ThrowsAsync<RpcException>( async () =>
			await wfClient.ExecutePermanentDelete( new ExecutePermanentDeleteRequest
			{
				EntryIds = { 9 },
				ConfirmPermanentDeletion = true,
			} ).ResponseStream.MoveNext( CancellationToken.None ) );

		Assert.Equal( StatusCode.FailedPrecondition, missingDigest.StatusCode );
		Assert.True( GrpcErrorMapper.TryExtractErrorInfo( missingDigest, out ErrorInfo? info ) );
		Assert.Equal( "PRECONDITION_FAILED", info!.Reason );
		Assert.DoesNotContain( "pdm.execute_permanent_delete", workflow.InvokedOperations );

		using AsyncServerStreamingCall<DeleteOperationEvent> call = wfClient.ExecutePermanentDelete( new ExecutePermanentDeleteRequest
		{
			EntryIds = { 9 },
			ConfirmPermanentDeletion = true,
			ExpectedPlanDigest = "digest-perm-delete",
		} );
		List<DeleteOperationEvent> events = [];
		while( await call.ResponseStream.MoveNext( CancellationToken.None ) )
			events.Add( call.ResponseStream.Current );

		DeleteOperationEvent finalEvent = Assert.Single( events, static e => e.PayloadCase == DeleteOperationEvent.PayloadOneofCase.Outcome );
		Assert.True( finalEvent.Outcome.IsPermanent );
		Assert.Contains( "pdm.execute_permanent_delete", workflow.InvokedOperations );
	}

	[Fact]
	public async Task UnauthenticatedSession_BlocksRequiresAuthMethods()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.DesktopDefault, isAuthenticated: false );
		await using GrpcTestHost host = await GrpcTestHost.StartAsync( session, new FakeReadClient(), new FakeWorkflowService() );
		PdmQueryService.PdmQueryServiceClient queryClient = new( host.Channel );

		RpcException ex = await Assert.ThrowsAsync<RpcException>( async () =>
			await queryClient.GetDirectoryTreeAsync( new DirectoryTreeRequest() ) );

		Assert.Equal( StatusCode.Unauthenticated, ex.StatusCode );
		Assert.True( GrpcErrorMapper.TryExtractErrorInfo( ex, out ErrorInfo? info ) );
		Assert.Equal( "UNAUTHENTICATED", info!.Reason );
	}
}

internal sealed class GrpcTestHost : IAsyncDisposable
{
	private readonly WebApplication _app;

	private GrpcTestHost( WebApplication app, GrpcChannel channel )
	{
		_app = app;
		Channel = channel;
	}

	public GrpcChannel Channel { get; }

	public static async Task<GrpcTestHost> StartAsync(
		IPdmSessionContext session,
		IPdmReadClient reads,
		IPdmWorkflowService workflow,
		IDependencyGraphService? graph = null,
		IPdmEventStream? events = null )
	{
		WebApplicationBuilder builder = WebApplication.CreateBuilder();
		builder.WebHost.ConfigureKestrel( static options =>
		{
			options.Listen( IPAddress.Loopback, 0, static listen => listen.Protocols = HttpProtocols.Http2 );
		} );

		PdmEventStream defaultEvents = new();
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );
		PdmAdapterHostBuilder hostBuilder = new PdmAdapterHostBuilder()
			.WithSessionContext( session )
			.WithReadClient( reads )
			.WithWorkflowService( workflow )
			.WithPolicyGate( new PdmPolicyGate() );

		if( graph is not null )
			hostBuilder.WithGraphService( graph );

		PdmAdapterHost adapterHost = hostBuilder.Build();
		builder.Services.AddWyrmPdmGrpc( adapterHost );
		if( events is not null )
			builder.Services.AddSingleton( events );

		WebApplication app = builder.Build();
		app.MapWyrmPdmGrpc();
		await app.StartAsync().ConfigureAwait( false );

		IServerAddressesFeature addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
		string address = addresses.Addresses.First();
		GrpcChannel channel = GrpcChannel.ForAddress( address );
		return new GrpcTestHost( app, channel );
	}

	public async ValueTask DisposeAsync()
	{
		Channel.Dispose();
		await _app.StopAsync().ConfigureAwait( false );
		await _app.DisposeAsync().ConfigureAwait( false );
	}
}
