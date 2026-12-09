using System.Text;
using System.Text.Json;

using HackPDM.Adapters.GraphQl;

using HotChocolate;
using HotChocolate.Execution;

using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace HackPDM.Adapters.Tests.GraphQl;

public sealed class GraphQlMutationAndSubscriptionTests
{
	[Fact]
	public async Task PlanCheckout_ThenExecuteCheckout_AndOperationProgressSubscription_WorkEndToEnd()
	{
		FakeWorkflowService workflow = new();
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithSessionContext( new FakeSessionContext( PdmExecutionPolicy.DesktopDefault ) )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( workflow )
			.Build();

		ServiceCollection services = new();
		IRequestExecutor executor = await services.AddWyrmPdmGraphQl( host ).BuildRequestExecutorAsync();

		// 1. Phase 1 Plan
		IOperationResult planRes = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync(
				"""
				mutation {
				  planCheckout(input: { entryIds: [10, 11], includeDependencies: true }) {
				    plan { planDigest targetEntryIds }
				    error { code message }
				  }
				}
				""" ) );
		Assert.Empty( planRes.Errors ?? [] );
		Assert.Contains( "\"planDigest\":\"digest-checkout\"", CompactJson( planRes ), StringComparison.Ordinal );

		// 2. Phase 2 Execute -> returns OperationHandlePayload
		IOperationResult execRes = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync(
				"""
				mutation {
				  executeCheckout(input: {
				    entryIds: [10, 11],
				    downloadLatestFirst: true,
				    includeDependencies: true,
				    expectedPlanDigest: "digest-checkout"
				  }) {
				    operationId
				    status
				    error { code message }
				  }
				}
				""" ) );
		Assert.Empty( execRes.Errors ?? [] );
		string execJson = CompactJson( execRes );
		Assert.DoesNotContain( "\"operationId\":null", execJson, StringComparison.Ordinal );

		// Extract operationId from OperationJobRegistry and verify job completes
		OperationJobSnapshot snap = Assert.Single( host.Jobs.List() );
		PdmResult<CheckoutOutcomeDto>? outcome = await host.Jobs.WaitAsync<CheckoutOutcomeDto>( snap.OperationId );
		Assert.NotNull( outcome );
		Assert.True( outcome!.Value.IsSuccess );
		Assert.Contains( "pdm.execute_checkout", workflow.InvokedOperations );

		// 3. Subscription: operationProgress replays job lifecycle events
		using CancellationTokenSource cts = new( TimeSpan.FromSeconds( 5 ) );
		IExecutionResult subResult = await executor.ExecuteAsync(
			$$"""
			subscription {
			  operationProgress(operationId: "{{snap.OperationId}}") {
			    operationId
			    operationName
			    kind
			  }
			}
			""",
			cts.Token );

		IResponseStream stream = Assert.IsAssignableFrom<IResponseStream>( subResult );
		List<string> payloads = [];
		await foreach( IOperationResult item in stream.ReadResultsAsync().WithCancellation( cts.Token ) )
			payloads.Add( CompactJson( item ) );

		Assert.True( payloads.Count >= 2 );
		Assert.Contains( payloads, static p => p.Contains( "\"kind\":\"STARTED\"", StringComparison.Ordinal ) );
		Assert.Contains( payloads, static p => p.Contains( "\"kind\":\"COMPLETED\"", StringComparison.Ordinal ) );
	}

	[Fact]
	public async Task VaultEventsSubscription_StreamsPublishedDomainEvents()
	{
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithSessionContext( new FakeSessionContext( PdmExecutionPolicy.ReadOnlyDefault ) )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( new FakeWorkflowService() )
			.Build();

		ServiceCollection services = new();
		IRequestExecutor executor = await services.AddWyrmPdmGraphQl( host ).BuildRequestExecutorAsync();

		using CancellationTokenSource cts = new( TimeSpan.FromSeconds( 5 ) );
		IExecutionResult subResult = await executor.ExecuteAsync(
			"""
			subscription {
			  vaultEvents(kinds: [OPERATION_LOCK_CHANGED]) {
			    sequence
			    kind
			    operationName
			    isLocked
			  }
			}
			""",
			cts.Token );

		IResponseStream stream = Assert.IsAssignableFrom<IResponseStream>( subResult );
		IAsyncEnumerator<IOperationResult> enumerator = stream.ReadResultsAsync().GetAsyncEnumerator( cts.Token );
		Task<bool> nextEventTask = enumerator.MoveNextAsync().AsTask();
		await Task.Delay( 50, cts.Token );

		// Trigger OperationLockChanged domain event via host.OperationLock
		using( host.OperationLock.AcquireOrThrow( "pdm.execute_commit" ) )
		{
			Assert.True( await nextEventTask );
			string json = CompactJson( enumerator.Current );
			Assert.Contains( "\"operationName\":\"pdm.execute_commit\"", json, StringComparison.Ordinal );
			Assert.Contains( "\"isLocked\":true", json, StringComparison.Ordinal );
		}

		await enumerator.DisposeAsync();
	}

	[Fact]
	public async Task PolicyDenial_AndMissingPlanDigest_SurfaceInTypedMutationPayload_WithoutCallingWorkflow()
	{
		FakeWorkflowService workflow = new();
		FakeSessionContext session = new( new PdmExecutionPolicy(
			ReadOnly: false,
			AllowDestructive: true,
			RequirePlanConfirmationToken: true ) );

		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithSessionContext( session )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( workflow )
			.Build();

		ServiceCollection services = new();
		IServiceProvider sp = services.AddWyrmPdmGraphQl( host ).Services.BuildServiceProvider();
		IRequestExecutor executor = await sp.GetRequiredService<IRequestExecutorResolver>().GetRequestExecutorAsync();

		// 1. Missing expectedPlanDigest -> PreconditionFailed in payload.error
		IOperationResult missingDigest = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync(
				"""
				mutation {
				  executePermanentDelete(input: { entryIds: [9], confirmPermanentDeletion: true }) {
				    operationId
				    status
				    error { code message }
				  }
				}
				""" ) );
		Assert.Empty( missingDigest.Errors ?? [] );
		string missingJson = CompactJson( missingDigest );
		Assert.Contains( "\"code\":\"PRECONDITION_FAILED\"", missingJson, StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_permanent_delete", workflow.InvokedOperations );

		// 2. Narrow via HTTP header x-pdm-scopes: pdm:read -> PolicyDenied in payload.error
		IHttpContextAccessor accessor = sp.GetRequiredService<IHttpContextAccessor>();
		DefaultHttpContext http = new();
		http.Request.Headers[ GraphQlPolicyAuthorizer.ScopesHeader ] = "pdm:read";
		accessor.HttpContext = http;

		IOperationResult denied = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync(
				"""
				mutation {
				  executeCheckout(input: { entryIds: [1] }) {
				    operationId
				    status
				    error { code message }
				  }
				}
				""" ) );
		Assert.Empty( denied.Errors ?? [] );
		Assert.Contains( "\"code\":\"POLICY_DENIED\"", CompactJson( denied ), StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_checkout", workflow.InvokedOperations );
	}

	[Fact]
	public async Task UploadPreviewImage_DecodesBase64_AndInvokesWorkflow()
	{
		FakeWorkflowService workflow = new();
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithSessionContext( new FakeSessionContext( PdmExecutionPolicy.DesktopDefault ) )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( workflow )
			.Build();

		ServiceCollection services = new();
		IRequestExecutor executor = await services.AddWyrmPdmGraphQl( host ).BuildRequestExecutorAsync();

		string b64 = Convert.ToBase64String( Encoding.UTF8.GetBytes( "PNGDATA" ) );
		IOperationResult res = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync(
				$$"""
				mutation {
				  uploadPreviewImage(input: { versionId: 77, imageBase64: "{{b64}}" }) {
				    outcome { versionId uploaded byteLength }
				    error { code message }
				  }
				}
				""" ) );

		Assert.Empty( res.Errors ?? [] );
		string json = CompactJson( res );
		Assert.Contains( "\"versionId\":77", json, StringComparison.Ordinal );
		Assert.Contains( "\"uploaded\":true", json, StringComparison.Ordinal );
		Assert.Contains( "\"byteLength\":7", json, StringComparison.Ordinal );
		Assert.Contains( "pdm.upload_preview", workflow.InvokedOperations );
	}

	private static string CompactJson( IOperationResult result )
	{
		using JsonDocument doc = JsonDocument.Parse( result.ToJson() );
		return JsonSerializer.Serialize( doc.RootElement );
	}
}
