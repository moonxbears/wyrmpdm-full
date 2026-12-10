using HackPDM.Adapters.AutomationBridge.Tests.TestHelpers;

namespace HackPDM.Adapters.AutomationBridge.Tests;

public class AutomationRegistryTests
{
	private static AutomationRegistry NewRegistry()
	{
		AutomationRegistry r = new() { IsLoggedIn = () => false, IsUiAvailable = () => false };
		void Add( string name, AutomationHints hints, Func<AutomationArgs, AutomationContext, object?> handler )
			=> r.Register( name, name, name, null, hints, handler );
		r.Register(
			"test.echo", "Echo", "Returns its input",
			s => s.String( "text", "Text", required: true ).Integer( "times", "Repeat", @default: 1 ),
			AutomationHints.ReadOnly,
			( a, _ ) => new { text = string.Concat( Enumerable.Repeat( a.RequiredString( "text" ), a.Int( "times", 1 ) ) ) } );
		Add( "test.write", AutomationHints.None, ( _, _ ) => "written" );
		Add( "test.nuke", AutomationHints.Destructive, ( _, _ ) => "gone" );
		Add( "test.ui", AutomationHints.RequiresUi, ( _, _ ) => "ui" );
		Add( "test.login", AutomationHints.RequiresLogin, ( _, _ ) => "in" );
		Add( "test.throws", AutomationHints.None, ( _, _ ) => throw new InvalidOperationException( "boom" ) );
		Add( "test.expected", AutomationHints.None,
			( _, _ ) => throw new AutomationException( AutomationErrorCodes.NotFound, "nope" ) );
		r.Register( "test.slow", "Slow", "Waits", null, AutomationHints.None, async ( _, _, token ) => {
			await Task.Delay( 10_000, token );
			return "late";
		} );
		return r;
	}

	[Fact]
	public async Task Invoke_ReturnsSerializedValue()
	{
		JsonNode value = await NewRegistry().InvokeOkAsync( "test.echo", """{"text":"ab","times":3}""" );
		Assert.Equal( "ababab", value[ "text" ]!.GetValue<string>() );
	}

	[Theory]
	[InlineData( "{}", "text" )]
	[InlineData( """{"text":"a","times":"lots"}""", null )]
	[InlineData( "[1,2]", null )]
	public async Task Invoke_InvalidArguments_ReturnsInvalidArgumentsError( string argsJson, string? expectedMessageSnippet )
	{
		AutomationResult result = await NewRegistry()
			.InvokeErrorAsync( "test.echo", argsJson, AutomationErrorCodes.InvalidArguments );
		if( expectedMessageSnippet is not null )
			Assert.Contains( expectedMessageSnippet, result.ErrorMessage );
	}

	[Fact]
	public async Task Invoke_UnknownCommand_SuggestsSimilar()
	{
		AutomationResult result = await NewRegistry().InvokeErrorAsync( "echo", "{}", AutomationErrorCodes.UnknownCommand );
		Assert.Contains( "test.echo", result.ErrorMessage );
	}

	[Fact]
	public async Task Invoke_Guards_UiAndLogin()
	{
		AutomationRegistry r = NewRegistry();
		await r.InvokeErrorAsync( "test.ui", "{}", AutomationErrorCodes.UiUnavailable );
		await r.InvokeErrorAsync( "test.login", "{}", AutomationErrorCodes.NotLoggedIn );
		r.IsLoggedIn = () => true;
		r.IsUiAvailable = () => true;
		await r.InvokeOkAsync( "test.ui" );
		await r.InvokeOkAsync( "test.login" );
	}

	[Fact]
	public async Task Invoke_UnexpectedException_IsInternalError_ExpectedOneKeepsCode()
	{
		AutomationRegistry r = NewRegistry();
		AutomationResult internalError = await r.InvokeErrorAsync( "test.throws", "{}", AutomationErrorCodes.Internal );
		Assert.Contains( "boom", internalError.ErrorMessage );
		await r.InvokeErrorAsync( "test.expected", "{}", AutomationErrorCodes.NotFound );
	}

