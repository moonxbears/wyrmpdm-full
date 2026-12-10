using System.Text.Json;

using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Pdm;
using HackPDM.Core.Primitives;
using HackPDM.Core.Services;
using HackPDM.Presentation.Commands;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.Navigation;
using HackPDM.Presentation.State;
using HackPDM.UI.Contracts;

namespace HackPDM.Adapters.AutomationBridge;

internal static partial class UiAutomationCommands
{
	private const string ProfileBusyMessage = "ProfileManagerViewModel is busy (login or connection test already in progress)";
	private const string SearchResetCommandId = "kernel.cmd.search.reset";
	private static readonly SemaphoreSlim s_sessionGate = new( 1, 1 );

	private static IFileManagerViewController RequireFileManagerController( UiCommandContext ui )
	{
		IFileManagerViewController controller = ui.Services.GetOptional<IFileManagerViewController>()
			?? throw AutomationException.UiUnavailable( "IFileManagerViewController is not registered" );
		if( !controller.IsViewActive ) {
			throw AutomationException.NotFound( "the file manager is not open; call nav.go {page: HackFileManager} (requires login)" );
		}
		return controller;
	}

	private static void RegisterFileManager( AutomationRegistry r, UiCommandContext ui )
	{
		CommandGroup fm = r.Group( "file_manager", UiChange );

		fm.AddUi( "state", "File manager state",
			"What the file manager shows: selected folder, loading flags, counts, selected entries, detail tab, grouping/sort, and entry rows.",
			static s => s.Integer( "rows", "How many entry rows to include", @default: 50, minimum: 0, maximum: 5000 ),
			( a, _ ) => {
				IFileManagerViewController controller = RequireFileManagerController( ui );
				FileManagerViewSnapshot snap = controller.GetSnapshot()
					?? throw AutomationException.NotFound( "the file manager is not open; call nav.go {page: HackFileManager} (requires login)" );
				return new {
					selectedDirectory = snap.SelectedDirectory,
					snap.IsTreeLoaded,
					snap.IsTreeLoading,
					snap.IsListLoaded,
					snap.IsEntriesLoading,
					snap.EntriesLoadingStatus,
					snap.IsEmptyDirectory,
					labels = new[]
					{
						snap.EntriesLabel,
						snap.EntriesLabelLocal,
						snap.EntriesLabelRemote,
						snap.EntriesLabelModified,
					},
					snap.SelectionLabel,
					snap.ShowInactive,
					snap.IsGroupingEnabled,
					snap.GroupField,
					sort = snap.SortField is null ? null : new { Field = snap.SortField, Descending = snap.SortDescending },
					snap.SelectedDetailTab,
					activeWorkspaceTabId = snap.ActiveWorkspaceTabId,
					snap.HasResumableDownload,
					snap.IsOperationBusy,
					snap.ActiveOperationName,
					selectedEntries = snap.SelectedEntries.Select( PdmAutomationCommands.EntryToJson ).ToList(),
					entryCount = snap.Entries.Count,
					entries = snap.Entries.Take( a.Int( "rows", 50 ) ).Select( PdmAutomationCommands.EntryToJson ).ToList(),
					localChanges = snap.LocalChangesCount,
					remoteChanges = snap.RemoteChangesCount,
				};
			}, UiRead );

		fm.Add( "open_folder", "Open a folder in the file manager",
			"Navigates to the file manager and selects a folder (and optionally a file in it).",
			static s => s.Path( "Folder path below the vault root, e.g. 'Projects/Bracket'" )
				.DirectoryId( "hp.directory id (alternative to path)" )
				.String( "file_name", "Also select this file in the folder" )
				.TimeoutMs( 60_000, "Maximum wait for the list", 0, 600_000 ),
			( a, ctx, token ) => OpenFolderAsync( ui, a, ctx, token ),
			UiChange | AutomationHints.RequiresLogin );

		fm.Add( "select_entries", "Select files",
			"Selects rows of the current folder's entry list by entry id and/or file name.",
			static s => s.IntegerArray( "ids", "hp.entry ids" ).StringArray( "names", "File names (case-insensitive)" ),
			( a, ctx, token ) => SelectEntriesAsync( ui, a, ctx, token ) );

		fm.Add( "action", "Run a file manager action",
			"Runs a registered ICommandDispatcher command, slot contribution action, or live HackFileManagerViewModel command on the current folder/selection.",
			static s => s.String( "action", "Command ID (e.g. kernel.cmd.fileManager.refresh) or file manager command name", required: true )
				.Any( "parameter", "Command parameter, if it takes one" )
				.UiDialogs(),
			( a, ctx, token ) => RunInUiScopeAsync( ui, a, ctx, token, () => ExecuteFileManagerActionAsync( ui, a, token ) ),
			UiAct | AutomationHints.RequiresLogin | AutomationHints.OpenWorld );

		fm.AddUi( "refresh", "Refresh the file manager",
			"Reloads the folder tree and the current folder's list from the server.",
			( _, _ ) => {
				IFileManagerViewController controller = RequireFileManagerController( ui );
				controller.RefreshFromServer();
				return new { refreshing = true };
			}, UiChange | AutomationHints.OpenWorld );

		fm.AddUi( "select_tab", "Select workspace tab",
			"Selects a file manager workspace tab by contribution/tab ID (e.g. 'entries' or 'changes').",
			static s => s.String( "tab_id", "Workspace tab ID", required: true ),
			( a, _ ) => {
				IFileManagerViewController controller = RequireFileManagerController( ui );
				string tabId = a.RequiredString( "tab_id" );
				controller.SelectWorkspaceTab( tabId );
				return new { activeWorkspaceTabId = controller.ActiveWorkspaceTabId };
			}, UiChange );
	}

