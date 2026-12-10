namespace HackPDM.Adapters.Tests.Common;

[CollectionDefinition( "CoreStatics", DisableParallelization = true )]
public sealed class CoreStaticsCollection;

[Collection( "CoreStatics" )]
public sealed class PdmAdapterHostBuilderTests
{
	[Fact]
	public async Task Build_InitializesAllPorts_AndBridgesEventsWithoutUi()
	{
		InMemorySettingsProvider settings = new();
		ISettingsProvider? prevOdooSettings = OdooDefaults.Instance.Settings;
		ISettingsProvider? prevHackSettings = HackDefaults.Instance.SettingsProvider;
		string prevTemp = PdmConstants.TemporaryPath;

		string tempDir = Path.Combine( Path.GetTempPath(), "wyrmpdm-host-test-" + Guid.NewGuid().ToString( "N" ) );
		Directory.CreateDirectory( tempDir );
		try {
			await using PdmAdapterHost host = new PdmAdapterHostBuilder()
				.WithPolicy( PdmExecutionPolicy.HeadlessSafeDefault )
				.WithSettingsProvider( settings )
				.WithTempRoot( tempDir )
				.WithReadClient( new FakeReadClient() )
				.Build();

			Assert.NotNull( host.Session );
			Assert.NotNull( host.OperationLock );
			Assert.NotNull( host.Reads );
			Assert.NotNull( host.Workflow );
			Assert.NotNull( host.Graph );
			Assert.NotNull( host.Events );
			Assert.NotNull( host.PolicyEvaluators );
			Assert.NotNull( host.PolicyGate );
			Assert.NotNull( host.CallContext );
			Assert.NotNull( host.WorkflowInterceptors );
			Assert.NotNull( host.ReadInterceptors );
			Assert.NotNull( host.DocumentParsers );
			Assert.NotNull( host.WatcherNoiseFilters );
			Assert.NotNull( host.PreviewValidators );
			Assert.NotNull( host.Catalog );
			Assert.NotNull( host.Jobs );

			Assert.True( host.PolicyEvaluators.TryGet( CoreSafetyPolicyEvaluator.BuiltInPolicyId, out _ ) );

			Assert.Equal( PdmExecutionPolicy.HeadlessSafeDefault, host.Session.Policy );
			Assert.True( host.Catalog.TryGet( "pdm.dependency_graph", out _ ) );

			using( host.OperationLock.AcquireOrThrow( "test-op" ) ) {
				Assert.True( host.OperationLock.IsLocked );
			}

			IReadOnlyList<PdmDomainEvent> lockEvents = host.Events.GetSince( 0, kind: PdmDomainEventKind.OperationLockChanged );
			Assert.True( lockEvents.Count >= 2 );
			Assert.True( lockEvents[ 0 ].IsLocked );
			Assert.False( lockEvents[ ^1 ].IsLocked );
		} finally {
			OdooDefaults.Instance.Settings = prevOdooSettings;
			HackDefaults.Instance.SettingsProvider = prevHackSettings;
			PdmConstants.TemporaryPath = prevTemp;
			if( Directory.Exists( tempDir ) )
				Directory.Delete( tempDir, recursive: true );
		}
	}

	[Fact]
	public void WithReadExtension_RejectsMutationExtensionDuringBuild()
	{
		PdmAdapterHostBuilder builder = new PdmAdapterHostBuilder()
			.WithReadClient( new FakeReadClient() )
			.WithReadExtension( new OperationDescriptor(
				"pdm.full.illegal_write",
				"bad",
				"Illegal Write",
				"Should be rejected",
				OperationKind.Mutation,
				PdmOperationCapabilities.None,
				[] ) );

		Assert.Throws<InvalidOperationException>( () => builder.Build() );
	}

	[Fact]
	public async Task DisposeAsync_WhenShutdownCleanupThrows_LogsWarningAndStillDisposes()
	{
		string logDir = Path.Combine( Path.GetTempPath(), "wyrmpdm-host-log-" + Guid.NewGuid().ToString( "N" ) );
		Directory.CreateDirectory( logDir );
		HackLogger.Configure( logDirectory: logDir, minimumLevel: HackLogLevel.Warning );
		try {
			ThrowingShutdownWorkflowService wf = new();
			PdmAdapterHost host = new PdmAdapterHostBuilder()
				.WithReadClient( new FakeReadClient() )
				.WithWorkflowService( wf )
				.Build();

			await host.DisposeAsync();
			await HackLogger.FlushAsync();

			string combinedLogs = string.Concat( Directory.EnumerateFiles( logDir, "*.log" ).Select( File.ReadAllText ) );
			Assert.Contains( "Adapter host shutdown cleanup failed", combinedLogs, StringComparison.Ordinal );
			Assert.Contains( "cleanup boom", combinedLogs, StringComparison.Ordinal );
		} finally {
			HackLogger.ResetToDefaults();
			if( Directory.Exists( logDir ) )
				Directory.Delete( logDir, recursive: true );
		}
	}

