namespace HackPDM.Adapters.Tests.Api;

[Collection( "CoreStatics" )]
public sealed class WyrmPdmClientAndPolicyTests
{
	[Fact]
	public async Task PolicyGuardedWorkflowService_EnforcesReadOnly_AndAllowsPlans()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.ReadOnlyDefault );
		FakeWorkflowService inner = new();
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );
		PolicyGuardedWorkflowService guarded = new( inner, session, new PdmPolicyGate(), catalog );

		PdmResult<CheckoutPlanDto> plan = await guarded.PlanCheckoutAsync( new PlanCheckoutRequest( EntryIds: [ 10 ] ) );
		Assert.True( plan.IsSuccess );
		Assert.Single( inner.InvokedOperations );

		PdmResult<CheckoutOutcomeDto> exec = await guarded.ExecuteCheckoutAsync(
			new ExecuteCheckoutCommand( EntryIds: [ 10 ], ExpectedPlanDigest: plan.Value!.PlanDigest ) );
		Assert.False( exec.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, exec.Error!.Code );
		Assert.DoesNotContain( "pdm.execute_checkout", inner.InvokedOperations );
	}

	[Fact]
	public async Task PolicyGuardedWorkflowService_HeadlessSafeDefault_BlocksDestructiveAndRequiresPlanDigest()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		FakeWorkflowService inner = new();
		CompositeOperationCatalog catalog = new();
		PolicyGuardedWorkflowService guarded = new( inner, session, new PdmPolicyGate(), catalog );

		// Destructive operation must be denied under HeadlessSafeDefault (AllowDestructive = false)
		PdmResult<DeleteOutcomeDto> logicalDel = await guarded.ExecuteLogicalDeleteAsync(
			new ExecuteLogicalDeleteCommand( EntryIds: [ 5 ] ) );
		Assert.False( logicalDel.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, logicalDel.Error!.Code );

		// Non-destructive operation succeeds under HeadlessSafeDefault
		PdmResult<CheckoutOutcomeDto> checkout = await guarded.ExecuteCheckoutAsync(
			new ExecuteCheckoutCommand( EntryIds: [ 5 ] ) );
		Assert.True( checkout.IsSuccess );

		// Even when AllowDestructive=true, RequirePlanConfirmationToken=true blocks ExecutePermanentDelete without ExpectedPlanDigest
		session.Policy = new PdmExecutionPolicy( ReadOnly: false, AllowDestructive: true, RequirePlanConfirmationToken: true );
		PdmResult<DeleteOutcomeDto> permNoDigest = await guarded.ExecutePermanentDeleteAsync(
			new ExecutePermanentDeleteCommand( EntryIds: [ 5 ], ConfirmPermanentDeletion: true, ExpectedPlanDigest: null ) );
		Assert.False( permNoDigest.IsSuccess );
		Assert.Equal( PdmErrorCode.PreconditionFailed, permNoDigest.Error!.Code );
		Assert.DoesNotContain( "pdm.execute_permanent_delete", inner.InvokedOperations );

		PdmResult<DeleteOutcomeDto> permWithDigest = await guarded.ExecutePermanentDeleteAsync(
			new ExecutePermanentDeleteCommand( EntryIds: [ 5 ], ConfirmPermanentDeletion: true, ExpectedPlanDigest: "abc123" ) );
		Assert.True( permWithDigest.IsSuccess );
	}

	[Fact]
	public async Task WithNarrowedPolicy_CanOnlyTightenSessionPolicy()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault );
		FakeWorkflowService inner = new();
		CompositeOperationCatalog catalog = new();
		PolicyGuardedWorkflowService guarded = new( inner, session, new PdmPolicyGate(), catalog );

		// Attempt to relax AllowDestructive=true on narrowed call must still be denied
		IWyrmWorkflowClient relaxedAttempt = guarded.WithNarrowedPolicy(
			new PdmExecutionPolicy( ReadOnly: false, AllowDestructive: true, RequirePlanConfirmationToken: false ) );
		PdmResult<DeleteOutcomeDto> del = await relaxedAttempt.ExecuteLogicalDeleteAsync(
			new ExecuteLogicalDeleteCommand( EntryIds: [ 7 ] ) );
		Assert.False( del.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, del.Error!.Code );

		// Tightening to ReadOnly blocks checkout execution while keeping PlanCheckout working
		IWyrmWorkflowClient readOnly = guarded.WithNarrowedPolicy( PdmExecutionPolicy.ReadOnlyDefault );
		PdmResult<CheckoutOutcomeDto> blocked = await readOnly.ExecuteCheckoutAsync(
			new ExecuteCheckoutCommand( EntryIds: [ 7 ] ) );
		Assert.False( blocked.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, blocked.Error!.Code );
	}

	[Fact]
	public void PdmResultExtensions_GetValueOrThrow_UnwrapsOrThrowsPdmOperationException()
	{
		PdmResult<int> ok = PdmResult<int>.Success( 99 );
		Assert.Equal( 99, ok.GetValueOrThrow() );

		PdmError err = new(
			PdmErrorCode.Conflict,
			"Checked out by bob",
			Target: "entry:12",
			IsRetryable: false,
			ItemErrors: [ new PdmItemError( "12", PdmErrorCode.Conflict, "Locked" ) ] );
		PdmResult<int> fail = PdmResult<int>.Failure( err );

		PdmOperationException ex = Assert.Throws<PdmOperationException>( () => fail.GetValueOrThrow() );
		Assert.Equal( PdmErrorCode.Conflict, ex.Code );
		Assert.Equal( "entry:12", ex.Target );
		Assert.False( ex.IsRetryable );
		Assert.Single( ex.ItemErrors! );
	}

	[Fact]
	public async Task WyrmPdmClient_ConnectAsync_ValidatesInput_AndSupportsOfflineHost()
	{
		PdmResult<IWyrmPdmClient> missingEndpoint = await WyrmPdmClient.ConnectAsync( new WyrmPdmClientOptions
		{
			AutoSignIn = true,
			OdooUrl = null,
			ProfileId = null,
		} );
		Assert.False( missingEndpoint.IsSuccess );
		Assert.Equal( PdmErrorCode.InvalidInput, missingEndpoint.Error!.Code );

		PdmResult<IWyrmPdmClient> offline = await WyrmPdmClient.ConnectAsync( new WyrmPdmClientOptions
		{
			AutoSignIn = false,
			Policy = PdmExecutionPolicy.ReadOnlyDefault,
			CallerPrincipal = "ci-bot",
		} );
		Assert.True( offline.IsSuccess );
		await using IWyrmPdmClient client = offline.GetValueOrThrow();

		Assert.NotNull( client.Session );
		Assert.NotNull( client.Vault );
		Assert.NotNull( client.Workflows );
		Assert.NotNull( client.Graph );
		Assert.NotNull( client.Events );
		Assert.True( client.Catalog.TryGet( "pdm.dependency_graph", out _ ) );
		Assert.Equal( "ci-bot", client.Workflows.CallContext.CallerPrincipal );
	}

	[Fact]
	public async Task WyrmPdmClient_FromHost_ExposesAllInterfacesAndDisposesCleanly()
	{
		FakeWorkflowService workflow = new();
		PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithPolicy( PdmExecutionPolicy.DesktopDefault )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( workflow )
			.Build();

		await using IWyrmPdmClient client = WyrmPdmClient.FromHost( host, "sdk-user" );
		ServerProbeDto probe = ( await client.Vault.ProbeServerAsync( new ProbeServerQuery( "https://odoo.test" ) ) ).GetValueOrThrow();
		Assert.True( probe.Reachable );

		await client.DisposeAsync();
		Assert.True( workflow.PrepareForShutdownCalled );
	}

	[Fact]
	public async Task PolicyGuardedWorkflowService_ResumeOperations_ResolveFromCoreCatalogWithoutFallbacks()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.ReadOnlyDefault );
		FakeWorkflowService inner = new();
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );
		PolicyGuardedWorkflowService guarded = new( inner, session, new PdmPolicyGate(), catalog );

		PdmResult<DownloadOutcomeDto> resumeDenied = await guarded.ExecuteResumeDownloadAsync();
		Assert.False( resumeDenied.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, resumeDenied.Error?.Code );

		PdmResult clearDenied = await guarded.ClearResumableDownloadAsync();
		Assert.False( clearDenied.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, clearDenied.Error?.Code );
		Assert.Empty( inner.InvokedOperations );

		session.Policy = PdmExecutionPolicy.HeadlessSafeDefault;
		Assert.True( ( await guarded.ExecuteResumeDownloadAsync() ).IsSuccess );
		Assert.True( ( await guarded.ClearResumableDownloadAsync() ).IsSuccess );
		Assert.Contains( "pdm.execute_resume_download", inner.InvokedOperations );
		Assert.Contains( "pdm.clear_resumable_download", inner.InvokedOperations );

		PolicyGuardedWorkflowService uncatalogued = new( inner, session, new PdmPolicyGate(), new EmptyOperationCatalog() );
		await Assert.ThrowsAsync<InvalidOperationException>( () => uncatalogued.ExecuteResumeDownloadAsync() );
		await Assert.ThrowsAsync<InvalidOperationException>( () => uncatalogued.ClearResumableDownloadAsync() );
	}

	private sealed class EmptyOperationCatalog : IOperationCatalog
	{
		public IReadOnlyList<OperationDescriptor> GetAll()
		{
			return [];
		}

		public bool TryGet( string name, out OperationDescriptor descriptor )
		{
			descriptor = null!;
			return false;
		}
	}
}