	[Fact]
	public async Task Invoke_Cancelled_IsCancelled()
	{
		using CancellationTokenSource cts = new( 50 );
		await NewRegistry().InvokeErrorAsync( "test.slow", "{}", AutomationErrorCodes.Cancelled, cts.Token );
	}

	[Fact]
	public async Task Policy_ReadOnly_And_NoDestructive_And_Deny()
	{
		AutomationRegistry r = NewRegistry();
		r.Policy = new AutomationPolicy { ReadOnly = true };
		await r.InvokeOkAsync( "test.echo", """{"text":"x"}""" );
		await r.InvokeErrorAsync( "test.write", "{}", AutomationErrorCodes.Disabled );

		r.Policy = new AutomationPolicy { AllowDestructive = false };
		await r.InvokeOkAsync( "test.write" );
		await r.InvokeErrorAsync( "test.nuke", "{}", AutomationErrorCodes.Disabled );

		r.Policy = new AutomationPolicy { Denied = new HashSet<string>( [ "test.*" ], StringComparer.OrdinalIgnoreCase ) };
		await r.InvokeErrorAsync( "test.echo", """{"text":"x"}""", AutomationErrorCodes.Disabled );
		await r.InvokeOkAsync( "automation.describe" );
	}

	[Fact]
	public async Task BuiltIns_ListAndDescribe()
	{
		AutomationRegistry r = NewRegistry();
		JsonArray items = ( await r.InvokeOkAsync( "automation.list", """{"category":"test"}""" ) ).AsArray();
		Assert.Equal( 8, items.Count );
		JsonObject echo = items.Single( i => i![ "name" ]!.GetValue<string>() == "test.echo" )!.AsObject();
		Assert.Equal( "object", echo[ "inputSchema" ]![ "type" ]!.GetValue<string>() );
		Assert.Equal( "text", echo[ "inputSchema" ]![ "required" ]![ 0 ]!.GetValue<string>() );
		Assert.True( echo[ "annotations" ]![ "readOnlyHint" ]!.GetValue<bool>() );

		JsonNode describe = await r.InvokeOkAsync( "automation.describe" );
		Assert.Equal( 8L, describe[ "categories" ]![ "test" ]!.GetValue<long>() );
	}

	[Fact]
	public async Task Events_PollAndWait()
	{
		AutomationRegistry r = NewRegistry();
		r.Events.Publish( "status.log", new { message = "one" } );
		r.Events.Publish( "dialog.opened", new { id = 1 } );

		AutomationResult poll = await r.InvokeAsync( "events.poll", """{"after":0,"kind_prefix":"dialog."}""" );
		Assert.Equal( "dialog.opened", Assert.Single( poll.Value![ "events" ]!.AsArray() )![ "kind" ]!.GetValue<string>() );

		Task<AutomationResult> waiting = r.InvokeAsync( "events.wait", """{"kind_prefix":"operation.completed","timeout_ms":5000}""" );
		await Task.Delay( 50 );
		r.Events.Publish( "operation.completed", new { ok = true } );
		Assert.True( ( await waiting ).Value![ "found" ]!.GetValue<bool>() );

		AutomationResult timedOut = await r.InvokeAsync( "events.wait", """{"kind_prefix":"never","timeout_ms":50}""" );
		Assert.False( timedOut.Value![ "found" ]!.GetValue<bool>() );
	}

	[Fact]
	public void Register_RejectsBadNames()
		=> Assert.Throws<ArgumentException>(
			() => new AutomationRegistry().Register( "bad name", "t", "d", null, AutomationHints.None, ( _, _ ) => null ) );
}

public class AutomationValueSerializerTests
{
	private sealed class Node
	{
		public string Name { get; set; } = "n";
		public Node? Next { get; set; }
		public Action? Callback { get; set; } = () => { };
		public int Throws => throw new InvalidOperationException( "getter failed" );
		public FileInfo File { get; set; } = new( "/tmp/x.txt" );
		public byte[] Blob { get; set; } = [ 1, 2, 3 ];
	}