	private static async Task<object?> ExecuteFileManagerActionAsync(
		UiCommandContext ui,
		AutomationArgs a,
		CancellationToken token )
	{
		IFileManagerViewController controller = RequireFileManagerController( ui );
		string actionName = a.RequiredString( "action" );
		JsonElement parameter = a.OptionalJson( "parameter" );

		if( TryResolveCommandId( ui.Services.Commands, actionName ) is { } commandId ) {
			object? commandParam = BuildFileManagerCommandParameter( ui, controller, a, parameter );
			if( !ui.Services.Commands.CanExecute( commandId, commandParam ) ) {
				throw AutomationException.Busy( $"'{commandId}' cannot execute right now (disabled, already running, or nothing selected)" );
			}
			await ui.Services.Commands.ExecuteAsync( commandId, commandParam, token );
			return new { command = commandId, completed = true };
		}

		if( await TryExecuteSlotContributionActionAsync( ui, controller, actionName, token ) ) {
			return new { command = actionName, completed = true };
		}

		return await ViewModelAutomation.InvokeCommandAsync(
			ViewModelAutomation.Get( ui.Windows, "HackFileManagerViewModel" ),
			actionName,
			parameter,
			wait: true );
	}

	private static string? TryResolveCommandId( ICommandDispatcher commands, string actionName )
	{
		if( commands.IsRegistered( actionName ) ) {
			return actionName;
		}

		string normalized = actionName.EndsWith( "Command", StringComparison.OrdinalIgnoreCase )
			? actionName[ ..^"Command".Length ]
			: actionName;
		string fmPrefixed = $"kernel.cmd.fileManager.{normalized}";
		if( commands.IsRegistered( fmPrefixed ) ) {
			return fmPrefixed;
		}

		IReadOnlyList<CommandDescriptor> all = commands.GetAllDescriptors();
		for( int i = 0; i < all.Count; i++ ) {
			CommandDescriptor descriptor = all[ i ];
			int lastDot = descriptor.CommandId.LastIndexOf( '.' );
			string suffix = lastDot >= 0 ? descriptor.CommandId[ ( lastDot + 1 ).. ] : descriptor.CommandId;
			if( string.Equals( suffix, normalized, StringComparison.OrdinalIgnoreCase )
				&& ( descriptor.CommandId.StartsWith( "kernel.cmd.fileManager.", StringComparison.OrdinalIgnoreCase )
					|| descriptor.CommandId.StartsWith( "full.cmd.", StringComparison.OrdinalIgnoreCase )
					|| descriptor.CommandId.StartsWith( "plugin.", StringComparison.OrdinalIgnoreCase ) ) ) {
				return descriptor.CommandId;
			}
		}

		return null;
	}

