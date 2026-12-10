using System.Text.Json;
using System.Text.Json.Nodes;

using HackPDM.Core.Application;
using HackPDM.Core.Primitives;
using HackPDM.Presentation.Commands;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.Imaging;
using HackPDM.Presentation.Navigation;
using HackPDM.UI.Contracts;

using Microsoft.UI.Xaml;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>Registers the commands that drive the desktop UI via typed <c>HackPDM.UI.Contracts</c> and <c>HackPDM.Presentation.Contracts</c>.</summary>
internal static partial class UiAutomationCommands
{
	private sealed record UiCommandContext(
		IEditionServiceProvider Services,
		AutomationWindows Windows,
		AutomationDialogTracker Dialogs );

	private const AutomationHints UiRead = AutomationHints.ReadOnly | AutomationHints.RequiresUi;
	private const AutomationHints UiChange = AutomationHints.ChangesUi | AutomationHints.RequiresUi;
	private const AutomationHints UiAct = AutomationHints.RequiresUi;

	private static readonly string[] s_dialogResultValues = [ "OK", "Cancel", "Yes", "No", "Retry", "Abort", "Ignore", "TryAgain", "Continue" ];
	private static readonly string[] s_panelActionValues = [ "show", "close", "toggle", "detach", "dock", "minimal", "full" ];

	private const string DialogsArgDescription =
		"How dialogs raised while it runs are handled: 'auto_ok' (default; OK-only notices answered, questions shown — answer them with dialogs.respond), "
		+ "'auto_accept' (Yes/OK to everything), 'auto_decline' (No/Cancel to everything), 'show' (show all).";

	public static void Register(
		AutomationRegistry r,
		IEditionServiceProvider services,
		AutomationWindows windows,
		AutomationDialogTracker dialogs )
	{
		ArgumentNullException.ThrowIfNull( r );
		ArgumentNullException.ThrowIfNull( services );
		ArgumentNullException.ThrowIfNull( windows );
		ArgumentNullException.ThrowIfNull( dialogs );

		UiCommandContext ui = new( services, windows, dialogs );

		RegisterNavigation( r, ui );
		RegisterUiTree( r, ui );
		RegisterDialogs( r, ui );
		RegisterViewModels( r, ui );
		RegisterFileManager( r, ui );
		RegisterSession( r, ui );
		RegisterOperations( r, ui );
	}

	private static void AddUi(
		this CommandGroup g, string name, string title, string desc, Action<SchemaBuilder>? schema,
		Func<AutomationArgs, AutomationContext, object?> work, AutomationHints? hints = null )
	{
		g.Add( name, title, desc, schema, ( a, ctx, token ) => UiThread.RunAsync( () => work( a, ctx ), token ), hints );
	}

	private static void AddUi(
		this CommandGroup g, string name, string title, string desc,
		Func<AutomationArgs, AutomationContext, object?> work, AutomationHints? hints = null )
	{
		g.AddUi( name, title, desc, null, work, hints );
	}

	private static void AddVm(
		this CommandGroup g, AutomationWindows windows, string name, string title, string desc,
		Action<SchemaBuilder> extraSchema, Func<LiveViewModel, AutomationArgs, object?> work,
		AutomationHints? hints = null, string vmDesc = "View model key" )
	{
		g.AddUi( name, title, desc, s => extraSchema( s.Vm( vmDesc ) ),
			( a, _ ) => work( ViewModelAutomation.Get( windows, a.RequiredString( "vm" ) ), a ), hints );
	}

	private static SchemaBuilder UiDialogs( this SchemaBuilder s, bool withEnum = true )
	{
		return s.Dialogs( DialogsArgDescription, withEnum );
	}

	private static IReadOnlyList<NavPageContribution> GetNavPages( UiCommandContext ui )
	{
		return ui.Services.Slots.Get<NavPageContribution>( UiSlotKeys.NavRailPages );
	}

