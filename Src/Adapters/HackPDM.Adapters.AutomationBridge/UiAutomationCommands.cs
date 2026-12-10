using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

using HackPDM.Core.Primitives;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.Imaging;
using HackPDM.Presentation.Navigation;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>Registers the commands that drive the desktop UI: navigation, panels, visual tree, dialogs, view models and workflows.</summary>
internal static partial class UiAutomationCommands
{
	private const AutomationHints UiRead = AutomationHints.ReadOnly | AutomationHints.RequiresUi;
	private const AutomationHints UiChange = AutomationHints.ChangesUi | AutomationHints.RequiresUi;
	private const AutomationHints UiAct = AutomationHints.RequiresUi;

	private static readonly string[] DialogResultValues = [ "OK", "Cancel", "Yes", "No", "Retry", "Abort", "Ignore", "TryAgain", "Continue" ];
	private static readonly string[] PanelActionValues = [ "show", "close", "toggle", "detach", "dock", "minimal", "full" ];

	private const string DialogsArgDescription =
		"How dialogs raised while it runs are handled: 'auto_ok' (default; OK-only notices answered, questions shown — answer them with dialogs.respond), "
		+ "'auto_accept' (Yes/OK to everything), 'auto_decline' (No/Cancel to everything), 'show' (show all).";

	private static IEditionServiceProvider? _services;
	private static AutomationAwareDialogService? _dialogService;

	public static void Register(
		AutomationRegistry r,
		IEditionServiceProvider services,
		AutomationAwareDialogService? dialogService )
	{
		_services = services;
		_dialogService = dialogService;

		RegisterNavigation( r );
		RegisterUiTree( r );
		RegisterDialogs( r );
		RegisterViewModels( r );
		RegisterFileManager( r );
		RegisterSession( r );
		RegisterOperations( r );
	}

	private static IEditionServiceProvider RequireServices()
		=> _services ?? throw AutomationException.UiUnavailable( "edition services are not initialized" );

	private static void AddUi(
		this CommandGroup g, string name, string title, string desc, Action<SchemaBuilder>? schema,
		Func<AutomationArgs, AutomationContext, object?> work, AutomationHints? hints = null )
		=> g.Add( name, title, desc, schema, ( a, ctx, token ) => UiThread.RunAsync( () => work( a, ctx ), token ), hints );

	private static void AddUi(
		this CommandGroup g, string name, string title, string desc,
		Func<AutomationArgs, AutomationContext, object?> work, AutomationHints? hints = null )
		=> g.AddUi( name, title, desc, null, work, hints );

	private static void AddVm(
		this CommandGroup g, string name, string title, string desc, Action<SchemaBuilder> extraSchema,
		Func<LiveViewModel, AutomationArgs, object?> work, AutomationHints? hints = null, string vmDesc = "View model key" )
		=> g.AddUi( name, title, desc, s => extraSchema( s.Vm( vmDesc ) ),
			( a, _ ) => work( ViewModelAutomation.Get( a.RequiredString( "vm" ) ), a ), hints );

	private static SchemaBuilder UiDialogs( this SchemaBuilder s, bool withEnum = true )
		=> s.Dialogs( DialogsArgDescription, withEnum );

	internal static Frame? FindNavFrame()
		=> AutomationWindows.Shared.MainWindow?.Content is FrameworkElement fe
			? fe.FindName( "NavFrame" ) as Frame
			: null;

	private static bool IsHomeDrawerOpen( string drawerName )
		=> AutomationWindows.Shared.MainWindow?.Content is FrameworkElement fe
			&& fe.FindName( drawerName ) is UIElement el
			&& el.Visibility == Visibility.Visible;

	private static IReadOnlyList<NavPageContribution> GetNavPages()
		=> RequireServices().Slots.Get<NavPageContribution>( UiSlotKeys.NavRailPages );