	private static object? BuildFileManagerCommandParameter(
		UiCommandContext ui,
		IFileManagerViewController controller,
		AutomationArgs a,
		JsonElement parameter )
	{
		if( parameter.ValueKind is not ( JsonValueKind.Undefined or JsonValueKind.Null ) ) {
			return a.Plain( "parameter" );
		}

		FileManagerViewSnapshot? snap = controller.GetSnapshot();
		return new FileManagerSelectionContext(
			SelectedEntries: snap?.SelectedEntries ?? [],
			FileManagerState: ui.Services.GetRequired<FileManagerState>(),
			Dialogs: ui.Services.GetRequired<IDialogService>(),
			Navigation: ui.Services.GetRequired<INavigationService>(),
			Services: ui.Services );
	}

	private static async Task<bool> TryExecuteSlotContributionActionAsync(
		UiCommandContext ui,
		IFileManagerViewController controller,
		string actionName,
		CancellationToken token )
	{
		FileManagerViewSnapshot? snap = controller.GetSnapshot();
		FileManagerSelectionContext selectionCtx = new(
			SelectedEntries: snap?.SelectedEntries ?? [],
			FileManagerState: ui.Services.GetRequired<FileManagerState>(),
			Dialogs: ui.Services.GetRequired<IDialogService>(),
			Navigation: ui.Services.GetRequired<INavigationService>(),
			Services: ui.Services );

		IReadOnlyList<MenuContribution<FileManagerSelectionContext>> entryItems =
			ui.Services.Slots.Get<MenuContribution<FileManagerSelectionContext>>( UiSlotKeys.FileManagerEntryContextMenu );
		for( int i = 0; i < entryItems.Count; i++ ) {
			MenuContribution<FileManagerSelectionContext> item = entryItems[ i ];
			if( !MatchesContributionAction( item.ContributionId, item.Label, actionName ) ) {
				continue;
			}
			if( item.CanExecute is not null && !item.CanExecute( selectionCtx ) ) {
				throw AutomationException.Busy( $"'{item.ContributionId}' cannot execute right now" );
			}
			if( item.ExecuteAsync is not null ) {
				await item.ExecuteAsync( selectionCtx, token );
				return true;
			}
			if( !string.IsNullOrWhiteSpace( item.CommandId ) && ui.Services.Commands.IsRegistered( item.CommandId ) ) {
				await ui.Services.Commands.ExecuteAsync( item.CommandId, selectionCtx, token );
				return true;
			}
		}

		FileManagerToolbarContext toolbarCtx = new(
			FileManagerState: ui.Services.GetRequired<FileManagerState>(),
			Dialogs: ui.Services.GetRequired<IDialogService>(),
			Navigation: ui.Services.GetRequired<INavigationService>(),
			Services: ui.Services,
			LifetimeToken: token );
		IReadOnlyList<MenuContribution<FileManagerToolbarContext>> toolItems =
			ui.Services.Slots.Get<MenuContribution<FileManagerToolbarContext>>( UiSlotKeys.FileManagerToolbarTools );
		for( int i = 0; i < toolItems.Count; i++ ) {
			MenuContribution<FileManagerToolbarContext> item = toolItems[ i ];
			if( !MatchesContributionAction( item.ContributionId, item.Label, actionName ) ) {
				continue;
			}
			if( item.CanExecute is not null && !item.CanExecute( toolbarCtx ) ) {
				throw AutomationException.Busy( $"'{item.ContributionId}' cannot execute right now" );
			}
			if( item.ExecuteAsync is not null ) {
				await item.ExecuteAsync( toolbarCtx, token );
				return true;
			}
			if( !string.IsNullOrWhiteSpace( item.CommandId ) && ui.Services.Commands.IsRegistered( item.CommandId ) ) {
				await ui.Services.Commands.ExecuteAsync( item.CommandId, toolbarCtx, token );
				return true;
			}
		}

		return false;
	}

	private static bool MatchesContributionAction( string contributionId, string label, string actionName )
	{
		if( string.Equals( contributionId, actionName, StringComparison.OrdinalIgnoreCase )
			|| string.Equals( label, actionName, StringComparison.OrdinalIgnoreCase ) ) {
			return true;
		}
		int lastDot = contributionId.LastIndexOf( '.' );
		return lastDot >= 0 && string.Equals( contributionId[ ( lastDot + 1 ).. ], actionName, StringComparison.OrdinalIgnoreCase );
	}

