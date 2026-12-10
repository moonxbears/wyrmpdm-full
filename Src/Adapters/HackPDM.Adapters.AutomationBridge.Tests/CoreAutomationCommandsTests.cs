using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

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
		return (registry, wf, reads, files);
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
		(AutomationRegistry registry, FakeWorkflowService wf, FakeReadClient reads, _) = Setup( gateWorkflow: true, gateReads: true );
		await registry.InvokeErrorAsync( command, argsJson, AutomationErrorCodes.Cancelled, TestKit.Canceled );
		Assert.False( wf.Entered.Task.IsCompleted );
		Assert.False( reads.Entered.Task.IsCompleted );
	}

	[Fact]
	public async Task FilesOpen_PreCancelledToken_DoesNotLaunchFile()
	{
		(AutomationRegistry registry, _, _, FakeEntryFileService files) = Setup();
		await registry.InvokeErrorAsync(
			"files.open", """{"path":"C:\\temp\\a.txt"}""", AutomationErrorCodes.Cancelled, TestKit.Canceled );
		Assert.False( files.OpenFileCalled );
	}

	[Fact]
	public async Task RunOperation_MidOperationCancel_TriggersCancelHook_UnblocksAndEmitsOperationCompleted()
	{
		int cancelHookCount = 0;
		(AutomationRegistry registry, FakeWorkflowService wf, _, _) = Setup( () => Interlocked.Increment( ref cancelHookCount ) );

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
		(AutomationRegistry registry, FakeWorkflowService wf, _, _) = Setup();
		wf.ThrowInternalCancel = true;

		JsonNode value = await registry.InvokeOkAsync( "pdm.get_latest", """{"entry_ids":[42]}""" );
		Assert.True( value[ "cancelled" ]!.GetValue<bool>() );
	}

	[Fact]
	public async Task PdmCommit_PreCancelledToken_AndSchemaHasNoComment()
	{
		using PwaScope pwa = new( create: true );
		(AutomationRegistry registry, _, _, _) = Setup();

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
		(AutomationRegistry registry, _, _, _) = Setup();
		string missingFile = Path.Combine( Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.png" );
		string uploadArgs = JsonSerializer.Serialize( new { version_id = 1, file = missingFile } );
		await registry.InvokeErrorAsync( "entries.upload_preview", uploadArgs, AutomationErrorCodes.NotFound );
		await registry.InvokeOkAsync( "logs.tail", """{"lines":0}""" );
	}

	[Fact]
	public async Task Bridge_PdmTimeout_TriggersCancelHookAndMapsToTimeout()
	{
		int cancelCount = 0;
		(AutomationRegistry registry, FakeWorkflowService wf, _, _) = Setup( () => Interlocked.Increment( ref cancelCount ) );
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
		(AutomationRegistry registry, _, _, FakeEntryFileService files) = Setup();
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

		(AutomationRegistry regPlan, FakeWorkflowService wfPlan, _, _) = Setup( gateWorkflow: true, gateReads: false );
		await AssertMidFlightCancelAsync( regPlan, wfPlan.Entered.Task, "pdm.plan_version_download", """{"version_id":11}""" );

		foreach( (string cmd, string args) in new (string, string)[]
		{
			( "pdm.is_admin", "{}" ),
			( "entries.directory_entry_ids", """{"directory_id":3}""" ),
		} ) {
			(AutomationRegistry regRead, _, FakeReadClient readsRead, _) = Setup( gateWorkflow: false, gateReads: true );
			await AssertMidFlightCancelAsync( regRead, readsRead.Entered.Task, cmd, args );
		}
	}

	[Fact]
	public async Task GraphLoad_ParsesOdooTupleEdges_AndDocumentsServerLimits()
	{
		(AutomationRegistry registry, _, FakeReadClient reads, _) = Setup( gateWorkflow: false, gateReads: false );
		string? seenModel = null;
		string? seenMethod = null;
		string? seenDirection = null;
		reads.GatewayHandler = ( model, method, callArgs ) => {
			seenModel = model;
			seenMethod = method;
			seenDirection = callArgs.Count > 1 ? callArgs[ 1 ] as string : null;
			using JsonDocument doc = JsonDocument.Parse(
				"""
				{
					"roots": [1],
					"nodes": [
						{"id": 1, "name": "frame.sldasm", "ext": "SLDASM", "size": 2048, "category": "CAD", "version_id": 10, "deleted": false, "checked_out": false, "path": "root\\frame.sldasm"},
						{"id": 2, "name": "arm.sldasm", "ext": "sldasm", "size": 1024, "category": "CAD", "version_id": 20, "deleted": false, "checked_out": true, "path": "root\\arm.sldasm", "checkout_user": "alice"},
						{"id": 3, "name": "bolt.sldprt", "ext": "sldprt", "size": 256, "category": "CAD", "version_id": 30, "deleted": false, "checked_out": false, "path": "root\\bolt.sldprt"}
					],
					"edges": [[1, 2], [2, 3]],
					"truncated": false
				}
				""" );
			return doc.RootElement.Clone();
		};

		Assert.True( registry.TryGet( "graph.load", out IAutomationCommand graphCmd ) );
		Assert.Contains( DependencyGraphLoader.ServerMaxDepth.ToString(), graphCmd.Info.Description, StringComparison.Ordinal );
		Assert.Contains( DependencyGraphLoader.ServerMaxNodes.ToString(), graphCmd.Info.Description, StringComparison.Ordinal );

		JsonNode result = await registry.InvokeOkAsync( "graph.load", """{"entry_ids":[1],"direction":"Both"}""" );
		Assert.Equal( "hp.entry", seenModel );
		Assert.Equal( "dependency_graph", seenMethod );
		Assert.Equal( "both", seenDirection );

		Assert.Equal( [ 1L ], result[ "Roots" ]!.AsArray().Select( static n => n!.GetValue<long>() ).ToArray() );
		Assert.Equal( 3, result[ "Nodes" ]!.AsArray().Count );
		Assert.Equal( "sldasm", result[ "Nodes" ]![ 0 ]![ "Ext" ]!.GetValue<string>() );
		Assert.Equal( "alice", result[ "Nodes" ]![ 1 ]![ "CheckoutUser" ]!.GetValue<string>() );

		(long Parent, long Child)[] edges = result[ "Edges" ]!.AsArray()
			.Select( static e => ( e![ "Parent" ]!.GetValue<long>(), e[ "Child" ]!.GetValue<long>() ) )
			.ToArray();
		Assert.Equal( [ (1L, 2L), (2L, 3L) ], edges );
		Assert.False( result[ "Truncated" ]!.GetValue<bool>() );
	}

	[Fact]
	public async Task UiScreenshot_SavePath_EnforcesPolicyExtensionAndAllowedRoots()
	{
		string prevPdmTemp = PdmConstants.TemporaryPath;
		string driveRoot = Path.GetPathRoot( Path.GetTempPath() )!;
		string nonTempBase = Path.Combine( driveRoot, $"wyrmpdm-shot-policy-{Guid.NewGuid():N}" );
		string customPdmTemp = Path.Combine( nonTempBase, "pdm-temp" );
		string customDataDir = Path.Combine( nonTempBase, "app-data" );
		string customShotDir = Path.Combine( nonTempBase, "e2e-shots" );
		string disallowedRoot = Path.Combine( driveRoot, $"wyrmpdm-disallowed-{Guid.NewGuid():N}" );

		using IDisposable dataEnv = TestKit.WithEnvVar( HackPDM.Core.Configuration.AppDataPaths.DataDirVariable, customDataDir );
		using IDisposable shotEnv = TestKit.WithEnvVar( AutomationOptions.ScreenshotDirectoryVariable, customShotDir );
		PdmConstants.TemporaryPath = customPdmTemp;
		try {
			// Positive: all 4 allowed roots with .png/.PNG extension (3 custom roots strictly outside Path.GetTempPath())
			string inSystemTemp = Path.Combine( Path.GetTempPath(), $"shot-{Guid.NewGuid():N}.png" );
			string inPdmTemp = Path.Combine( customPdmTemp, "nested", "shot.PNG" );
			string inAppData = Path.Combine( customDataDir, "shot.png" );
			string inShotEnv = Path.Combine( customShotDir, "screenshots", "graph_n01.png" );

			Assert.Equal( Path.GetFullPath( inSystemTemp ), UiAutomationCommands.ValidateScreenshotSavePath( inSystemTemp, AutomationPolicy.Default ) );
			Assert.Equal( Path.GetFullPath( inPdmTemp ), UiAutomationCommands.ValidateScreenshotSavePath( inPdmTemp, AutomationPolicy.Default ) );
			Assert.Equal( Path.GetFullPath( inAppData ), UiAutomationCommands.ValidateScreenshotSavePath( inAppData, AutomationPolicy.Default ) );
			Assert.Equal( Path.GetFullPath( inShotEnv ), UiAutomationCommands.ValidateScreenshotSavePath( inShotEnv, AutomationPolicy.Default ) );

			// Negative: ReadOnly and AllowDestructive=false policies reject save_path
			AutomationException readOnlyEx = Assert.Throws<AutomationException>(
				() => UiAutomationCommands.ValidateScreenshotSavePath( inShotEnv, new AutomationPolicy { ReadOnly = true } ) );
			Assert.Equal( AutomationErrorCodes.Disabled, readOnlyEx.Code );

			AutomationException nonDestructiveEx = Assert.Throws<AutomationException>(
				() => UiAutomationCommands.ValidateScreenshotSavePath( inShotEnv, new AutomationPolicy { AllowDestructive = false } ) );
			Assert.Equal( AutomationErrorCodes.Disabled, nonDestructiveEx.Code );

			// Negative: non-.png extension, relative path, traversal escape, sibling prefix collision, disallowed root
			string[] invalidPaths =
			[
				Path.Combine( customShotDir, "shot.txt" ),
				Path.Combine( customShotDir, "shot.png.bak" ),
				"relative_shot.png",
				Path.Combine( disallowedRoot, "shot.png" ),
				Path.Combine( customShotDir, "..", "outside.png" ),
				customShotDir + "-sibling" + Path.DirectorySeparatorChar + "shot.png",
				Path.Combine( customShotDir, "bad\0shot.png" ),
			];
			foreach( string badPath in invalidPaths ) {
				AutomationException invalidEx = Assert.Throws<AutomationException>(
					() => UiAutomationCommands.ValidateScreenshotSavePath( badPath, AutomationPolicy.Default ) );
				Assert.Equal( AutomationErrorCodes.InvalidArguments, invalidEx.Code );
			}

			// End-to-end command handler check through AutomationRegistry (fails fast before UI capture)
			AutomationRegistry registry = new() { IsUiAvailable = static () => true };
			registry.Register(
				"ui.screenshot",
				"Screenshot",
				"Captures a screenshot",
				null,
				AutomationHints.ReadOnly | AutomationHints.RequiresUi,
				UiAutomationCommands.CaptureScreenshotAsync );

			registry.Policy = new AutomationPolicy { ReadOnly = true };
			await registry.InvokeErrorAsync(
				"ui.screenshot",
				JsonSerializer.Serialize( new { save_path = inShotEnv } ),
				AutomationErrorCodes.Disabled );

			// In-memory screenshot (no save_path) is allowed by ReadOnly policy and proceeds to UI capture
			await registry.InvokeErrorAsync(
				"ui.screenshot",
				"{}",
				AutomationErrorCodes.Cancelled,
				TestKit.Canceled );

			registry.Policy = new AutomationPolicy { AllowDestructive = false };
			await registry.InvokeErrorAsync(
				"ui.screenshot",
				JsonSerializer.Serialize( new { save_path = inShotEnv } ),
				AutomationErrorCodes.Disabled );

			registry.Policy = AutomationPolicy.Default;
			await registry.InvokeErrorAsync(
				"ui.screenshot",
				JsonSerializer.Serialize( new { save_path = Path.Combine( disallowedRoot, "escape.png" ) } ),
				AutomationErrorCodes.InvalidArguments );
		} finally {
			PdmConstants.TemporaryPath = prevPdmTemp;
		}
	}
}