	[Fact]
	public void ToNode_HandlesCyclesGetterErrorsAndOpaqueTypes()
	{
		Node a = new() { Name = "a" };
		a.Next = a;
		JsonNode json = AutomationValueSerializer.ToNode( a )!;
		Assert.Equal( "a", json[ "Name" ]!.GetValue<string>() );
		Assert.Equal( "<cycle>", json[ "Next" ]!.GetValue<string>() );
		Assert.Null( json[ "Callback" ] );
		Assert.Contains( "getter failed", json[ "Throws" ]!.GetValue<string>() );
		Assert.EndsWith( "x.txt", json[ "File" ]!.GetValue<string>() );
		Assert.Equal( "<3 bytes>", json[ "Blob" ]!.GetValue<string>() );
	}

	[Fact]
	public void ToNode_CapsCollections()
	{
		JsonArray array = AutomationValueSerializer.ToNode(
			Enumerable.Range( 0, 1000 ).ToList(),
			new AutomationValueSerializer.SnapshotLimits( MaxItems: 10 ) )!.AsArray();
		Assert.Equal( 11, array.Count );
		Assert.Contains( "990 more", array[ 10 ]!.GetValue<string>() );
	}

	[Fact]
	public void ToNode_ScalarsAndAnonymousObjects()
	{
		JsonNode json = AutomationValueSerializer.ToNode( new
		{
			i = 5,
			l = long.MaxValue,
			d = 1.5,
			e = StatusMessage.ERROR,
			t = new DateTime( 2026, 1, 2, 3, 4, 5, DateTimeKind.Utc ),
			n = (string?)null,
		} )!;
		Assert.Equal( 5, json[ "i" ]!.GetValue<long>() );
		Assert.Equal( long.MaxValue, json[ "l" ]!.GetValue<long>() );
		Assert.Equal( "ERROR", json[ "e" ]!.GetValue<string>() );
		Assert.StartsWith( "2026-01-02T03:04:05", json[ "t" ]!.GetValue<string>() );
		Assert.Null( json[ "n" ] );
	}
}

public class AutomationArgsTests
{
	[Fact]
	public void Lists_AcceptSingleValueOrArray()
	{
		AutomationArgs a = AutomationArgs.Parse( """{"ids":[1,2],"one":7,"names":"x","many":["a","b"]}""" );
		Assert.Equal( [ 1, 2 ], a.IntList( "ids" ) );
		Assert.Equal( [ 7 ], a.IntList( "one" ) );
		Assert.Equal( [ "x" ], a.StringList( "names" ) );
		Assert.Equal( [ "a", "b" ], a.StringList( "many" ) );
		Assert.Empty( a.IntList( "absent" ) );
		Assert.Throws<AutomationException>( () => a.IntList( "absent", required: true ) );
		Assert.Throws<AutomationException>( () => a.IntList( "many" ) );
	}

	[Fact]
	public void Enum_IsCaseInsensitive_AndValidated()
	{
		AutomationArgs a = AutomationArgs.Parse( """{"status":"lo","bad":"nowhere"}""" );
		Assert.Equal( FileStatus.Lo, a.Enum<FileStatus>( "status" ) );
		Assert.Contains( "Cm", Assert.Throws<AutomationException>( () => a.Enum<FileStatus>( "bad" ) ).Message );
	}

	[Fact]
	public void NullCountsAsAbsent()
	{
		AutomationArgs a = AutomationArgs.Parse( """{"x":null}""" );
		Assert.False( a.Has( "x" ) );
		Assert.Equal( 3, a.Int( "x", 3 ) );
	}
}

public class AutomationAwareDialogServiceTests
{
	private sealed class RecordingInnerDialog : IDialogService
	{
		public int Calls { get; private set; }
		public int ConfirmWithOptionCalls { get; private set; }
		public Func<string, string, string, bool, Task<ConfirmWithOptionResult>>? OnConfirmWithOption { get; set; }

		public Task<DialogResult> ShowMessageAsync(
			string message, string? caption = null,
			MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.Information )
		{
			this.Calls++;
			return Task.FromResult( DialogResult.Cancel );
		}

		public Task<bool> ConfirmAsync( string message, string caption, MessageBoxIcon icon = MessageBoxIcon.Question )
		{
			return Task.FromResult( false );
		}