	private static async Task<object?> OpenFolderAsync( UiCommandContext ui, AutomationArgs a, AutomationContext _, CancellationToken token )
	{
		TimeSpan timeout = a.TimeSpanMs( "timeout_ms", 60_000 );
		long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
		TimeSpan Remaining()
		{
			return TimeSpan.FromMilliseconds( Math.Max( 0, deadline - Environment.TickCount64 ) );
		}

		IReadOnlyList<string> segments = a.Int( "directory_id" ) is int dirId
			? await SegmentsOfDirectoryAsync( ui, dirId, token )
			: a.PathSegments();
		string? fileName = a.String( "file_name" );
		string expectedTreePath = PwaPaths.ToServerName( segments );

		IFileManagerViewController fm = ui.Services.GetRequired<IFileManagerViewController>();
		NavPageContribution fmContrib = ResolveNavPage( ui, NavPageId.FileManager.Value );
		await EnsurePageAsync( ui, NavPageId.FileManager, fmContrib.PageType, token );
		await WaitFileManagerOrThrowAsync(
			ui,
			() => fm.IsTreeReady && fm.GetSnapshot() is { IsTreeLoading: false },
			Remaining(),
			$"timed out waiting for file manager tree to load ({timeout.TotalMilliseconds:0} ms)",
			token );

		Task located = await UiThread.RunAsync( () =>
		{
			using IDisposable _ = AutomationAwareDialogService.BeginScope( AutomationDialogMode.AutoOk );
			return fm.LocateAsync( segments, fileName, notifyOnFailure: false, token );
		}, token );
		await located.WaitAsync( Remaining(), token );

		await WaitFileManagerOrThrowAsync(
			ui,
			() => fm.IsEntriesReady && fm.GetSnapshot() is { IsEntriesLoading: false },
			Remaining(),
			$"timed out waiting for folder '{expectedTreePath}' entries to load ({timeout.TotalMilliseconds:0} ms)",
			token );

		return await UiThread.RunAsync( async () => {
			using IDisposable _ = AutomationAwareDialogService.BeginScope( AutomationDialogMode.AutoOk );
			FileManagerViewSnapshot snap = fm.GetSnapshot()
				?? throw AutomationException.NotFound( "the file manager is not open; call nav.go {page: HackFileManager} (requires login)" );
			DirectoryRef? dir = snap.SelectedDirectory;
			if( dir is null || !PwaPaths.SameTreePath( dir.TreePath, expectedTreePath ) ) {
				throw AutomationException.NotFound(
					$"folder '{string.Join( '/', segments )}' was not found (selected: '{dir?.TreePath ?? "<none>"}')" );
			}

			if( fileName is { Length: > 0 }
				&& !snap.SelectedEntries.Any( e => string.Equals( e.Name, fileName, StringComparison.OrdinalIgnoreCase ) ) ) {
				EntryRow match = snap.Entries
					.FirstOrDefault( e => string.Equals( e.Name, fileName, StringComparison.OrdinalIgnoreCase ) )
					?? throw AutomationException.NotFound( $"file '{fileName}' was not found in '{dir.TreePath}'" );
				await fm.SelectEntriesAsync( [ match ], token );
				snap = fm.GetSnapshot() ?? snap;
			}
			return ( object )new {
				loaded = true,
				selectedDirectory = dir,
				entryCount = snap.Entries.Count,
				selectedEntries = snap.SelectedEntries.Select( PdmAutomationCommands.EntryToJson ).ToList(),
			};
		}, token );
	}

