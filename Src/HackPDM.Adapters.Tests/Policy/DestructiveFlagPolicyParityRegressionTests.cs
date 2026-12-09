using System.Text.Json;

using Google.Rpc;

using Grpc.Core;

using HackPDM.Adapters.GraphQl;
using HackPDM.Adapters.Grpc;
using HackPDM.Adapters.Grpc.V1;
using HackPDM.Adapters.Tests.Grpc;

using HotChocolate;
using HotChocolate.Execution;

using Microsoft.Extensions.DependencyInjection;

using ProtoV1 = HackPDM.Adapters.Grpc.V1;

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

		PdmResult<UnCheckoutOutcomeDto> unCheckout = await guarded.ExecuteUnCheckoutAsync(
			new ExecuteUnCheckoutCommand( EntryIds: [ 1 ], RevertLocalChanges: true ) );
		Assert.False( unCheckout.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, unCheckout.Error?.Code );
		Assert.DoesNotContain( "pdm.execute_uncheckout", inner.InvokedOperations );

		PdmResult<DownloadOutcomeDto> downloadVersions = await guarded.ExecuteDownloadVersionsAsync(
			new ExecuteDownloadVersionsCommand( VersionIds: [ 55 ], ConflictResolution: FileConflictResolution.Overwrite ) );
		Assert.False( downloadVersions.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, downloadVersions.Error?.Code );
		Assert.DoesNotContain( "pdm.execute_download_versions", inner.InvokedOperations );
	}

	[Fact]
	public async Task GrpcWorkflowService_HeadlessSafeDefault_BlocksDestructiveCommandFlags()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		FakeWorkflowService workflow = new();
		await using GrpcTestHost host = await GrpcTestHost.StartAsync( session, new FakeReadClient(), workflow );
		ProtoV1.PdmWorkflowService.PdmWorkflowServiceClient wfClient = new( host.Channel );

		RpcException getLatestEx = await Assert.ThrowsAsync<RpcException>( async () =>
			await wfClient.ExecuteGetLatest( new ExecuteGetLatestRequest
			{
				EntryIds = { 1 },
				OverwriteLocalModified = true,
			} ).ResponseStream.MoveNext( CancellationToken.None ) );
		Assert.Equal( StatusCode.PermissionDenied, getLatestEx.StatusCode );
		Assert.True( GrpcErrorMapper.TryExtractErrorInfo( getLatestEx, out ErrorInfo? getLatestInfo ) );
		Assert.Equal( "POLICY_DENIED", getLatestInfo!.Reason );
		Assert.DoesNotContain( "pdm.execute_get_latest", workflow.InvokedOperations );

		RpcException unCheckoutEx = await Assert.ThrowsAsync<RpcException>( async () =>
			await wfClient.ExecuteUnCheckout( new ExecuteUnCheckoutRequest
			{
				EntryIds = { 1 },
				RevertLocalChanges = true,
			} ).ResponseStream.MoveNext( CancellationToken.None ) );
		Assert.Equal( StatusCode.PermissionDenied, unCheckoutEx.StatusCode );
		Assert.True( GrpcErrorMapper.TryExtractErrorInfo( unCheckoutEx, out ErrorInfo? unCheckoutInfo ) );
		Assert.Equal( "POLICY_DENIED", unCheckoutInfo!.Reason );
		Assert.DoesNotContain( "pdm.execute_uncheckout", workflow.InvokedOperations );

		RpcException downloadEx = await Assert.ThrowsAsync<RpcException>( async () =>
			await wfClient.ExecuteDownloadVersions( new ExecuteDownloadVersionsRequest
			{
				VersionIds = { 55 },
				ConflictResolution = FileConflictResolutionProto.FileConflictResolutionOverwrite,
			} ).ResponseStream.MoveNext( CancellationToken.None ) );
		Assert.Equal( StatusCode.PermissionDenied, downloadEx.StatusCode );
		Assert.True( GrpcErrorMapper.TryExtractErrorInfo( downloadEx, out ErrorInfo? downloadInfo ) );
		Assert.Equal( "POLICY_DENIED", downloadInfo!.Reason );
		Assert.DoesNotContain( "pdm.execute_download_versions", workflow.InvokedOperations );
	}

	[Fact]
	public async Task GraphQlMutations_HeadlessSafeDefault_BlocksDestructiveCommandFlags()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		FakeWorkflowService workflow = new();
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithPolicy( PdmExecutionPolicy.HeadlessSafeDefault )
			.WithSessionContext( session )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( workflow )
			.Build();

		ServiceCollection services = new();
		IRequestExecutor executor = await services.AddWyrmPdmGraphQl( host ).BuildRequestExecutorAsync();

		IOperationResult getLatestRes = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync(
				"""
				mutation {
				  executeGetLatest(input: { entryIds: [1], overwriteLocalModified: true }) {
				    operationId
				    status
				    error { code message }
				  }
				}
				""" ) );
		Assert.Contains( "\"code\":\"POLICY_DENIED\"", CompactJson( getLatestRes ), StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_get_latest", workflow.InvokedOperations );

		IOperationResult unCheckoutRes = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync(
				"""
				mutation {
				  executeUnCheckout(input: { entryIds: [1], revertLocalChanges: true }) {
				    operationId
				    status
				    error { code message }
				  }
				}
				""" ) );
		Assert.Contains( "\"code\":\"POLICY_DENIED\"", CompactJson( unCheckoutRes ), StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_uncheckout", workflow.InvokedOperations );

		IOperationResult downloadRes = Assert.IsAssignableFrom<IOperationResult>(
			await executor.ExecuteAsync(
				"""
				mutation {
				  executeDownloadVersions(input: { versionIds: [55], conflictResolution: OVERWRITE }) {
				    operationId
				    status
				    error { code message }
				  }
				}
				""" ) );
		Assert.Contains( "\"code\":\"POLICY_DENIED\"", CompactJson( downloadRes ), StringComparison.Ordinal );
		Assert.DoesNotContain( "pdm.execute_download_versions", workflow.InvokedOperations );
	}

	private static string CompactJson( IOperationResult result )
	{
		using JsonDocument doc = JsonDocument.Parse( result.ToJson() );
		return JsonSerializer.Serialize( doc.RootElement );
	}
}