	private static NavPageContribution ResolveNavPage( string raw )
	{
		IReadOnlyList<NavPageContribution> pages = GetNavPages();
		foreach( NavPageContribution p in pages ) {
			string viewShort = p.PageType.Name.EndsWith( "View", StringComparison.Ordinal )
				? p.PageType.Name[ ..^"View".Length ]
				: p.PageType.Name;
			if( string.Equals( p.PageId.Value, raw, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( p.PageType.Name, raw, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( viewShort, raw, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( p.Label, raw, StringComparison.OrdinalIgnoreCase ) )
				return p;
		}
		throw AutomationException.Invalid(
			$"Unknown page '{raw}'. Valid pages: {string.Join( ", ", pages.Select( static p => p.PageId.Value ) )}." );
	}

	private static Task EnsurePageAsync( NavPageId page, Type? expectedViewType, CancellationToken token )
		=> UiThread.RunAsync( () => {
			Frame? frame = FindNavFrame();
			if( expectedViewType is null || frame?.Content?.GetType() != expectedViewType )
				RequireServices().GetRequired<INavigationService>().NavigateTo( page );
		}, token );

	private static void RegisterNavigation( AutomationRegistry r )
	{
		CommandGroup nav = r.Group( "nav", UiChange );

		nav.AddUi( "current", "Current page",
			"The page shown in the main window, the rail item selected, whether the status/search drawers are open, and all open windows.",
			static ( _, _ ) => CurrentNav(), UiRead );

		nav.Add( "pages", "Available pages",
			"The pages registered in the navigation rail.",
			static ( _, _ ) => GetNavPages().Select( static p => new {
				page = p.PageId.Value,
				view = p.PageType.Name,
				requiresLogin = p.RequiresActiveSession,
			} ).ToList(), UiRead );

		nav.Add( "go", "Navigate to a page",
			"Shows a page of the main window and waits until it is displayed.",
			static s => s.String( "page", "Page to show (HackFileManager, DependencyGraph, ProfileManager, Configuration, Settings)", required: true )
				.TimeoutMs( 10_000, "How long to wait for the page", 0, 60_000 ),
			static async ( a, _, token ) => {
				string raw = a.RequiredString( "page" );
				NavPageContribution contrib = ResolveNavPage( raw );
				await UiThread.RunAsync(
					() => RequireServices().GetRequired<INavigationService>().NavigateTo( contrib.PageId ), token );
				bool shown = await UiThread.WaitUntilAsync(
					() => FindNavFrame()?.CurrentSourcePageType is { } t
						&& ( t == contrib.PageType || string.Equals( t.Name, "NotLoggedInView", StringComparison.Ordinal ) ),
					a.TimeSpanMs( "timeout_ms", 10_000 ), token );
				return new { requested = raw, shown, state = await UiThread.RunAsync( CurrentNav, token ) };
			} );

		nav.Add( "back", "Go back",
			"Goes back to the previously shown page (the rail's back button).",
			static ( _, _, token ) => UiThread.RunAsync<object?>( async () => {
				if( AutomationWindows.Shared.MainWindow?.Content is FrameworkElement home ) {
					MethodInfo? goBackAsync = home.GetType().GetMethod(
						"GoBackAsync", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic );
					if( goBackAsync is not null && goBackAsync.Invoke( home, null ) is Task task ) {
						await task;
						return CurrentNav();
					}
				}
				Frame? frame = FindNavFrame() ?? throw AutomationException.UiUnavailable( "the home page is not loaded" );
				if( frame.CanGoBack )
					frame.GoBack();
				return CurrentNav();
			}, token ) );

		CommandGroup panels = r.Group( "panels", UiChange );
		foreach( (string panel, string title, DockPanelKind kind) in new[]
		{
			("status", "Status Log", DockPanelKind.Status),
			("search", "Search Vault", DockPanelKind.Search),
		} ) {
			panels.Add( panel, $"{title} panel",
				$"Shows, hides or rearranges the {title} panel: show, close, toggle, detach, dock, minimal or full.",
				static s => s.String( "action", "What to do", required: true, @enum: PanelActionValues ),
				async ( a, _, token ) => {
					string action = a.RequiredString( "action" ).ToLowerInvariant();
					await UiThread.RunAsync( () => ExecutePanelActionAsync( kind, action, token ), token );
					await Task.Delay( 250, token );
					return await UiThread.RunAsync( CurrentNav, token );
				} );
		}
	}

	private static Task ExecutePanelActionAsync( DockPanelKind kind, string action, CancellationToken token )
	{
		IDockablePanelService svc = RequireServices().GetRequired<IDockablePanelService>();
		if( action == "detach" )
			return svc.DetachAsync( kind, token );
		Action act = action switch
		{
			"show" => () => svc.Show( kind ),
			"close" => () => svc.Close( kind ),
			"toggle" => () => svc.Toggle( kind ),
			"dock" => () => svc.Dock( kind ),
			"minimal" => () => svc.SetMinimalMode( kind, true ),
			"full" => () => svc.ShowFull( kind ),
			_ => throw AutomationArgs.Invalid( "action", "show, close, toggle, detach, dock, minimal or full" ),
		};
		act();
		return Task.CompletedTask;
	}

	private static object CurrentNav()
	{
		Frame? frame = FindNavFrame();
		Type? currentPageType = frame?.CurrentSourcePageType;
		NavPageContribution? activeContrib = currentPageType is null
			? null
			: GetNavPages().FirstOrDefault( p => p.PageType == currentPageType );

		return new {
			page = currentPageType?.Name,
			railItem = activeContrib?.PageId.Value,
			canGoBack = frame?.CanGoBack ?? false,
			statusDrawerOpen = IsHomeDrawerOpen( "DockedStatusDrawer" ),
			searchDrawerOpen = IsHomeDrawerOpen( "DockedSearchDrawer" ),
			loggedIn = RequireServices().Pdm.Session.Current.IsAuthenticated,
			windows = AutomationWindows.Shared.All.Select( static w => UiInspector.DescribeWindow( w.Id, w.Window ) ).ToList(),
		};
	}

	private static UiQuery QueryFrom( AutomationArgs a, bool interactiveDefault ) => new(
		WindowId: a.Int( "window_id" ),
		RootId: a.String( "root_id" ),
		InteractiveOnly: a.Bool( "interactive_only", interactiveDefault ),
		IncludeHidden: a.Bool( "include_hidden", false ),
		IncludeText: a.Bool( "include_text", true ),
		MaxDepth: a.Int( "max_depth", 64 ),
		MaxNodes: a.Int( "max_nodes", 1500 ),
		Name: a.String( "name" ),
		Type: a.String( "type" ),
		Text: a.String( "text" ),
		AutomationId: a.String( "automation_id" ) );

	private static SchemaBuilder SelectorSchema( SchemaBuilder s )
		=> s.Strings(
				("name", "x:Name of the element (exact, case-insensitive)"),
				("type", "Control type, e.g. Button, TextBox, ComboBox, CheckBox, ListView, TreeViewItem"),
				("text", "Substring of the label or current text"),
				("automation_id", "AutomationProperties.AutomationId") )
			.WindowId( "Only this window (see nav.current)" )
			.String( "root_id", "Only below this element id" );

	private static void RegisterUiTree( AutomationRegistry r )
	{
		CommandGroup ui = r.Group( "ui", UiRead );

		ui.AddUi( "snapshot", "Snapshot the UI",
			"Describes what is on screen.",
			static s => s.String( "mode", "flat or tree", @default: "flat", @enum: [ "flat", "tree" ] )
				.WindowId()
				.String( "root_id", "Start at this element id" )
				.Booleans(
					("interactive_only", "Only actionable elements, visible text and named landmarks", true),
					("include_text", "Include TextBlocks", true),
					("include_hidden", "Include collapsed elements", false) )
				.Integer( "max_depth", "Maximum depth", @default: 64 )
				.Integer( "max_nodes", "Maximum elements", @default: 1500, minimum: 1, maximum: 20_000 ),
			static ( a, _ ) => UiInspector.Snapshot( QueryFrom( a, true ), a.String( "mode" ) == "tree" ) );

		ui.AddUi( "find", "Find UI elements",
			"Finds elements by x:Name, type, label/text or automation id.",
			static s => SelectorSchema( s )
				.Booleans(
					("interactive_only", "Only actionable elements", false),
					("include_hidden", "Include collapsed elements", false) )
				.Integer( "max", "Maximum matches", @default: 50 ),
			static ( a, _ ) => UiInspector.Find( QueryFrom( a, false ), a.Int( "max", 50 ) )
				.Select( static fe => UiInspector.Describe( fe, fe.XamlRoot?.Content ) )
				.ToList() );

		ui.AddUi( "element", "Inspect an element",
			"Full description of one element (by id from ui.snapshot/ui.find), its data context type and its parent chain.",
			static s => s.String( "id", "Element id", required: true ),
			static ( a, _ ) => UiInspector.DescribeWithAncestors( UiInspector.Resolve( a.RequiredString( "id" ) ) ) );

		ui.Add( "act", "Act on a UI element",
			"Performs a user action on an element given by 'id' or by selector.",
			static s => SelectorSchema( s.String( "id", "Element id" ) )
				.String( "action", "Action to perform", required: true, @enum: UiInspector.SupportedActions )
				.Any( "value", "Action value (text, number, boolean, index, item text or array)" )
				.Integer( "settle_ms", "Wait this long after acting before describing the element again", @default: 150, minimum: 0, maximum: 10_000 ),
			static async ( a, ctx, token ) => {
				JsonElement value = a.OptionalJson( "value" );
				string action = a.RequiredString( "action" );
				JsonObject result = await UiThread.RunAsync( () =>
				{
					FrameworkElement fe = a.NonEmpty( "id" ) is { } id
						? UiInspector.Resolve( id )
						: UiInspector.Find( QueryFrom( a, false ) with { IncludeHidden = false }, 1 ).FirstOrDefault()
							?? throw AutomationException.NotFound( "no element matches the selector" );
					return UiInspector.PerformAsync( fe, action, value );
				}, token );
				if( a.Int( "settle_ms", 150 ) is int settle and > 0 )
					await Task.Delay( settle, token );
				ctx.Emit( "ui.acted", new { action, element = result[ "element" ]?[ "id" ]?.GetValue<string>() } );
				return result;
			}, UiAct );

		ui.Add( "wait_for", "Wait for an element",
			"Waits until an element matching the selector appears (or disappears with gone=true).",
			static s => SelectorSchema( s )
				.Boolean( "gone", "Wait for it to disappear instead", @default: false )
				.TimeoutMs( 10_000, "Maximum wait", 0, 300_000 ),
			static async ( a, _, token ) => {
				UiQuery q = QueryFrom( a, false );
				bool gone = a.Bool( "gone", false );
				bool met = await UiThread.WaitUntilAsync(
					() => UiInspector.Find( q, 1 ).Count > 0 != gone,
					a.TimeSpanMs( "timeout_ms", 10_000 ), token, pollMs: 150 );
				JsonNode? element = gone || !met
					? null
					: await UiThread.RunAsync( () => (JsonNode)UiInspector.Describe( UiInspector.Find( q, 1 )[ 0 ] ), token );
				return new { met, element };
			} );

		ui.Add( "screenshot", "Screenshot",
			"Captures a window or one element as a PNG.",
			static s => s.WindowId( "Window to capture (default main window)" )
				.Strings(
					("element_id", "Capture only this element"),
					("save_path", $"Also write the PNG to this absolute '.png' path inside Temp, AppData, or {AutomationOptions.ScreenshotDirectoryVariable}") )
				.Boolean( "include_data", "Return the PNG as base64", @default: true ),
			CaptureScreenshotAsync );

		ui.AddUi( "close_window", "Close a window",
			"Closes a secondary window (detached panel, preview window, message box). The main window cannot be closed this way.",
			static s => s.WindowId( "Window id from nav.current", required: true ),
			static ( a, _ ) => {
				Window window = AutomationWindows.Shared.Find( a.RequiredInt( "window_id" ) )
					?? throw AutomationException.NotFound( "no such window" );
				if( ReferenceEquals( window, AutomationWindows.Shared.MainWindow ) )
					throw AutomationException.Invalid( "the main window cannot be closed through automation" );
				window.Close();
				return new { closed = true };
			}, UiChange );
	}

	internal static string ValidateScreenshotSavePath( string rawPath, AutomationPolicy policy )
	{
		ArgumentNullException.ThrowIfNull( policy );
		if( policy.ReadOnly )
			throw AutomationException.Disabled( "Writing screenshots to disk ('save_path') is denied in read-only mode." );
		if( !policy.AllowDestructive )
			throw AutomationException.Disabled( "Writing screenshots to disk ('save_path') is denied under non-destructive policy." );

		if( string.IsNullOrWhiteSpace( rawPath ) || rawPath.Contains( '\0' ) )
			throw AutomationException.Invalid( "'save_path' must be a valid absolute '.png' file path." );
		if( !Path.IsPathFullyQualified( rawPath ) )
			throw AutomationException.Invalid( "'save_path' must be an absolute path." );

		string fullPath;
		try {
			fullPath = Path.GetFullPath( rawPath );
		} catch( Exception ex ) when( ex is ArgumentException or PathTooLongException or NotSupportedException ) {
			throw AutomationException.Invalid( $"Invalid 'save_path': {ex.Message}" );
		}

		if( !string.Equals( Path.GetExtension( fullPath ), ".png", StringComparison.OrdinalIgnoreCase ) )
			throw AutomationException.Invalid( "'save_path' must end with '.png'." );
		if( Directory.Exists( fullPath ) || Path.GetDirectoryName( fullPath ) is null )
			throw AutomationException.Invalid( "'save_path' must name a '.png' file, not a directory." );
		if( !IsInsideAllowedScreenshotRoot( rawPath ) ) {
			throw AutomationException.Invalid(
				$"'save_path' must be inside an allowed screenshot directory (Temp, PdmConstants.TemporaryPath, AppData, or {AutomationOptions.ScreenshotDirectoryVariable})." );
		}

		return fullPath;
	}

	private static bool IsInsideAllowedScreenshotRoot( string candidatePath )
	{
		string?[] allowedRoots =
		[
			Path.GetTempPath(),
			PdmConstants.TemporaryPath,
			HackPDM.Core.Configuration.AppDataPaths.Data,
			Environment.GetEnvironmentVariable( AutomationOptions.ScreenshotDirectoryVariable ),
		];

		foreach( string? rawRoot in allowedRoots ) {
			if( string.IsNullOrWhiteSpace( rawRoot ) )
				continue;
			string root = rawRoot.Trim();
			if( !Path.IsPathFullyQualified( root ) )
				continue;
			if( PwaPaths.IsInsideDirectory( candidatePath, root, allowRoot: false ) )
				return true;
		}
		return false;
	}

	internal static async Task<object?> CaptureScreenshotAsync( AutomationArgs a, AutomationContext ctx, CancellationToken token )
	{
		string? validatedSavePath = a.NonEmpty( "save_path" ) is { } rawPath
			? ValidateScreenshotSavePath( rawPath, ctx.Registry.Policy )
			: null;

		(byte[] bgra, int w, int h) = await UiThread.RunAsync( () => {
			UIElement target = a.NonEmpty( "element_id" ) is { } eid
				? UiInspector.Resolve( eid )
				: ( a.Int( "window_id" ) is int wid ? AutomationWindows.Shared.Find( wid ) : AutomationWindows.Shared.MainWindow )?.Content
					?? throw AutomationException.NotFound( "no such window" );
			return UiInspector.CapturePixelsAsync( target );
		}, token );

		byte[] png = await Task.Run( () => PngEncoder.FromBgra( bgra, w, h ), token );
		if( validatedSavePath is not null ) {
			Directory.CreateDirectory( Path.GetDirectoryName( validatedSavePath )! );
			await File.WriteAllBytesAsync( validatedSavePath, png, token );
		}
		return new {
			mimeType = "image/png",
			width = w,
			height = h,
			bytes = png.Length,
			savedTo = validatedSavePath,
			base64 = a.Bool( "include_data", true ) ? Convert.ToBase64String( png ) : null,
		};
	}

	private static void RegisterDialogs( AutomationRegistry r )
	{
		CommandGroup dialogs = r.Group( "dialogs", UiRead );

		dialogs.Add( "list", "Open dialogs",
			"Message boxes currently waiting for an answer.",
			static ( _, _ ) => ( _dialogService?.OpenDialogs ?? [] )
				.Select( AutomationAwareDialogService.DescribeDialog )
				.ToList() );

		dialogs.AddUi( "respond", "Answer a dialog",
			"Answers an open message box as if its button were clicked.",
			static s => s.Integer( "id", "Dialog id from dialogs.list (default: newest)" )
				.String( "result", "Button to press", required: true, @enum: DialogResultValues ),
			static ( a, _ ) => {
				AutomationAwareDialogService svc = _dialogService
					?? throw AutomationException.UiUnavailable( "automation dialog decorator is not active" );
				DialogResult result = a.RequiredEnum<DialogResult>( "result" );
				OpenAutomationDialog answered = svc.Respond( a.Int( "id" ), result );
				return new { answered = answered.Id, result = result.ToString() };
			}, UiAct );
	}

	private static void RegisterViewModels( AutomationRegistry r )
	{
		CommandGroup vm = r.Group( "vm", UiRead );

		vm.AddUi( "list", "Live view models",
			"The view models behind the pages and panels that are open.",
			static ( _, _ ) => ViewModelAutomation.Discover().Select( static m => new JsonObject {
				[ "key" ] = m.Key,
				[ "page" ] = m.Page,
				[ "windowId" ] = m.WindowId,
				[ "commands" ] = ViewModelAutomation.CommandNames( m ),
			} ).ToList() );

		vm.AddVm( "describe", "Describe a view model",
			"A view model's commands, properties and public methods.",
			static s => s.Boolean( "values", "Include current property values", @default: true ),
			static ( m, a ) => ViewModelAutomation.Describe( m, a.Bool( "values", true ) ),
			vmDesc: "View model key from vm.list" );

		vm.AddVm( "get", "Read a view-model property",
			"Reads one property of a live view model.",
			static s => s.String( "property", "Property name", required: true )
				.Integer( "offset", "First item for collections", @default: 0, minimum: 0 )
				.Integer( "max_items", "Items for collections", @default: 100, minimum: 1, maximum: 5000 ),
			static ( m, a ) => ViewModelAutomation.ReadProperty(
				m, a.RequiredString( "property" ), a.Int( "max_items", 100 ), a.Int( "offset", 0 ) ) );

		vm.AddVm( "set", "Set a view-model property",
			"Sets a writable property of a live view model.",
			static s => s.String( "property", "Property name", required: true ).Any( "value", "New value", required: true ),
			static ( m, a ) => ViewModelAutomation.SetProperty( m, a.RequiredString( "property" ), a.Required( "value" ) ),
			UiChange );

		vm.Add( "invoke", "Run a view-model command",
			"Executes a command of a live view model.",
			static s => s.Vm()
				.String( "command", "Command name, with or without the 'Command' suffix", required: true )
				.Any( "parameter", "Command parameter, if it takes one" )
				.Boolean( "wait", "Wait for an async command to finish", @default: true )
				.UiDialogs(),
			static ( a, ctx, token ) => InvokeVmCommandInScopeAsync(
				a, ctx, token, a.RequiredString( "vm" ), a.RequiredString( "command" ),
				a.OptionalJson( "parameter" ), a.Bool( "wait", true ) ), UiAct );

		vm.Add( "call", "Call a view-model method",
			"Calls a public method of a live view model.",
			static s => s.Vm()
				.String( "method", "Method name", required: true )
				.Any( "args", "Arguments: array or object" )
				.UiDialogs( withEnum: false ),
			static ( a, ctx, token ) => RunInUiScopeAsync( a, ctx, token, () => ViewModelAutomation.CallMethodAsync(
				ViewModelAutomation.Get( a.RequiredString( "vm" ) ),
				a.RequiredString( "method" ), a.OptionalJson( "args" ) ) ), UiAct );
	}

	private static void RegisterOperations( AutomationRegistry r )
	{
		CommandGroup ops = r.Group( "operations", UiAct );

		ops.AddUi( "cancel", "Cancel the running operation",
			"Cancels the PDM operation in progress.",
			static s => s.Boolean( "silent", "Cancel without the confirmation notice", @default: true ),
			static ( a, _ ) => {
				if( RequireServices().GetOptional<IOperationReporter>() is { } reporter ) {
					if( a.Bool( "silent", true )
						&& reporter.GetType().GetMethod( "CancelSilent", BindingFlags.Instance | BindingFlags.Public ) is { } silentMethod )
						silentMethod.Invoke( reporter, null );
					else
						reporter.Cancel();
				}
				return new { cancelRequested = true };
			} );

		ops.AddUi( "toggle_pause", "Pause / resume",
			"Pauses the running PDM operation, or resumes it if paused.",
			static ( _, _ ) => {
				if( RequireServices().GetOptional<IOperationReporter>() is { } reporter
					&& reporter.GetType().GetMethod( "TogglePause", BindingFlags.Instance | BindingFlags.Public ) is { } toggleMethod ) {
					toggleMethod.Invoke( reporter, null );
				}
				return new { toggled = true };
			} );

		ops.AddUi( "status", "Operation progress",
			"Progress of the current/last PDM operation and the latest log lines.",
			static s => s.Integer( "lines", "Recent log lines", @default: 30, minimum: 0, maximum: 1000 ),
			static ( a, ctx ) => new {
				state = ViewModelAutomation.ReadScalarValues( ViewModelAutomation.Get( "StatusDialogViewModel" ) ),
				log = ctx.Registry.Events
					.PayloadsSince( Math.Max( 0, ctx.Registry.Events.LastSequence - 5000 ), int.MaxValue, "status.log" )
					.TakeLast( a.Int( "lines", 30 ) )
					.ToList(),
				openDialogs = ( _dialogService?.OpenDialogs ?? [] )
					.Select( AutomationAwareDialogService.DescribeDialog )
					.ToList(),
			}, UiRead );
	}

	private static Task<object?> InvokeVmCommandInScopeAsync(
		AutomationArgs a, AutomationContext ctx, CancellationToken token,
		string vmKey, string command, JsonElement parameter = default, bool wait = true )
		=> RunInUiScopeAsync( a, ctx, token, () =>
			ViewModelAutomation.InvokeCommandAsync( ViewModelAutomation.Get( vmKey ), command, parameter, wait ) );

	private static async Task<object?> RunInUiScopeAsync(
		AutomationArgs a, AutomationContext ctx, CancellationToken token, Func<Task<object?>> work )
	{
		AutomationEventHub events = ctx.Registry.Events;
		DialogCaptureRun capture = new( a, events, maxLog: 300 );
		object? result = await UiThread.RunAsync( async () =>
		{
			using IDisposable _ = capture.Begin();
			return await work();
		}, token );
		return new {
			result,
			dialogs = capture.DialogSummaries(),
			openDialogs = ( _dialogService?.OpenDialogs ?? [] )
				.Select( AutomationAwareDialogService.DescribeDialog )
				.ToList(),
			log = capture.StatusLog(),
		};
	}
}