	private static async Task<object?> SelectEntriesAsync( UiCommandContext ui, AutomationArgs a, AutomationContext _, CancellationToken token )
	{
		IReadOnlyList<int> ids = a.IntList( "ids" );
		HashSet<string> names = new( a.StringList( "names" ), StringComparer.OrdinalIgnoreCase );
		IFileManagerViewController fm = RequireFileManagerController( ui );

		await UiThread.WaitUntilAsync(
			() => fm.IsViewActive && fm.IsEntriesReady && fm.GetSnapshot() is { IsEntriesLoading: false },
			TimeSpan.FromSeconds( 10 ),
			token,
			pollMs: 25 );

		return await UiThread.RunAsync( async () => {
			FileManagerViewSnapshot snap = fm.GetSnapshot()
				?? throw AutomationException.NotFound( "the file manager is not open; call nav.go {page: HackFileManager} (requires login)" );
			List<EntryRow> rows =
			[
				.. snap.Entries.Where(
					e => ( e.Id is int id && ids.Contains( id ) ) || ( e.Name is { } n && names.Contains( n ) ) )
			];
			List<string> missing =
			[
				.. names.Where( n => !rows.Any( e => string.Equals( e.Name, n, StringComparison.OrdinalIgnoreCase ) ) ),
				.. ids.Where( i => !rows.Any( e => e.Id == i ) ).Select( static i => $"#{i}" ),
			];
			await fm.SelectEntriesAsync( rows, token );
			return ( object )new { selected = rows.Select( PdmAutomationCommands.EntryToJson ).ToList(), missing };
		}, token );
	}

	private static async Task WaitFileManagerOrThrowAsync(
		UiCommandContext ui,
		Func<bool> predicate,
		TimeSpan timeout,
		string timeoutMessage,
		CancellationToken token )
	{
		IUiShellHost? shell = ui.Services.GetOptional<IUiShellHost>();
		IFileManagerViewController fm = ui.Services.GetRequired<IFileManagerViewController>();
		bool met = await UiThread.WaitUntilAsync( () =>
		{
			if( shell?.CurrentPageType is { } currentType
				&& string.Equals( currentType.Name, "NotLoggedInView", StringComparison.Ordinal ) ) {
				throw AutomationException.NotLoggedIn( "not signed in to Odoo; call session.login first" );
			}
			return fm.IsViewActive && predicate();
		}, timeout, token );
		if( !met ) {
			throw new TimeoutException( timeoutMessage );
		}
	}

	private static async Task<IReadOnlyList<string>> SegmentsOfDirectoryAsync( UiCommandContext ui, int directoryId, CancellationToken token )
	{
		PdmResult<IReadOnlyList<DirectorySummaryDto>> dirs = await ui.Services.Pdm.Reads.FindDirectoriesAsync(
			new FindDirectoriesQuery( Ids: [ directoryId ] ), token );
		string? complete = dirs.IsSuccess && dirs.Value is [ DirectorySummaryDto dir, .. ]
			? dir.CompleteName
			: null;
		return complete is not null
			? PwaPaths.SegmentsBelowRoot( complete )
			: throw AutomationException.NotFound( $"hp.directory {directoryId} not found{( dirs.IsSuccess ? string.Empty : $": {dirs.Error?.Message}" )}" );
	}

	private static void RegisterSession( AutomationRegistry r, UiCommandContext ui )
	{
		CommandGroup session = r.Group( "session", AutomationHints.RequiresUi );

		session.Add( "login", "Sign in to Odoo",
			"Signs in like the Profile Manager's 'Odoo Login' button.",
			static s => s.Strings( ("address", "Server host name or IP"), ("port", "Server port") )
				.Boolean( "https", "Use HTTPS" )
				.Strings(
					("database", "Odoo database"),
					("user", "Odoo login"),
					("password", "Odoo password or API key"),
					("vault_path", "Absolute local working folder") )
				.TimeoutMs( 120_000, "Maximum wait", 1000, 600_000 )
				.UiDialogs( withEnum: false ),
			( a, ctx, token ) => RunWithSessionGateAsync( ui, "Sign In", token, () => LoginSessionAsync( ui, a, ctx, token ) ),
			AutomationHints.RequiresUi | AutomationHints.OpenWorld );

		session.Add( "logout", "Sign out",
			"Signs out of the Odoo session (Profile Manager's Sign out).",
			( a, ctx, token ) => RunWithSessionGateAsync( ui, "Sign Out", token, async () => {
				await EnsureProfileManagerIdleAsync( ui, navigate: true, "ProfileManagerViewModel is busy", token );
				object? outcome = await InvokeVmCommandInScopeAsync( ui, a, ctx, token, "ProfileManagerViewModel", "Logout" );
				bool loggedIn = ui.Services.Pdm.Session.Current.IsAuthenticated;
				ctx.Emit( "session.changed", new { loggedIn } );
				return ( object )new { loggedIn, outcome };
			} ), UiChange );

		session.Add( "apply_profile", "Load a connection profile",
			"Applies a saved HackPDM profile JSON file.",
			static s => s.Path( "Absolute path of the profile .json", required: true ),
			( a, _, token ) => RunWithSessionGateAsync(
				ui, "Load Profile", token, () => ApplyProfileAsync( ui, a.RequiredString( "path" ), token ) ) );
	}

