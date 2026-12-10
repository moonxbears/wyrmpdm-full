using System.IO.Pipelines;
using System.Text.Json;

using HackPDM.Adapters.Mcp;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace HackPDM.Adapters.Tests.Policy;

public sealed class DestructiveFlagPolicyParityRegressionTests
{
	[Fact]
	public async Task PolicyGuardedWorkflowService_HeadlessSafeDefault_BlocksDestructiveCommandFlags()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		FakeWorkflowService inner = new();
		CompositeOperationCatalog catalog = new();
		PolicyGuardedWorkflowService guarded = new( inner, session, new PdmPolicyGate(), catalog );

		PdmResult<DownloadOutcomeDto> getLatest = await guarded.ExecuteGetLatestAsync(
			new ExecuteGetLatestCommand( EntryIds: [ 1 ], OverwriteLocalModified: true ) );
		Assert.False( getLatest.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, getLatest.Error?.Code );
		Assert.DoesNotContain( "pdm.execute_get_latest", inner.InvokedOperations );

		PdmResult<UnCheckoutOutcomeDto> unCheckoutRevert = await guarded.ExecuteUnCheckoutAsync(
			new ExecuteUnCheckoutCommand( EntryIds: [ 1 ], RevertLocalChanges: true ) );
		Assert.False( unCheckoutRevert.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, unCheckoutRevert.Error?.Code );
		Assert.DoesNotContain( "pdm.execute_uncheckout", inner.InvokedOperations );

		PdmResult<UnCheckoutOutcomeDto> unCheckoutForceOther = await guarded.ExecuteUnCheckoutAsync(
			new ExecuteUnCheckoutCommand( EntryIds: [ 1 ], ForceOtherMachine: true ) );
		Assert.False( unCheckoutForceOther.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, unCheckoutForceOther.Error?.Code );
		Assert.DoesNotContain( "pdm.execute_uncheckout", inner.InvokedOperations );

		PdmResult<DownloadOutcomeDto> downloadVersions = await guarded.ExecuteDownloadVersionsAsync(
			new ExecuteDownloadVersionsCommand( VersionIds: [ 55 ], ConflictResolution: FileConflictResolution.Overwrite ) );
		Assert.False( downloadVersions.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, downloadVersions.Error?.Code );
		Assert.DoesNotContain( "pdm.execute_download_versions", inner.InvokedOperations );

		PdmResult<DeleteOutcomeDto> logicalDelete = await guarded.ExecuteLogicalDeleteAsync(
			new ExecuteLogicalDeleteCommand( EntryIds: [ 1 ], ExpectedPlanDigest: "digest-del", DeleteUnmodifiedLocalFiles: true ) );
		Assert.False( logicalDelete.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, logicalDelete.Error?.Code );
		Assert.DoesNotContain( "pdm.execute_logical_delete", inner.InvokedOperations );
	}

	[Fact]
	public async Task McpToolExecutor_HeadlessSafeDefault_BlocksAllFiveDestructiveCommandFlags()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		FakeWorkflowService workflow = new();
		await using PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithPolicy( PdmExecutionPolicy.HeadlessSafeDefault )
			.WithSessionContext( session )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( workflow )
			.Build();

		Pipe clientToServer = new();
		Pipe serverToClient = new();

		ServiceCollection services = new();
		services
			.AddMcpServer()
			.WithStreamServerTransport( clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream() )
			.ConfigureWyrmPdmMcpServer( host, PdmExecutionPolicy.HeadlessSafeDefault, "mcp-policy-test" );

		await using ServiceProvider sp = services.BuildServiceProvider();
		ModelContextProtocol.Server.McpServer server = sp.GetRequiredService<ModelContextProtocol.Server.McpServer>();
		using CancellationTokenSource serverCts = new();
		Task serverTask = server.RunAsync( serverCts.Token );

		await using McpClient client = await McpClient.CreateAsync(
			new StreamClientTransport( clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream(), NullLoggerFactory.Instance ),
			loggerFactory: NullLoggerFactory.Instance,
			cancellationToken: CancellationToken.None );

		static void AssertPolicyDenied( CallToolResult result )
		{
			Assert.True( result.IsError );
			TextContentBlock block = Assert.IsType<TextContentBlock>( Assert.Single( result.Content ) );
			McpErrorPayload? payload = JsonSerializer.Deserialize( block.Text, McpJsonContext.Default.McpErrorPayload );
			Assert.Equal( "policy_denied", payload?.Code );
		}

		AssertPolicyDenied( await client.CallToolAsync(
			"pdm_execute_get_latest",
			new Dictionary<string, object?> { [ "entryIds" ] = new[] { 1 }, [ "overwriteLocalModified" ] = true } ) );
		AssertPolicyDenied( await client.CallToolAsync(
			"pdm_execute_uncheckout",
			new Dictionary<string, object?> { [ "entryIds" ] = new[] { 1 }, [ "revertLocalChanges" ] = true } ) );
		AssertPolicyDenied( await client.CallToolAsync(
			"pdm_execute_uncheckout",
			new Dictionary<string, object?> { [ "entryIds" ] = new[] { 1 }, [ "forceOtherMachine" ] = true } ) );
		AssertPolicyDenied( await client.CallToolAsync(
			"pdm_execute_download_versions",
			new Dictionary<string, object?> { [ "versionIds" ] = new[] { 55 }, [ "conflictResolution" ] = "Overwrite" } ) );
		AssertPolicyDenied( await client.CallToolAsync(
			"pdm_execute_logical_delete",
			new Dictionary<string, object?> { [ "entryIds" ] = new[] { 1 }, [ "expectedPlanDigest" ] = "digest-del", [ "deleteUnmodifiedLocalFiles" ] = true } ) );

		Assert.Empty( workflow.InvokedOperations );

		await serverCts.CancelAsync();
		try {
			await serverTask;
		} catch( OperationCanceledException ) {
		}
	}
}