	private static NavPageContribution ResolveNavPage( UiCommandContext ui, string raw )
	{
		IReadOnlyList<NavPageContribution> pages = GetNavPages( ui );
		foreach( NavPageContribution p in pages ) {
			string viewShort = p.PageType.Name.EndsWith( "View", StringComparison.Ordinal )
				? p.PageType.Name[ ..^"View".Length ]
				: p.PageType.Name;
			if( string.Equals( p.PageId.Value, raw, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( p.PageType.Name, raw, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( viewShort, raw, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( p.Label, raw, StringComparison.OrdinalIgnoreCase ) ) {
				return p;
			}
		}
		throw AutomationException.Invalid(
			$"Unknown page '{raw}'. Valid pages: {string.Join( ", ", pages.Select( static p => p.PageId.Value ) )}." );
	}

	private static Task EnsurePageAsync( UiCommandContext ui, NavPageId page, Type? expectedViewType, CancellationToken token )
	{
		return UiThread.RunAsync( () => {
			IUiShellHost? shell = ui.Services.GetOptional<IUiShellHost>();
			if( expectedViewType is null || shell?.CurrentPageType != expectedViewType ) {
				if( shell is not null ) {
					shell.NavigateTo( page );
				} else {
					ui.Services.GetRequired<INavigationService>().NavigateTo( page );
				}
			}
		}, token );
	}

	private static void RegisterNavigation( AutomationRegistry r, UiCommandContext ui )
	{
		CommandGroup nav = r.Group( "nav", UiChange );

		nav.AddUi( "current", "Current page",
			"The page shown in the main window, the rail item selected, whether the status/search drawers are open, and all open windows.",
			( _, _ ) => CurrentNav( ui ), UiRead );

		nav.Add( "pages", "Available pages",
			"The pages registered in the navigation rail.",
			( _, _ ) => GetNavPages( ui ).Select( static p => new {
				page = p.PageId.Value,
				view = p.PageType.Name,
				requiresLogin = p.RequiresActiveSession,
			} ).ToList(), UiRead );

		nav.Add( "go", "Navigate to a page",
			"Shows a page of the main window and waits until it is displayed.",
			static s => s.String( "page", "Page to show (HackFileManager, DependencyGraph, ProfileManager, Configuration, Settings)", required: true )
				.TimeoutMs( 10_000, "How long to wait for the page", 0, 60_000 ),
			async ( a, _, token ) => {
				string raw = a.RequiredString( "page" );
				NavPageContribution contrib = ResolveNavPage( ui, raw );
				IUiShellHost? shell = ui.Services.GetOptional<IUiShellHost>();
				await UiThread.RunAsync( () => {
					if( shell is not null ) {
						shell.NavigateTo( contrib.PageId );
					} else {
						ui.Services.GetRequired<INavigationService>().NavigateTo( contrib.PageId );
					}
				}, token );
				bool shown = await UiThread.WaitUntilAsync(
					() => shell?.CurrentPageType is { } t
						&& ( t == contrib.PageType || string.Equals( t.Name, "NotLoggedInView", StringComparison.Ordinal ) ),
					a.TimeSpanMs( "timeout_ms", 10_000 ),
					token );
				return new { requested = raw, shown, state = await UiThread.RunAsync( () => CurrentNav( ui ), token ) };
			} );

		nav.Add( "back", "Go back",
			"Goes back to the previously shown page (the rail's back button).",
			( _, _, token ) => UiThread.RunAsync<object?>( async () => {
				IUiShellHost shell = ui.Services.GetOptional<IUiShellHost>()
					?? throw AutomationException.UiUnavailable( "the home shell host is not loaded" );
				await shell.GoBackAsync( token );
				return CurrentNav( ui );
			}, token ) );

		CommandGroup panels = r.Group( "panels", UiChange );
		foreach( (string panel, string title, DockPanelId panelId) in new[]
		{
			("status", "Status Log", DockPanelId.Status),
			("search", "Search Vault", DockPanelId.Search),
		} ) {
			panels.Add( panel, $"{title} panel",
				$"Shows, hides or rearranges the {title} panel: show, close, toggle, detach, dock, minimal or full.",
				static s => s.String( "action", "What to do", required: true, @enum: s_panelActionValues ),
				async ( a, _, token ) => {
					string action = a.RequiredString( "action" ).ToLowerInvariant();
					await UiThread.RunAsync( () => ExecutePanelActionAsync( ui, panelId, action, token ), token );
					await Task.Delay( 250, token );
					return await UiThread.RunAsync( () => CurrentNav( ui ), token );
				} );
		}

		panels.AddUi( "list", "List dock panels",
			"Lists all registered dockable panels from UiSlotKeys.ShellDockPanels and whether each is open.",
			( _, _ ) => {
				IUiShellHost? shell = ui.Services.GetOptional<IUiShellHost>();
				return ui.Services.Slots.Get<DockPanelContribution>( UiSlotKeys.ShellDockPanels )
					.Select( p => new {
						id = p.PanelId.Value,
						contributionId = p.ContributionId,
						title = p.Title,
						zone = p.DefaultZone.ToString(),
						isOpen = shell?.IsDockPanelOpen( p.PanelId ) ?? false,
					} )
					.ToList();
			}, UiRead );

		panels.Add( "control", "Control any dock panel",
			"Shows, hides, or rearranges any registered DockPanelId: show, close, toggle, detach, dock, minimal or full.",
			static s => s.String( "panel_id", "Open DockPanelId value (e.g. kernel.dock.status or plugin panel id)", required: true )
				.String( "action", "What to do", required: true, @enum: s_panelActionValues ),
			async ( a, _, token ) => {
				DockPanelId panelId = ResolveDockPanelId( ui, a.RequiredString( "panel_id" ) );
				string action = a.RequiredString( "action" ).ToLowerInvariant();
				await UiThread.RunAsync( () => ExecutePanelActionAsync( ui, panelId, action, token ), token );
				await Task.Delay( 250, token );
				return await UiThread.RunAsync( () => CurrentNav( ui ), token );
			} );
	}

	private static DockPanelId ResolveDockPanelId( UiCommandContext ui, string raw )
	{
		if( string.Equals( raw, "status", StringComparison.OrdinalIgnoreCase ) ) {
			return DockPanelId.Status;
		}
		if( string.Equals( raw, "search", StringComparison.OrdinalIgnoreCase ) ) {
			return DockPanelId.Search;
		}
		IReadOnlyList<DockPanelContribution> registered = ui.Services.Slots.Get<DockPanelContribution>( UiSlotKeys.ShellDockPanels );
		DockPanelContribution? match = registered.FirstOrDefault(
			p => string.Equals( p.PanelId.Value, raw, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( p.ContributionId, raw, StringComparison.OrdinalIgnoreCase )
				|| string.Equals( p.Title, raw, StringComparison.OrdinalIgnoreCase ) );
		return match?.PanelId ?? new DockPanelId( raw.Trim() );
	}

	private static Task ExecutePanelActionAsync( UiCommandContext ui, DockPanelId panelId, string action, CancellationToken token )
	{
		IDockablePanelService svc = ui.Services.GetRequired<IDockablePanelService>();
		if( action == "detach" ) {
			return svc.DetachAsync( panelId, token );
		}
		Action act = action switch
		{
			"show" => () => svc.Show( panelId ),
			"close" => () => svc.Close( panelId ),
			"toggle" => () => svc.Toggle( panelId ),
			"dock" => () => svc.Dock( panelId ),
			"minimal" => () => svc.SetMinimalMode( panelId, true ),
			"full" => () => svc.ShowFull( panelId ),
			_ => throw AutomationArgs.Invalid( "action", "show, close, toggle, detach, dock, minimal or full" ),
		};
		act();
		return Task.CompletedTask;
	}

	private static object CurrentNav( UiCommandContext ui )
	{
		IUiShellHost? shell = ui.Services.GetOptional<IUiShellHost>();
		Type? currentPageType = shell?.CurrentPageType;
		NavPageContribution? activeContrib = currentPageType is null
			? null
			: GetNavPages( ui ).FirstOrDefault( p => p.PageType == currentPageType );

		return new {
			page = currentPageType?.Name,
			railItem = shell?.CurrentPage?.Value ?? activeContrib?.PageId.Value,
			canGoBack = shell?.CanGoBack ?? false,
			statusDrawerOpen = shell?.IsDockPanelOpen( DockPanelId.Status ) ?? false,
			searchDrawerOpen = shell?.IsDockPanelOpen( DockPanelId.Search ) ?? false,
			loggedIn = ui.Services.Pdm.Session.Current.IsAuthenticated,
			windows = ui.Windows.All.Select( w => UiInspector.DescribeWindow( w.Id, w.Window, ui.Windows, shell ) ).ToList(),
		};
	}

	private static UiQuery QueryFrom( AutomationArgs a, bool interactiveDefault )
	{
		return new UiQuery(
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
	}

	private static SchemaBuilder SelectorSchema( SchemaBuilder s )
	{
		return s.Strings(
				("name", "x:Name of the element (exact, case-insensitive)"),
				("type", "Control type, e.g. Button, TextBox, ComboBox, CheckBox, ListView, TreeViewItem"),
				("text", "Substring of the label or current text"),
				("automation_id", "AutomationProperties.AutomationId") )
			.WindowId( "Only this window (see nav.current)" )
			.String( "root_id", "Only below this element id" );
	}

	private static void RegisterUiTree( AutomationRegistry r, UiCommandContext ui )
	{
		CommandGroup grp = r.Group( "ui", UiRead );

		grp.AddUi( "snapshot", "Snapshot the UI",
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
			( a, _ ) => UiInspector.Snapshot( QueryFrom( a, true ), a.String( "mode" ) == "tree", ui.Windows, ui.Services.GetOptional<IUiShellHost>() ) );

		grp.AddUi( "find", "Find UI elements",
			"Finds elements by x:Name, type, label/text or automation id.",
			static s => SelectorSchema( s )
				.Booleans(
					("interactive_only", "Only actionable elements", false),
					("include_hidden", "Include collapsed elements", false) )
				.Integer( "max", "Maximum matches", @default: 50 ),
			( a, _ ) => UiInspector.Find( QueryFrom( a, false ), a.Int( "max", 50 ), ui.Windows )
				.Select( static fe => UiInspector.Describe( fe, fe.XamlRoot?.Content ) )
				.ToList() );

		grp.AddUi( "element", "Inspect an element",
			"Full description of one element (by id from ui.snapshot/ui.find), its data context type and its parent chain.",
			static s => s.String( "id", "Element id", required: true ),
			static ( a, _ ) => UiInspector.DescribeWithAncestors( UiInspector.Resolve( a.RequiredString( "id" ) ) ) );

		grp.Add( "act", "Act on a UI element",
			"Performs a user action on an element given by 'id' or by selector.",
			static s => SelectorSchema( s.String( "id", "Element id" ) )
				.String( "action", "Action to perform", required: true, @enum: UiInspector.SupportedActions )
				.Any( "value", "Action value (text, number, boolean, index, item text or array)" )
				.Integer( "settle_ms", "Wait this long after acting before describing the element again", @default: 150, minimum: 0, maximum: 10_000 ),
			async ( a, ctx, token ) => {
				JsonElement value = a.OptionalJson( "value" );
				string action = a.RequiredString( "action" );
				JsonObject result = await UiThread.RunAsync( () =>
				{
					FrameworkElement fe = a.NonEmpty( "id" ) is { } id
						? UiInspector.Resolve( id )
						: UiInspector.Find( QueryFrom( a, false ) with { IncludeHidden = false }, 1, ui.Windows ).FirstOrDefault()
							?? throw AutomationException.NotFound( "no element matches the selector" );
					return UiInspector.PerformAsync( fe, action, value );
				}, token );
				if( a.Int( "settle_ms", 150 ) is int settle and > 0 ) {
					await Task.Delay( settle, token );
				}
				ctx.Emit( "ui.acted", new { action, element = result[ "element" ]?[ "id" ]?.GetValue<string>() } );
				return result;
			}, UiAct );

		grp.Add( "wait_for", "Wait for an element",
			"Waits until an element matching the selector appears (or disappears with gone=true).",
			static s => SelectorSchema( s )
				.Boolean( "gone", "Wait for it to disappear instead", @default: false )
				.TimeoutMs( 10_000, "Maximum wait", 0, 300_000 ),
			async ( a, _, token ) => {
				UiQuery q = QueryFrom( a, false );
				bool gone = a.Bool( "gone", false );
				bool met = await UiThread.WaitUntilAsync(
					() => UiInspector.Find( q, 1, ui.Windows ).Count > 0 != gone,
					a.TimeSpanMs( "timeout_ms", 10_000 ), token, pollMs: 150 );
				JsonNode? element = gone || !met
					? null
					: await UiThread.RunAsync( () => (JsonNode)UiInspector.Describe( UiInspector.Find( q, 1, ui.Windows )[ 0 ] ), token );
				return new { met, element };
			} );

		grp.Add( "screenshot", "Screenshot",
			"Captures a window or one element as a PNG.",
			static s => s.WindowId( "Window to capture (default main window)" )
				.Strings(
					("element_id", "Capture only this element"),
					("save_path", $"Also write the PNG to this absolute '.png' path inside Temp, AppData, or {AutomationOptions.ScreenshotDirectoryVariable}") )
				.Boolean( "include_data", "Return the PNG as base64", @default: true ),
			( a, ctx, token ) => CaptureScreenshotCoreAsync( a, ctx, ui.Windows, token ) );

		grp.AddUi( "close_window", "Close a window",
			"Closes a secondary window (detached panel, preview window, message box). The main window cannot be closed this way.",
			static s => s.WindowId( "Window id from nav.current", required: true ),
			( a, _ ) => {
				Window window = ui.Windows.Find( a.RequiredInt( "window_id" ) )
					?? throw AutomationException.NotFound( "no such window" );
				if( ReferenceEquals( window, ui.Windows.MainWindow ) ) {
					throw AutomationException.Invalid( "the main window cannot be closed through automation" );
				}
				window.Close();
				return new { closed = true };
			}, UiChange );

		grp.AddUi( "commands", "List registered UI commands",
			"Lists all declarative UI commands registered in ICommandDispatcher.",
			static s => s.String( "prefix", "Optional command ID prefix filter" ),
			( a, _ ) => {
				string? prefix = a.NonEmpty( "prefix" );
				return ui.Services.Commands.GetAllDescriptors()
					.Where( d => prefix is null || d.CommandId.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) )
					.Select( d => new {
						id = d.CommandId,
						title = d.Title,
						description = d.Description,
						canExecute = ui.Services.Commands.CanExecute( d.CommandId, ui.Services ),
						allowWhileUiLocked = d.AllowWhileUiLocked,
					} )
					.ToList();
			}, UiRead );

		grp.Add( "execute_command", "Execute a registered UI command",
			"Executes a declarative UI command through ICommandDispatcher by stable command ID.",
			static s => s.String( "command_id", "Registered command ID from ui.commands", required: true )
				.Any( "parameter", "Optional command parameter" )
				.UiDialogs(),
			( a, ctx, token ) => RunInUiScopeAsync( ui, a, ctx, token, async () => {
				string commandId = a.RequiredString( "command_id" );
				if( !ui.Services.Commands.IsRegistered( commandId ) ) {
					throw AutomationException.NotFound( $"No UI command '{commandId}' is registered in ICommandDispatcher." );
				}
				object? param = a.Has( "parameter" ) ? a.Plain( "parameter" ) : ui.Services;
				if( !ui.Services.Commands.CanExecute( commandId, param ) ) {
					throw AutomationException.Busy( $"UI command '{commandId}' cannot execute right now." );
				}
				await ui.Services.Commands.ExecuteAsync( commandId, param, token );
				return ( object )new { commandId, completed = true };
			} ), UiAct );
	}

	internal static string ValidateScreenshotSavePath( string rawPath, AutomationPolicy policy )
	{
		ArgumentNullException.ThrowIfNull( policy );
		if( policy.ReadOnly ) {
			throw AutomationException.Disabled( "Writing screenshots to disk ('save_path') is denied in read-only mode." );
		}
		if( !policy.AllowDestructive ) {
			throw AutomationException.Disabled( "Writing screenshots to disk ('save_path') is denied under non-destructive policy." );
		}

		if( string.IsNullOrWhiteSpace( rawPath ) || rawPath.Contains( '\0' ) ) {
			throw AutomationException.Invalid( "'save_path' must be a valid absolute '.png' file path." );
		}
		if( !Path.IsPathFullyQualified( rawPath ) ) {
			throw AutomationException.Invalid( "'save_path' must be an absolute path." );
		}

		string fullPath;
		try {
			fullPath = Path.GetFullPath( rawPath );
		} catch( Exception ex ) when( ex is ArgumentException or PathTooLongException or NotSupportedException ) {
			throw AutomationException.Invalid( $"Invalid 'save_path': {ex.Message}" );
		}

		if( !string.Equals( Path.GetExtension( fullPath ), ".png", StringComparison.OrdinalIgnoreCase ) ) {
			throw AutomationException.Invalid( "'save_path' must end with '.png'." );
		}
		if( Directory.Exists( fullPath ) || Path.GetDirectoryName( fullPath ) is null ) {
			throw AutomationException.Invalid( "'save_path' must name a '.png' file, not a directory." );
		}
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
			if( string.IsNullOrWhiteSpace( rawRoot ) ) {
				continue;
			}
			string root = rawRoot.Trim();
			if( !Path.IsPathFullyQualified( root ) ) {
				continue;
			}
			if( PwaPaths.IsInsideDirectory( candidatePath, root, allowRoot: false ) ) {
				return true;
			}
		}
		return false;
	}

	internal static Task<object?> CaptureScreenshotAsync( AutomationArgs a, AutomationContext ctx, CancellationToken token )
	{
		return CaptureScreenshotCoreAsync( a, ctx, windows: null, token );
	}

	private static async Task<object?> CaptureScreenshotCoreAsync(
		AutomationArgs a,
		AutomationContext ctx,
		AutomationWindows? windows,
		CancellationToken token )
	{
		string? validatedSavePath = a.NonEmpty( "save_path" ) is { } rawPath
			? ValidateScreenshotSavePath( rawPath, ctx.Registry.Policy )
			: null;

		(byte[] bgra, int w, int h) = await UiThread.RunAsync( () => {
			UIElement target = a.NonEmpty( "element_id" ) is { } eid
				? UiInspector.Resolve( eid )
				: ( a.Int( "window_id" ) is int wid ? windows?.Find( wid ) : windows?.MainWindow )?.Content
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

	private static void RegisterDialogs( AutomationRegistry r, UiCommandContext ui )
	{
		CommandGroup dialogs = r.Group( "dialogs", UiRead );

		dialogs.Add( "list", "Open dialogs",
			"Message boxes currently waiting for an answer.",
			( _, _ ) => ui.Dialogs.OpenDialogs
				.Select( AutomationAwareDialogService.DescribeDialog )
				.ToList() );

		dialogs.AddUi( "respond", "Answer a dialog",
			"Answers an open message box as if its button were clicked.",
			static s => s.Integer( "id", "Dialog id from dialogs.list (default: newest)" )
				.String( "result", "Button to press", required: true, @enum: s_dialogResultValues )
				.Boolean( "option_checked", "Optional checkbox state for ConfirmWithOptionAsync dialogs" ),
			( a, _ ) => {
				DialogResult result = a.RequiredEnum<DialogResult>( "result" );
				bool? optionChecked = a.Bool( "option_checked" );
				OpenAutomationDialog answered = ui.Dialogs.Respond( a.Int( "id" ), result, optionChecked );
				return new { answered = answered.Id, result = result.ToString(), optionChecked };
			}, UiAct );
	}

	private static void RegisterViewModels( AutomationRegistry r, UiCommandContext ui )
	{
		CommandGroup vm = r.Group( "vm", UiRead );

		vm.AddUi( "list", "Live view models",
			"The view models behind the pages and panels that are open.",
			( _, _ ) => ViewModelAutomation.Discover( ui.Windows ).Select( static m => new JsonObject {
				[ "key" ] = m.Key,
				[ "page" ] = m.Page,
				[ "windowId" ] = m.WindowId,
				[ "commands" ] = ViewModelAutomation.CommandNames( m ),
			} ).ToList() );

		vm.AddVm( ui.Windows, "describe", "Describe a view model",
			"A view model's commands, properties and public methods.",
			static s => s.Boolean( "values", "Include current property values", @default: true ),
			static ( m, a ) => ViewModelAutomation.Describe( m, a.Bool( "values", true ) ),
			vmDesc: "View model key from vm.list" );

		vm.AddVm( ui.Windows, "get", "Read a view-model property",
			"Reads one property of a live view model.",
			static s => s.String( "property", "Property name", required: true )
				.Integer( "offset", "First item for collections", @default: 0, minimum: 0 )
				.Integer( "max_items", "Items for collections", @default: 100, minimum: 1, maximum: 5000 ),
			static ( m, a ) => ViewModelAutomation.ReadProperty(
				m, a.RequiredString( "property" ), a.Int( "max_items", 100 ), a.Int( "offset", 0 ) ) );

		vm.AddVm( ui.Windows, "set", "Set a view-model property",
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
			( a, ctx, token ) => InvokeVmCommandInScopeAsync(
				ui, a, ctx, token, a.RequiredString( "vm" ), a.RequiredString( "command" ),
				a.OptionalJson( "parameter" ), a.Bool( "wait", true ) ), UiAct );

		vm.Add( "call", "Call a view-model method",
			"Calls a public method of a live view model.",
			static s => s.Vm()
				.String( "method", "Method name", required: true )
				.Any( "args", "Arguments: array or object" )
				.UiDialogs( withEnum: false ),
			( a, ctx, token ) => RunInUiScopeAsync( ui, a, ctx, token, () => ViewModelAutomation.CallMethodAsync(
				ViewModelAutomation.Get( ui.Windows, a.RequiredString( "vm" ) ),
				a.RequiredString( "method" ), a.OptionalJson( "args" ) ) ), UiAct );
	}

	private static void RegisterOperations( AutomationRegistry r, UiCommandContext ui )
	{
		CommandGroup ops = r.Group( "operations", UiAct );

		ops.AddUi( "cancel", "Cancel the running operation",
			"Cancels the PDM operation in progress.",
			static s => s.Boolean( "silent", "Cancel without the confirmation notice", @default: true ),
			( a, _ ) => {
				if( a.Bool( "silent", true )
					&& ui.Services.GetOptional<IOperationReporterEvents>() is { } reporterEvents ) {
					reporterEvents.CancelSilent();
				} else {
					ui.Services.GetOptional<IOperationReporter>()?.Cancel();
				}
				return new { cancelRequested = true };
			} );

		ops.AddUi( "toggle_pause", "Pause / resume",
			"Pauses the running PDM operation, or resumes it if paused.",
			( _, _ ) => {
				if( ui.Services.GetOptional<IOperationReporter>()?.PauseController is { } pauseController ) {
					pauseController.TogglePause();
				} else if( ViewModelAutomation.TryGet( ui.Windows, "StatusDialogViewModel" ) is { } statusVm ) {
					_ = ViewModelAutomation.InvokeCommandAsync( statusVm, "TogglePause", default, wait: false );
				}
				return new { toggled = true };
			} );

		ops.AddUi( "status", "Operation progress",
			"Progress of the current/last PDM operation and the latest log lines.",
			static s => s.Integer( "lines", "Recent log lines", @default: 30, minimum: 0, maximum: 1000 ),
			( a, ctx ) => {
				object state;
				if( ViewModelAutomation.TryGet( ui.Windows, "StatusDialogViewModel" ) is { } statusVm ) {
					state = ViewModelAutomation.ReadScalarValues( statusVm );
				} else {
					OperationLockInfo? lockInfo = ui.Services.Pdm.OperationLock.Current;
					state = new {
						IsInProcess = ui.Services.Pdm.OperationLock.IsLocked,
						ActiveOperation = ui.Services.Pdm.OperationLock.ActiveOperation,
						OperationId = lockInfo?.OperationId,
						CallerId = lockInfo?.CallerId,
						HasActiveCommit = ui.Services.Pdm.Workflow.HasActiveCommit,
					};
				}

				return new {
					state,
					log = ctx.Registry.Events
						.PayloadsSince( Math.Max( 0, ctx.Registry.Events.LastSequence - 5000 ), int.MaxValue, "status.log" )
						.TakeLast( a.Int( "lines", 30 ) )
						.ToList(),
					openDialogs = ui.Dialogs.OpenDialogs
						.Select( AutomationAwareDialogService.DescribeDialog )
						.ToList(),
				};
			}, UiRead );
	}

	private static Task<object?> InvokeVmCommandInScopeAsync(
		UiCommandContext ui, AutomationArgs a, AutomationContext ctx, CancellationToken token,
		string vmKey, string command, JsonElement parameter = default, bool wait = true )
	{
		return RunInUiScopeAsync( ui, a, ctx, token, () =>
			ViewModelAutomation.InvokeCommandAsync( ViewModelAutomation.Get( ui.Windows, vmKey ), command, parameter, wait ) );
	}

	private static async Task<object?> RunInUiScopeAsync(
		UiCommandContext ui, AutomationArgs a, AutomationContext ctx, CancellationToken token, Func<Task<object?>> work )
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
			openDialogs = ui.Dialogs.OpenDialogs
				.Select( AutomationAwareDialogService.DescribeDialog )
				.ToList(),
			log = capture.StatusLog(),
		};
	}
}