	private static async Task<object?> LoginSessionAsync( UiCommandContext ui, AutomationArgs a, AutomationContext ctx, CancellationToken token )
	{
		IEditionServiceProvider sp = ui.Services;
		await EnsureProfileManagerIdleAsync( ui, navigate: true, ProfileBusyMessage, token );
		using( sp.Pdm.OperationLock.AcquireOrThrow( "Sign In" ) ) {
			bool vaultChanged = await ApplyLoginOverridesAsync( sp, a, token );
			await ResetSessionUiStateAsync( sp, clearSearch: false, token );
			if( vaultChanged ) {
				await OnVaultPathChangedAsync( sp );
			}
		}

		TimeSpan timeout = a.TimeSpanMs( "timeout_ms", 120_000 );
		object? outcome = await InvokeVmCommandInScopeAsync(
			ui, a, ctx, token, "ProfileManagerViewModel", "Login" ).WaitAsync( timeout, token );

		bool loggedIn = sp.Pdm.Session.Current.IsAuthenticated;
		if( loggedIn && sp.GetOptional<IFileManagerViewController>() is { } fm ) {
			await UiThread.WaitUntilAsync(
				() => fm.IsViewActive && fm.IsTreeReady && fm.IsEntriesReady && fm.GetSnapshot() is { IsEntriesLoading: false },
				TimeSpan.FromSeconds( 15 ),
				token,
				pollMs: 25 );
		}
		ctx.Emit( "session.changed", new { loggedIn } );
		LoginSession? loginSession = sp.GetOptional<LoginSession>();
		string? loginError = loggedIn
			? null
			: loginSession?.LastErrors.LastOrDefault( static m => m.Status == StatusMessage.ERROR )?.Message;
		return new {
			loggedIn,
			loginError,
			versionMismatch = sp.Pdm.Session.Current.VersionMismatchMessage,
			messages = ( loginSession?.LastErrors ?? [] ).TakeLast( 15 )
				.Select( static m => new { status = m.Status.ToString(), m.Category, m.Message } )
				.ToList(),
			outcome,
		};
	}

	private static async Task<bool> ApplyLoginOverridesAsync( IEditionServiceProvider sp, AutomationArgs a, CancellationToken token )
	{
		string? address = a.String( "address" );
		string? port = a.String( "port" );
		bool? useHttps = a.Bool( "https" );
		string? database = a.String( "database" );
		string? user = a.String( "user" );
		string? password = a.String( "password" );
		string? vault = a.NonEmpty( "vault_path" );

		bool hasOverrides = address is not null
			|| port is not null
			|| useHttps is not null
			|| database is not null
			|| user is not null
			|| password is not null
			|| vault is not null;

		if( !hasOverrides ) {
			if( sp.Pdm.Session.Current.IsAuthenticated ) {
				_ = await sp.Pdm.Workflow.SignOutAsync( token ).ConfigureAwait( false );
			}
			return false;
		}

		string previousVault = sp.Pdm.Session.Current.VaultRootPath;
		if( vault is not null ) {
			Directory.CreateDirectory( vault );
		}

		SavedProfileData existing = ProfileStore.Current( includePassword: true );
		SavedProfileData overrides = new()
		{
			OdooAddress = address,
			OdooPort = port,
			OdooUseHttps = useHttps,
			OdooDb = database,
			Username = user ?? existing.Username,
			Password = password ?? existing.Password,
			PWAPathAbsolute = vault,
		};
		await ProfileStore.ApplyAsync( overrides, token ).ConfigureAwait( false );
		return vault is not null && !string.Equals( previousVault, sp.Pdm.Session.Current.VaultRootPath, PwaPaths.PathComparison );
	}