		public Task<ConfirmWithOptionResult> ConfirmWithOptionAsync(
			string message,
			string caption,
			string optionLabel,
			bool defaultOptionChecked = false,
			MessageBoxIcon icon = MessageBoxIcon.Question )
		{
			this.ConfirmWithOptionCalls++;
			return this.OnConfirmWithOption is not null
				? this.OnConfirmWithOption( message, caption, optionLabel, defaultOptionChecked )
				: Task.FromResult( new ConfirmWithOptionResult( true, !defaultOptionChecked ) );
		}
	}

	[Fact]
	public async Task NoScope_ForwardsToInnerDialog()
	{
		RecordingInnerDialog inner = new();
		AutomationAwareDialogService svc = new( inner, new AutomationEventHub() );
		Assert.Equal( DialogResult.Cancel, await svc.ShowMessageAsync( "m", "c", MessageBoxButtons.OK ) );
		Assert.Equal( 1, inner.Calls );
	}

	[Fact]
	public async Task AutoOk_AnswersOkNoticesOnly_AndFlowsAcrossAwaits()
	{
		RecordingInnerDialog inner = new();
		AutomationAwareDialogService svc = new( inner, new AutomationEventHub() );
		List<CapturedDialog> seen = [];
		using( AutomationAwareDialogService.BeginScope( AutomationDialogMode.AutoOk, seen ) ) {
			await Task.Run( async () => {
				DialogResult ok = await svc.ShowMessageAsync( "Completed!", "Status", MessageBoxButtons.OK );
				Assert.Equal( DialogResult.OK, ok );
			} );
		}
		Assert.Single( seen );
		Assert.Equal( DialogResult.OK, seen[ 0 ].AutoAnswer );
		Assert.Equal( 0, inner.Calls );
	}

	[Theory]
	[InlineData( AutomationDialogMode.AutoAccept, MessageBoxButtons.YesNoCancel, DialogResult.Yes )]
	[InlineData( AutomationDialogMode.AutoAccept, MessageBoxButtons.OKCancel, DialogResult.OK )]
	[InlineData( AutomationDialogMode.AutoDecline, MessageBoxButtons.YesNo, DialogResult.No )]
	[InlineData( AutomationDialogMode.AutoDecline, MessageBoxButtons.YesNoCancel, DialogResult.Cancel )]
	public async Task AcceptAndDecline( AutomationDialogMode mode, MessageBoxButtons buttons, DialogResult expected )
	{
		RecordingInnerDialog inner = new();
		AutomationAwareDialogService svc = new( inner, new AutomationEventHub() );
		using IDisposable _ = AutomationAwareDialogService.BeginScope( mode );
		Assert.Equal( expected, await svc.ShowMessageAsync( "q", "c", buttons ) );
		Assert.Equal( 0, inner.Calls );
	}

	[Theory]
	[InlineData( "auto_ok", AutomationDialogMode.AutoOk )]
	[InlineData( "AUTO_ACCEPT", AutomationDialogMode.AutoAccept )]
	[InlineData( "show", AutomationDialogMode.Show )]
	public void ParseModeOrDefault_ParsesCaseInsensitively( string text, AutomationDialogMode expected )
	{
		AutomationArgs args = AutomationArgs.Parse( $$"""{"dialogs":"{{text}}"}""" );
		Assert.Equal( expected, AutomationAwareDialogService.ParseModeOrDefault( args ) );
	}

	[Fact]
	public async Task ConfirmWithOptionAsync_NoScope_PreservesUserCheckboxStateFromInnerDialog()
	{
		RecordingInnerDialog inner = new()
		{
			OnConfirmWithOption = static ( _, _, _, _ ) => Task.FromResult( new ConfirmWithOptionResult( Confirmed: true, OptionChecked: true ) ),
		};
		AutomationAwareDialogService svc = new( inner, new AutomationEventHub() );

		ConfirmWithOptionResult checkedResult = await svc.ConfirmWithOptionAsync(
			"Delete entries?", "Delete", "Also delete local files", defaultOptionChecked: false );
		Assert.True( checkedResult.Confirmed );
		Assert.True( checkedResult.OptionChecked );
		Assert.Equal( 1, inner.ConfirmWithOptionCalls );

		inner.OnConfirmWithOption = static ( _, _, _, _ ) => Task.FromResult( new ConfirmWithOptionResult( Confirmed: true, OptionChecked: false ) );
		ConfirmWithOptionResult uncheckedResult = await svc.ConfirmWithOptionAsync(
			"Delete entries?", "Delete", "Also delete local files", defaultOptionChecked: true );
		Assert.True( uncheckedResult.Confirmed );
		Assert.False( uncheckedResult.OptionChecked );
		Assert.Equal( 2, inner.ConfirmWithOptionCalls );
	}

