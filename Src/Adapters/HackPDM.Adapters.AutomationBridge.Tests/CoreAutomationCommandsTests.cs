using HackPDM.Core.Contracts;

namespace HackPDM.Adapters.AutomationBridge.Tests;

[Collection( SharedStateCollection.Name )]
public class CoreAutomationCommandsTests
{
	private sealed class FakeEntryFileService : IEntryFileService
	{
		public TaskCompletionSource Entered { get; } = TestKit.Tcs();
		public TaskCompletionSource Gate { get; } = TestKit.Tcs();
		public bool OpenFileCalled { get; private set; }
		public CancellationToken LastToken { get; private set; }

		public string? ResolveLocalDirectory( string? nodePath ) => nodePath ?? "";
		public Task<IReadOnlyList<string>> OpenEntriesAsync(
			IEnumerable<EntryRow> e, EntryOpenMode m, CancellationToken ct = default )
		{
			LastToken = ct;
			ct.ThrowIfCancellationRequested();
			return Task.FromResult<IReadOnlyList<string>>( [] );
		}
		public void OpenContainingFolders( IEnumerable<EntryRow> entries ) { }
		public bool OpenFolder( string path ) => true;
		public bool OpenFile( string path ) => OpenFileCalled = true;
		public async Task OpenLatestRemoteAsync( int entryId, CancellationToken ct = default )
		{
			LastToken = ct;
			ct.ThrowIfCancellationRequested();
			Entered.TrySetResult();
			await Gate.Task.WaitAsync( ct );
		}
		public List<FileInfo> FindLocalFiles( string directory, IEnumerable<EntryRow> entries ) => [];
		public void DeleteFiles( IEnumerable<FileInfo> files ) { }
		public int? CountFiles( string directory ) => 0;
		public void DeleteDirectory( string directory ) { }
		public Task<HpVersion?> GetVersionAsync( int versionId ) => Task.FromResult<HpVersion?>( null );
		public bool HasConflictingLocalCopy( HpVersion version ) => false;
		public Task<string> DownloadVersionAsync( HpVersion version, bool toTemp ) => Task.FromResult( "" );
		public VersionMovePlan PlanMove( HpVersion version, bool toTemp ) => throw new NotImplementedException();
		public Task ExecuteMoveAsync( HpVersion version, VersionMovePlan plan ) => Task.CompletedTask;
	}

	private static (AutomationRegistry Registry, FakeWorkflowService Workflow, FakeReadClient Reads, FakeEntryFileService Files) Setup(
		Action? cancelHook = null,
		bool gateWorkflow = true,
		bool gateReads = false )
	{
		FakeWorkflowService wf = new( waitOnGate: gateWorkflow );
		FakeReadClient reads = new( waitOnGate: gateReads );
		FakeEntryFileService files = new();
		AutomationRegistry registry = AutomationTestKit.CreatePdmRegistry( new PdmAutomationServices
		{
			Workflow = () => wf.Service,
			Reads = reads.Service,
			Session = new DefaultPdmSessionContext(),
			EntryFiles = files,
			CancelOperation = cancelHook,
		} );
		return ( registry, wf, reads, files );
	}

	[Theory]
	[InlineData( "pdm.get_latest", """{"entry_ids":[1]}""" )]
	[InlineData( "pdm.checkout", """{"entry_ids":[1]}""" )]
	[InlineData( "pdm.undo_checkout", """{"entry_ids":[1]}""" )]
	[InlineData( "pdm.delete", """{"entry_ids":[1]}""" )]
	[InlineData( "pdm.restore", """{"directory_id":1}""" )]
	[InlineData( "pdm.permanent_delete", """{"entry_ids":[1]}""" )]
	[InlineData( "pdm.is_admin", "{}" )]
	[InlineData( "pdm.plan_version_download", """{"version_id":1}""" )]
	[InlineData( "pdm.download_versions", """{"version_ids":[1]}""" )]
	[InlineData( "pdm.resume_download", "{}" )]
	[InlineData( "entries.directory_entry_ids", """{"directory_id":1}""" )]
	public async Task PdmAndDirectoryCommands_PreCancelledToken_ReturnsCancelledWithoutHanging( string command, string argsJson )
	{
		var (registry, wf, reads, _) = Setup( gateWorkflow: true, gateReads: true );
		await registry.InvokeErrorAsync( command, argsJson, AutomationErrorCodes.Cancelled, TestKit.Canceled );
		Assert.False( wf.Entered.Task.IsCompleted );
		Assert.False( reads.Entered.Task.IsCompleted );
	}

	[Fact]
	public async Task FilesOpen_PreCancelledToken_DoesNotLaunchFile()
	{
		var (registry, _, _, files) = Setup();
		await registry.InvokeErrorAsync(
			"files.open", """{"path":"C:\\temp\\a.txt"}""", AutomationErrorCodes.Cancelled, TestKit.Canceled );
		Assert.False( files.OpenFileCalled );
	}

	[Fact]
	public async Task RunOperation_MidOperationCancel_TriggersCancelHook_UnblocksAndEmitsOperationCompleted()
	{
		int cancelHookCount = 0;
		var (registry, wf, _, _) = Setup( () => Interlocked.Increment( ref cancelHookCount ) );

		using CancellationTokenSource cts = new();
		long seqBefore = registry.Events.LastSequence;
		Task<AutomationResult> call = registry.InvokeAsync( "pdm.get_latest", """{"entry_ids":[42]}""", token: cts.Token );

		await wf.Entered.Task.Wait5s();
		cts.Cancel();

		AutomationTestKit.AssertError( await call.Wait5s(), AutomationErrorCodes.Cancelled );
		Assert.Equal( 1, cancelHookCount );

		IReadOnlyList<AutomationEvent> events = registry.Events.Since( seqBefore, 50, "operation." );
		Assert.Contains( events, e => e.Kind == "operation.started" );
		AutomationEvent completed = Assert.Single( events, e => e.Kind == "operation.completed" );
		Assert.True( completed.Payload![ "WasCancelled" ]!.GetValue<bool>() );
	}

