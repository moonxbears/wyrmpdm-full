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

	[Fact]
	public async Task PolicyGuardedWorkflowService_PushesCallContextDuringExecution_AndEnforcesCustomMonotonicEvaluator()
	{
		FakeSessionContext session = new( PdmExecutionPolicy.HeadlessSafeDefault with { RequirePlanConfirmationToken = false } );
		PdmCallContextAccessor callAccessor = new();
		PdmPolicyEvaluatorRegistry evaluators = new();
		evaluators.Add( new DenyPrincipalOnCommitEvaluator( "blocked-bot" ) );
		PdmPolicyGate policyGate = new( evaluators );
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );

		CallContextCapturingWorkflowService inner = new( callAccessor );
		PdmCallContext beforeCall = callAccessor.Current;

		PdmCallContext allowedCall = new( "call-allow", "allowed-bot", "sdk" );
		PolicyGuardedWorkflowService allowedClient = new( inner, session, policyGate, catalog, allowedCall, callAccessor );

		PdmResult<CheckoutOutcomeDto> checkoutRes = await allowedClient.ExecuteCheckoutAsync( new ExecuteCheckoutCommand( [ 42 ] ) );
		Assert.True( checkoutRes.IsSuccess );
		Assert.Equal( "call-allow", inner.ObservedCallContext?.CallId );
		Assert.Equal( "allowed-bot", inner.ObservedCallContext?.CallerPrincipal );
		Assert.Equal( beforeCall.CallId, callAccessor.Current.CallId );

		PdmCallContext blockedCall = new( "call-block", "blocked-bot", "sdk" );
		PolicyGuardedWorkflowService blockedClient = new( inner, session, policyGate, catalog, blockedCall, callAccessor );

		PdmResult<CommitOutcomeDto> deniedCommit = await blockedClient.ExecuteCommitAsync(
			new ExecuteCommitCommand( LocalPaths: [ "C:\\vault\\a.sldprt" ], Comment: "msg" ) );
		Assert.False( deniedCommit.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, deniedCommit.Error?.Code );
		Assert.DoesNotContain( "pdm.execute_commit", inner.InvokedOperations );
		Assert.Equal( beforeCall.CallId, callAccessor.Current.CallId );

		PdmResult<CommitOutcomeDto> allowedCommit = await allowedClient.ExecuteCommitAsync(
			new ExecuteCommitCommand( LocalPaths: [ "C:\\vault\\a.sldprt" ], Comment: "msg" ) );
		Assert.True( allowedCommit.IsSuccess );
		Assert.Equal( "allowed-bot", inner.ObservedCallContext?.CallerPrincipal );
		Assert.Equal( beforeCall.CallId, callAccessor.Current.CallId );
	}

	private sealed class DenyPrincipalOnCommitEvaluator( string blockedPrincipal ) : IPdmPolicyEvaluator
	{
		public string PolicyId => "test.deny-principal-commit";
		public int Priority => 20;

		public PdmResult Evaluate(
			OperationDescriptor operation,
			PdmCallContext call,
			IPdmSessionContext session,
			object? command )
		{
			if( string.Equals( operation.Name, "pdm.execute_commit", StringComparison.OrdinalIgnoreCase )
				&& string.Equals( call.CallerPrincipal, blockedPrincipal, StringComparison.Ordinal ) ) {
				return PdmResult.Failure( PdmErrorCode.PolicyDenied, $"Caller '{blockedPrincipal}' cannot commit." );
			}
			return PdmResult.Success();
		}
	}

	private sealed class CallContextCapturingWorkflowService( IPdmCallContextAccessor accessor ) : IPdmWorkflowService
	{
		private readonly FakeWorkflowService _inner = new();

		public PdmCallContext? ObservedCallContext { get; private set; }
		public IReadOnlyList<string> InvokedOperations => this._inner.InvokedOperations;
		public IPdmOperationLock OperationLock => this._inner.OperationLock;
		public bool HasActiveCommit => this._inner.HasActiveCommit;

		public Task<PdmResult<SessionStatusDto>> SignInAsync( SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			this.ObservedCallContext = accessor.Current;
			return this._inner.SignInAsync( command, progress, ct );
		}

		public Task<PdmResult> SignOutAsync( CancellationToken ct = default )
		{
			this.ObservedCallContext = accessor.Current;
			return this._inner.SignOutAsync( ct );
		}

		public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync( PlanGetLatestRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanGetLatestAsync( request, ct );
		}

		public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync( ExecuteGetLatestCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			this.ObservedCallContext = accessor.Current;
			return this._inner.ExecuteGetLatestAsync( command, progress, pause, ct );
		}

		public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync( PlanCheckoutRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanCheckoutAsync( request, ct );
		}

		public Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync( ExecuteCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			this.ObservedCallContext = accessor.Current;
			return this._inner.ExecuteCheckoutAsync( command, progress, pause, ct );
		}

		public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync( PlanUnCheckoutRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanUnCheckoutAsync( request, ct );
		}

		public Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync( ExecuteUnCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			this.ObservedCallContext = accessor.Current;
			return this._inner.ExecuteUnCheckoutAsync( command, progress, ct );
		}

		public Task<PdmResult<CommitPlanDto>> PlanCommitAsync( PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.PlanCommitAsync( request, progress, ct );
		}

		public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync( ExecuteCommitCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			this.ObservedCallContext = accessor.Current;
			return this._inner.ExecuteCommitAsync( command, progress, pause, ct );
		}

		public Task<PdmResult<DeletePlanDto>> PlanLogicalDeleteAsync( PlanLogicalDeleteRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanLogicalDeleteAsync( request, ct );
		}

		public Task<PdmResult<DeleteOutcomeDto>> ExecuteLogicalDeleteAsync( ExecuteLogicalDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteLogicalDeleteAsync( command, progress, ct );
		}

		public Task<PdmResult<RestorePlanDto>> PlanRestoreDeletedAsync( PlanRestoreRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanRestoreDeletedAsync( request, ct );
		}

		public Task<PdmResult<RestoreOutcomeDto>> ExecuteRestoreDeletedAsync( ExecuteRestoreCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteRestoreDeletedAsync( command, progress, ct );
		}

		public Task<PdmResult<PermanentDeletePlanDto>> PlanPermanentDeleteAsync( PlanPermanentDeleteRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanPermanentDeleteAsync( request, ct );
		}

		public Task<PdmResult<DeleteOutcomeDto>> ExecutePermanentDeleteAsync( ExecutePermanentDeleteCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.ExecutePermanentDeleteAsync( command, progress, ct );
		}

		public Task<PdmResult<VersionDownloadPlanDto>> PlanVersionDownloadAsync( PlanVersionDownloadRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanVersionDownloadAsync( request, ct );
		}

		public Task<PdmResult<DownloadOutcomeDto>> ExecuteDownloadVersionsAsync( ExecuteDownloadVersionsCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteDownloadVersionsAsync( command, progress, pause, ct );
		}

		public Task<PdmResult<PreviewUploadOutcomeDto>> UploadPreviewImageAsync( UploadPreviewImageCommand command, CancellationToken ct = default )
		{
			return this._inner.UploadPreviewImageAsync( command, ct );
		}

		public Task<PdmResult<LocalDeletePlanDto>> PlanLocalDeleteAsync( PlanLocalDeleteRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanLocalDeleteAsync( request, ct );
		}

		public Task<PdmResult<LocalDeleteOutcomeDto>> ExecuteLocalDeleteAsync( ExecuteLocalDeleteCommand command, CancellationToken ct = default )
		{
			return this._inner.ExecuteLocalDeleteAsync( command, ct );
		}

		public Task<PdmResult<DownloadOutcomeDto>> ExecuteResumeDownloadAsync( IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteResumeDownloadAsync( progress, pause, ct );
		}

		public Task<PdmResult> ClearResumableDownloadAsync( CancellationToken ct = default )
		{
			return this._inner.ClearResumableDownloadAsync( ct );
		}

		public bool PrepareForShutdown()
		{
			return this._inner.PrepareForShutdown();
		}

		public Task WaitActiveCommitCleanupAsync( TimeSpan timeout )
		{
			return this._inner.WaitActiveCommitCleanupAsync( timeout );
		}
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