	[Theory]
	[InlineData( AutomationDialogMode.AutoAccept, true, true, true )]
	[InlineData( AutomationDialogMode.AutoAccept, false, true, false )]
	[InlineData( AutomationDialogMode.AutoDecline, true, false, false )]
	public async Task ConfirmWithOptionAsync_AutoScope_AppliesModeAndPreservesDefaultOption(
		AutomationDialogMode mode,
		bool defaultChecked,
		bool expectedConfirmed,
		bool expectedOptionChecked )
	{
		RecordingInnerDialog inner = new();
		AutomationAwareDialogService svc = new( inner, new AutomationEventHub() );

		using IDisposable _ = AutomationAwareDialogService.BeginScope( mode );
		ConfirmWithOptionResult result = await svc.ConfirmWithOptionAsync(
			"Delete entries?", "Delete", "Also delete local files", defaultOptionChecked: defaultChecked );

		Assert.Equal( expectedConfirmed, result.Confirmed );
		Assert.Equal( expectedOptionChecked, result.OptionChecked );
		Assert.Equal( 0, inner.ConfirmWithOptionCalls );
	}

	[Fact]
	public async Task ConfirmWithOptionAsync_Respond_PropagatesExplicitCheckboxOverride()
	{
		TaskCompletionSource<ConfirmWithOptionResult> pendingInner = new( TaskCreationOptions.RunContinuationsAsynchronously );
		RecordingInnerDialog inner = new()
		{
			OnConfirmWithOption = ( _, _, _, _ ) => pendingInner.Task,
		};
		AutomationDialogTracker tracker = new();
		AutomationAwareDialogService svc = new( inner, new AutomationEventHub(), tracker: tracker );

		Task<ConfirmWithOptionResult> dialogTask = svc.ConfirmWithOptionAsync(
			"Delete entries?", "Delete", "Also delete local files", defaultOptionChecked: false );

		OpenAutomationDialog open = Assert.Single( tracker.OpenDialogs );
		Assert.Equal( "Also delete local files", open.OptionLabel );
		Assert.False( open.DefaultOptionChecked );

		tracker.Respond( open.Id, DialogResult.Yes, optionChecked: true );
		ConfirmWithOptionResult result = await dialogTask.Wait5s();

		Assert.True( result.Confirmed );
		Assert.True( result.OptionChecked );
		Assert.Empty( tracker.OpenDialogs );
		pendingInner.TrySetResult( new ConfirmWithOptionResult( false, false ) );
	}
}

[Collection( SharedStateCollection.Name )]
public class AutomationBridgeTests
{
	private static (AutomationRegistry Registry, AutomationOptions Options) Setup()
	{
		AutomationRegistry registry = new();
		registry.Register(
			"test.add", "Add", "Adds",
			s => s.Integer( "a", "a", required: true ).Integer( "b", "b", required: true ),
			AutomationHints.ReadOnly,
			( a, _ ) => new { sum = a.RequiredInt( "a" ) + a.RequiredInt( "b" ) } );
		registry.Register( "test.forever", "Forever", "Never ends", null, AutomationHints.None, async ( _, _, token ) => {
			await Task.Delay( Timeout.Infinite, token );
			return 0;
		} );
		registry.Register( "test.emit", "Emit", "Raises an event", null, AutomationHints.None, ( _, ctx ) => {
			ctx.Emit( "test.event", new { hello = "world" } );
			return true;
		} );
		return (registry, AutomationPipeClient.CreateOptions( "test" ));
	}