	[Fact]
	public async Task WithPolicyEvaluator_EnforcesMonotonicCustomPolicy_AndCannotRemoveCoreSafetyEvaluator()
	{
		await using PdmAdapterHost host = new PdmAdapterHostBuilder()
			.WithPolicy( PdmExecutionPolicy.HeadlessSafeDefault )
			.WithSessionContext( new FakeSessionContext( PdmExecutionPolicy.HeadlessSafeDefault ) )
			.WithReadClient( new FakeReadClient() )
			.WithWorkflowService( new FakeWorkflowService() )
			.WithPolicyEvaluator( new DenyCheckoutPolicyEvaluator() )
			.Build();

		Assert.Throws<InvalidOperationException>( () => host.PolicyEvaluators.Remove( CoreSafetyPolicyEvaluator.BuiltInPolicyId ) );

		Assert.True( host.Catalog.TryGet( "pdm.execute_checkout", out OperationDescriptor executeCheckout ) );
		Assert.True( host.Catalog.TryGet( "pdm.plan_checkout", out OperationDescriptor planCheckout ) );
		Assert.True( host.Catalog.TryGet( "pdm.execute_get_latest", out OperationDescriptor executeGetLatest ) );

		PdmCallContext call = new( "call-1", "test-user", "sdk" );
		PdmResult checkoutDenied = host.PolicyGate.Authorize( executeCheckout, call, host.Session, new ExecuteCheckoutCommand( [ 1 ] ) );
		Assert.False( checkoutDenied.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, checkoutDenied.Error?.Code );
		Assert.Contains( "custom-deny-checkout", checkoutDenied.Error?.Message, StringComparison.Ordinal );

		PdmResult planAllowed = host.PolicyGate.Authorize( planCheckout, call, host.Session, new PlanCheckoutRequest( [ 1 ] ) );
		Assert.True( planAllowed.IsSuccess );

		// Custom evaluator returns Success for get_latest, yet CoreSafetyPolicyEvaluator still enforces AllowDestructive=false.
		PdmResult destructiveDenied = host.PolicyGate.Authorize(
			executeGetLatest,
			call,
			host.Session,
			new ExecuteGetLatestCommand( EntryIds: [ 1 ], OverwriteLocalModified: true ) );
		Assert.False( destructiveDenied.IsSuccess );
		Assert.Equal( PdmErrorCode.PolicyDenied, destructiveDenied.Error?.Code );
	}

	private sealed class DenyCheckoutPolicyEvaluator : IPdmPolicyEvaluator
	{
		public string PolicyId => "test.deny-checkout";
		public int Priority => 10;

		public PdmResult Evaluate(
			OperationDescriptor operation,
			PdmCallContext call,
			IPdmSessionContext session,
			object? command )
		{
			if( string.Equals( operation.Name, "pdm.execute_checkout", StringComparison.OrdinalIgnoreCase ) ) {
				return PdmResult.Failure( PdmErrorCode.PolicyDenied, "Blocked by custom-deny-checkout evaluator." );
			}
			return PdmResult.Success();
		}
	}

	private sealed class ThrowingShutdownWorkflowService : IPdmWorkflowService
	{
		private readonly FakeWorkflowService _inner = new();
		public IPdmOperationLock OperationLock => this._inner.OperationLock;
		public bool HasActiveCommit => this._inner.HasActiveCommit;
		public Task<PdmResult<SessionStatusDto>> SignInAsync( SignInCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.SignInAsync( command, progress, ct );
		}
		public Task<PdmResult> SignOutAsync( CancellationToken ct = default )
		{
			return this._inner.SignOutAsync( ct );
		}
		public Task<PdmResult<GetLatestPlanDto>> PlanGetLatestAsync( PlanGetLatestRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanGetLatestAsync( request, ct );
		}
		public Task<PdmResult<DownloadOutcomeDto>> ExecuteGetLatestAsync( ExecuteGetLatestCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteGetLatestAsync( command, progress, pause, ct );
		}
		public Task<PdmResult<CheckoutPlanDto>> PlanCheckoutAsync( PlanCheckoutRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanCheckoutAsync( request, ct );
		}
		public Task<PdmResult<CheckoutOutcomeDto>> ExecuteCheckoutAsync( ExecuteCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteCheckoutAsync( command, progress, pause, ct );
		}
		public Task<PdmResult<UnCheckoutPlanDto>> PlanUnCheckoutAsync( PlanUnCheckoutRequest request, CancellationToken ct = default )
		{
			return this._inner.PlanUnCheckoutAsync( request, ct );
		}
		public Task<PdmResult<UnCheckoutOutcomeDto>> ExecuteUnCheckoutAsync( ExecuteUnCheckoutCommand command, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.ExecuteUnCheckoutAsync( command, progress, ct );
		}
		public Task<PdmResult<CommitPlanDto>> PlanCommitAsync( PlanCommitRequest request, IProgress<PdmProgressEvent>? progress = null, CancellationToken ct = default )
		{
			return this._inner.PlanCommitAsync( request, progress, ct );
		}
		public Task<PdmResult<CommitOutcomeDto>> ExecuteCommitAsync( ExecuteCommitCommand command, IProgress<PdmProgressEvent>? progress = null, OperationPauseController? pause = null, CancellationToken ct = default )
		{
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
			return Task.FromException( new InvalidOperationException( "cleanup boom" ) );
		}
	}
}