	private static async Task<object?> ApplyProfileAsync( UiCommandContext ui, string path, CancellationToken token )
	{
		if( !File.Exists( path ) ) {
			throw AutomationException.NotFound( $"profile file '{path}' does not exist" );
		}
		SavedProfileData profile;
		try {
			profile = await ProfileStore.ReadAsync( path ).WaitAsync( token )
				?? throw AutomationException.Invalid( "the file is not a HackPDM profile" );
		} catch( Exception ex ) when( ex is FileNotFoundException or DirectoryNotFoundException ) {
			throw AutomationException.NotFound( ex.Message );
		} catch( JsonException ex ) {
			throw AutomationException.Invalid( $"invalid profile JSON: {ex.Message}" );
		} catch( Exception ex ) when( ex is IOException or UnauthorizedAccessException ) {
			throw AutomationException.Invalid( $"unable to read profile '{path}': {ex.Message}" );
		}

		IEditionServiceProvider sp = ui.Services;
		await EnsureProfileManagerIdleAsync( ui, navigate: false, ProfileBusyMessage, token );
		using( sp.Pdm.OperationLock.AcquireOrThrow( "Load Profile" ) ) {
			await ProfileStore.ApplyAsync( profile, token );
			await ResetSessionUiStateAsync( sp, clearSearch: true, token );
			await OnVaultPathChangedAsync( sp );
		}

		PdmSessionSnapshot snap = sp.Pdm.Session.Current;
		SavedProfileData current = ProfileStore.Current( includePassword: true );
		return new {
			applied = true,
			OdooUrl = snap.OdooUrl,
			OdooDb = snap.Database,
			OdooUser = snap.Username,
			vault = snap.VaultRootPath,
			hasPassword = !string.IsNullOrEmpty( current.Password ),
		};
	}

	private static Task OnVaultPathChangedAsync( IEditionServiceProvider sp )
	{
		sp.GetRequired<FileManagerState>().Reset();
		string vault = sp.Pdm.Session.Current.VaultRootPath;
		return Task.Run( () => sp.Pdm.LocalFiles.Watch( vault ) );
	}

	private static async Task<object?> RunWithSessionGateAsync(
		UiCommandContext ui, string operationName, CancellationToken token, Func<Task<object?>> action )
	{
		IEditionServiceProvider sp = ui.Services;
		sp.Pdm.OperationLock.ThrowIfLockedByOther( operationName );
		await s_sessionGate.WaitAsync( token );
		try {
			sp.Pdm.OperationLock.ThrowIfLockedByOther( operationName );
			return await action();
		} finally {
			s_sessionGate.Release();
		}
	}

	private static async Task EnsureProfileManagerIdleAsync( UiCommandContext ui, bool navigate, string busyMessage, CancellationToken token )
	{
		IUiShellHost? shell = ui.Services.GetOptional<IUiShellHost>();
		if( navigate ) {
			NavPageContribution pmContrib = ResolveNavPage( ui, NavPageId.ProfileManager.Value );
			await EnsurePageAsync( ui, NavPageId.ProfileManager, pmContrib.PageType, token );
			if( !await UiThread.WaitUntilAsync(
				() => shell?.CurrentPageType == pmContrib.PageType, TimeSpan.FromSeconds( 10 ), token ) ) {
				throw AutomationException.Timeout( "ProfileManagerView did not become active within 10 s" );
			}
		}
		if( !await UiThread.WaitUntilAsync(
			() => {
				if( shell?.CurrentPageType is { } currentType
					&& !string.Equals( currentType.Name, "ProfileManagerView", StringComparison.Ordinal ) ) {
					return true;
				}
				return ViewModelAutomation.TryGet( ui.Windows, "ProfileManagerViewModel" ) is not { } vm
					|| !ViewModelAutomation.ReadBoolProperty( vm, "IsBusy" );
			},
			TimeSpan.FromSeconds( 10 ), token ) ) {
			throw AutomationException.Busy( busyMessage );
		}
	}

	private static Task ResetSessionUiStateAsync( IEditionServiceProvider sp, bool clearSearch, CancellationToken token )
	{
		return UiThread.RunAsync( async () => {
			if( sp.GetOptional<LoginSession>() is { } session ) {
				session.IsLoggedIn = false;
				session.VersionMismatchMessage = null;
			}
			if( clearSearch && sp.Commands.IsRegistered( SearchResetCommandId ) ) {
				await sp.Commands.ExecuteAsync( SearchResetCommandId, sp, token );
			}
		}, token );
	}
}