	[Fact]
	public async Task RunOperation_InternalOperationCanceled_ReturnsOutcomeCancelledTrue()
	{
		var (registry, wf, _, _) = Setup();
		wf.ThrowInternalCancel = true;

		JsonNode value = await registry.InvokeOkAsync( "pdm.get_latest", """{"entry_ids":[42]}""" );
		Assert.True( value[ "cancelled" ]!.GetValue<bool>() );
	}

	[Fact]
	public async Task PdmCommit_PreCancelledToken_AndSchemaHasNoComment()
	{
		using PwaScope pwa = new( create: true );
		var (registry, _, _, _) = Setup();

		Assert.True( registry.TryGet( "pdm.commit", out IAutomationCommand commitCmd ) );
		JsonObject props = commitCmd.Info.InputSchema[ "properties" ]!.AsObject();
		Assert.True( props.ContainsKey( "paths" ) );
		Assert.True( props.ContainsKey( "dialogs" ) );
		Assert.False( props.ContainsKey( "comment" ) );

		string args = JsonSerializer.Serialize( new { paths = new[] { pwa.Absolute } } );
		await registry.InvokeErrorAsync( "pdm.commit", args, AutomationErrorCodes.Cancelled, TestKit.Canceled );
	}

	[Theory]
	[InlineData( "search.entries", """{"properties":[{"property_id":"not-int","value":"x"}]}""" )]
	[InlineData( "search.entries", """{"properties":[{"property_id":1,"operator":"BogusOp","value":"x"}]}""" )]
	[InlineData( "entries.upload_preview", """{"version_id":1,"base64":"***not-base64***"}""" )]
	public Task InputValidation_MalformedArguments_ReturnInvalidArguments( string command, string argsJson )
		=> Setup().Registry.InvokeErrorAsync( command, argsJson, AutomationErrorCodes.InvalidArguments );

	[Fact]
	public async Task InputValidation_MissingUploadFileAndZeroLineTail_ReturnExpectedResults()
	{
		var (registry, _, _, _) = Setup();
		string missingFile = Path.Combine( Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.png" );
		string uploadArgs = JsonSerializer.Serialize( new { version_id = 1, file = missingFile } );
		await registry.InvokeErrorAsync( "entries.upload_preview", uploadArgs, AutomationErrorCodes.NotFound );
		await registry.InvokeOkAsync( "logs.tail", """{"lines":0}""" );
	}

	[Fact]
	public async Task Bridge_PdmTimeout_TriggersCancelHookAndMapsToTimeout()
	{
		int cancelCount = 0;
		var (registry, wf, _, _) = Setup( () => Interlocked.Increment( ref cancelCount ) );
		await using BridgeSession session = await AutomationPipeClient.StartSessionAsync( registry, "pdm-timeout" );

		JsonObject reply = await session.Client.InvokeAsync(
			"pdm.get_latest", new JsonObject { [ "entry_ids" ] = new JsonArray( 1 ) }, timeoutMs: 150 );
		AutomationTestKit.AssertInvokeError( reply, AutomationErrorCodes.Timeout );
		Assert.True( wf.Entered.Task.IsCompleted );
		Assert.Equal( 1, cancelCount );
	}

	[Fact]
	public async Task ConfigGet_OmitsOdooAreaFactor_AndReadCommandsObserveMidFlightCancellation()
	{
		var (registry, _, _, files) = Setup();
		JsonObject odoo = ( await registry.InvokeOkAsync( "config.get" ) )[ "odoo" ]!.AsObject();
		Assert.False( odoo.ContainsKey( "OdooAreaFactor" ) );
		Assert.False( odoo.ContainsKey( "OdooSwKey" ) );

		static async Task AssertMidFlightCancelAsync(
			AutomationRegistry reg, Task entered, string cmd, string args, Action? afterEntered = null )
		{
			using CancellationTokenSource cts = new();
			Task<AutomationResult> call = reg.InvokeAsync( cmd, args, token: cts.Token );
			await entered.Wait5s();
			afterEntered?.Invoke();
			cts.Cancel();
			AutomationTestKit.AssertError( await call.Wait5s(), AutomationErrorCodes.Cancelled );
		}

		await AssertMidFlightCancelAsync( registry, files.Entered.Task, "files.open", """{"entry_id":7}""",
			() => Assert.True( files.LastToken.CanBeCanceled ) );

		var (regPlan, wfPlan, _, _) = Setup( gateWorkflow: true, gateReads: false );
		await AssertMidFlightCancelAsync( regPlan, wfPlan.Entered.Task, "pdm.plan_version_download", """{"version_id":11}""" );

		foreach( var (cmd, args) in new (string, string)[]
		{
			( "pdm.is_admin", "{}" ),
			( "entries.directory_entry_ids", """{"directory_id":3}""" ),
		} )
		{
			var (regRead, _, readsRead, _) = Setup( gateWorkflow: false, gateReads: true );
			await AssertMidFlightCancelAsync( regRead, readsRead.Entered.Task, cmd, args );
		}
	}
}