	[Fact]
	public async Task Bridge_HandshakeListInvokeEventsAndCancel()
	{
		(AutomationRegistry registry, _) = Setup();
		await using BridgeSession session = await AutomationPipeClient.StartSessionAsync( registry, "test", "tests" );
		AutomationPipeClient client = session.Client;
		Assert.Equal( AutomationBridgeServer.ProtocolVersion, session.InitResponse[ "result" ]![ "protocolVersion" ]!.GetValue<string>() );

		JsonObject list = await client.RequestAsync( "commands.list", new JsonObject { [ "category" ] = "test" } );
		Assert.Equal( 3, list[ "result" ]![ "commands" ]!.AsArray().Count );

		JsonObject invoke = await client.InvokeAsync( "test.add", new JsonObject { [ "a" ] = 2, [ "b" ] = 40 } );
		Assert.True( invoke[ "result" ]![ "ok" ]!.GetValue<bool>() );
		Assert.Equal( 42, invoke[ "result" ]![ "value" ]![ "sum" ]!.GetValue<int>() );

		AutomationTestKit.AssertInvokeError(
			await client.InvokeAsync( "test.add", new JsonObject { [ "a" ] = 2 } ), AutomationErrorCodes.InvalidArguments );

		await client.RequestAsync( "events.subscribe", new JsonObject { [ "kindPrefix" ] = "test." } );
		await client.SendInvokeAsync( 900, "test.emit" );
		bool sawEvent = false, sawResponse = false;
		while( !( sawEvent && sawResponse ) ) {
			JsonObject message = await client.ReadAsync();
			if( message[ "method" ]?.GetValue<string>() == "event" ) {
				Assert.Equal( "test.event", message[ "params" ]![ "kind" ]!.GetValue<string>() );
				sawEvent = true;
			} else if( message[ "id" ]?.GetValue<int>() == 900 )
				sawResponse = true;
		}

		AutomationTestKit.AssertInvokeError(
			await client.InvokeAsync( "test.forever", timeoutMs: 200 ), AutomationErrorCodes.Timeout );

		await client.SendInvokeAsync( 77, "test.forever" );
		await Task.Delay( 100 );
		await client.SendCancelAsync( 77 );
		AutomationTestKit.AssertInvokeError( ( await client.ReadRepliesAsync( 77 ) )[ 77 ], AutomationErrorCodes.Cancelled );

		AutomationTestKit.AssertRpcError( await client.RequestAsync( "nope" ), -32601 );
	}

	[Fact]
	public async Task Bridge_RejectsWrongTokenAndMissingHandshake()
	{
		(AutomationRegistry registry, AutomationOptions options) = Setup();
		await using AutomationBridgeServer server = new( registry, options );
		server.Start();

		foreach( string wrongToken in new[]
		{
			"",
			"short",
			"not-the-token",
			options.Token + "extra",
			new string( '0', options.Token.Length ),
		} ) {
			await using AutomationPipeClient wrong = await AutomationPipeClient.ConnectAsync( options.PipeName );
			AutomationTestKit.AssertRpcError( await wrong.InitializeAsync( wrongToken ), -32001 );
		}

		await using AutomationPipeClient skip = await AutomationPipeClient.ConnectAsync( options.PipeName );
		AutomationTestKit.AssertRpcError( await skip.RequestAsync( "commands.list" ), -32002 );
	}

	[Fact]
	public async Task Bridge_WritesAndRemovesDiscoveryFile()
	{
		(AutomationRegistry registry, AutomationOptions options) = Setup();
		using TempDir dataDir = new( "automation-test", create: false );
		using IDisposable env = TestKit.WithEnvVar( HackPDM.Core.Configuration.AppDataPaths.DataDirVariable, dataDir.Path );

		AutomationBridgeServer server = new( registry, options );
		server.Start();
		Assert.True( File.Exists( server.DiscoveryFile ) );
		JsonNode info = JsonNode.Parse( await File.ReadAllTextAsync( server.DiscoveryFile ) )!;
		Assert.Equal( options.PipeName, info[ "pipeName" ]!.GetValue<string>() );
		Assert.Equal( options.Token, info[ "token" ]!.GetValue<string>() );
		if( !OperatingSystem.IsWindows() )
			Assert.Equal( UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode( server.DiscoveryFile ) );
		await server.DisposeAsync();
		Assert.False( File.Exists( server.DiscoveryFile ) );
	}
}