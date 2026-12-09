using System.Collections;
using System.Reflection;
using System.Text.Json;

using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Odoo;
using HackPDM.Core.Pdm;
using HackPDM.Core.Primitives;
using HackPDM.Core.Services;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.Navigation;
using HackPDM.Presentation.State;

using Microsoft.UI.Xaml.Controls;

namespace HackPDM.Adapters.AutomationBridge;

internal static partial class UiAutomationCommands
{
	private const string ProfileBusyMessage = "ProfileManagerViewModel is busy (login or connection test already in progress)";
	private static readonly SemaphoreSlim SessionGate = new( 1, 1 );

	private static object? GetVmProp( object vm, string name )
		=> vm.GetType().GetProperty( name, BindingFlags.Instance | BindingFlags.Public )?.GetValue( vm );

	private static void SetVmProp( object vm, string name, object? value )
		=> vm.GetType().GetProperty( name, BindingFlags.Instance | BindingFlags.Public )?.SetValue( vm, value );

	private static bool GetVmBool( object vm, string name ) => GetVmProp( vm, name ) is true;

	private static object RequireFileManagerView()
	{
		object? content = FindNavFrame()?.Content;
		if( content is not null && string.Equals( content.GetType().Name, "HackFileManagerView", StringComparison.Ordinal ) )
			return content;
		throw AutomationException.NotFound( "the file manager is not open; call nav.go {page: HackFileManager} (requires login)" );
	}

	private static object RequireFileManagerVm( out object view )
	{
		view = RequireFileManagerView();
		return GetVmProp( view, "ViewModel" )
			?? throw AutomationException.UiUnavailable( "HackFileManagerView.ViewModel is null" );
	}

	private static bool IsEntriesReady( object view )
	{
		if( GetVmProp( view, "TreeSelectionTask" ) is Task { IsCompleted: false } )
			return false;
		if( GetVmProp( view, "ViewModel" ) is not { } vm )
			return false;
		return GetVmBool( vm, "IsListLoaded" ) && !GetVmBool( vm, "IsEntriesLoading" );
	}

	private static List<object> EntriesToJson( object? enumerable )
		=> enumerable is IEnumerable items
			? items.OfType<EntryRow>().Select( PdmAutomationCommands.EntryToJson ).ToList()
			: [];

	private static string[] GetFileManagerActionNames()
	{
		Type? fmVmType = AppDomain.CurrentDomain.GetAssemblies()
			.Select( a => a.GetType( "HackPDM.FileManager.HackFileManagerViewModel", throwOnError: false ) )
			.FirstOrDefault( static t => t is not null );
		return fmVmType is null
			? []
			: ViewModelAutomation.CommandProperties( fmVmType )
				.Select( static p => p.Name.EndsWith( "Command", StringComparison.Ordinal ) ? p.Name[ ..^"Command".Length ] : p.Name )
				.ToArray();
	}

	private static void RegisterFileManager( AutomationRegistry r )
	{
		CommandGroup fm = r.Group( "file_manager", UiChange );

		fm.AddUi( "state", "File manager state",
			"What the file manager shows: selected folder, loading flags, counts, selected entries, detail tab, grouping/sort, and entry rows.",
			static s => s.Integer( "rows", "How many entry rows to include", @default: 50, minimum: 0, maximum: 5000 ),
			static ( a, _ ) =>
			{
				object vm = RequireFileManagerVm( out object _ );
				object? sort = GetVmProp( vm, "EntrySort" );
				IReadOnlyList<EntryRow> entries = ( GetVmProp( vm, "Entries" ) as IEnumerable )?.OfType<EntryRow>().ToList() ?? [];
				return new
				{
					selectedDirectory = GetVmProp( vm, "SelectedDirectory" ),
					IsTreeLoaded = GetVmBool( vm, "IsTreeLoaded" ),
					IsTreeLoading = GetVmBool( vm, "IsTreeLoading" ),
					IsListLoaded = GetVmBool( vm, "IsListLoaded" ),
					IsEntriesLoading = GetVmBool( vm, "IsEntriesLoading" ),
					EntriesLoadingStatus = GetVmProp( vm, "EntriesLoadingStatus" ) as string,
					IsEmptyDirectory = GetVmBool( vm, "IsEmptyDirectory" ),
					labels = new[]
					{
						GetVmProp( vm, "EntriesLabel" ) as string,
						GetVmProp( vm, "EntriesLabelLocal" ) as string,
						GetVmProp( vm, "EntriesLabelRemote" ) as string,
						GetVmProp( vm, "EntriesLabelModified" ) as string,
					},
					SelectionLabel = GetVmProp( vm, "SelectionLabel" ) as string,
					ShowInactive = GetVmBool( vm, "ShowInactive" ),
					IsGroupingEnabled = GetVmBool( vm, "IsGroupingEnabled" ),
					GroupField = GetVmProp( vm, "GroupField" ) as string,
					sort = sort is null ? null : new { Field = GetVmProp( sort, "Field" ), Descending = GetVmBool( sort, "Descending" ) },
					SelectedDetailTab = GetVmProp( vm, "SelectedDetailTab" ),
					HasResumableDownload = GetVmBool( vm, "HasResumableDownload" ),
					IsOperationBusy = GetVmBool( vm, "IsOperationBusy" ),
					ActiveOperationName = GetVmProp( vm, "ActiveOperationName" ) as string,
					selectedEntries = EntriesToJson( GetVmProp( vm, "SelectedEntries" ) ),
					entryCount = entries.Count,
					entries = entries.Take( a.Int( "rows", 50 ) ).Select( PdmAutomationCommands.EntryToJson ).ToList(),
					localChanges = GetVmProp( vm, "LocalChangesCount" ),
					remoteChanges = GetVmProp( vm, "RemoteChangesCount" ),
				};
			}, UiRead );

		fm.Add( "open_folder", "Open a folder in the file manager",
			"Navigates to the file manager and selects a folder (and optionally a file in it).",
			static s => s.Path( "Folder path below the vault root, e.g. 'Projects/Bracket'" )
				.DirectoryId( "hp.directory id (alternative to path)" )
				.String( "file_name", "Also select this file in the folder" )
				.TimeoutMs( 60_000, "Maximum wait for the list", 0, 600_000 ),
			OpenFolderAsync, UiChange | AutomationHints.RequiresLogin );

		fm.Add( "select_entries", "Select files",
			"Selects rows of the current folder's entry list by entry id and/or file name.",
			static s => s.IntegerArray( "ids", "hp.entry ids" ).StringArray( "names", "File names (case-insensitive)" ),
			SelectEntriesAsync );

		fm.Add( "action", "Run a file manager action",
			"Runs one of the file manager's commands on the current folder/selection.",
			static s =>
			{
				string[] actions = GetFileManagerActionNames();
				s.String( "action", "Command name", required: true, @enum: actions.Length > 0 ? actions : null )
					.Any( "parameter", "Command parameter, if it takes one" )
					.UiDialogs();
			},
			( a, ctx, token ) => RunInUiScopeAsync( a, ctx, token, () =>
			{
				RequireFileManagerView();
				return ViewModelAutomation.InvokeCommandAsync(
					ViewModelAutomation.Get( "HackFileManagerViewModel" ),
					a.RequiredString( "action" ), a.OptionalJson( "parameter" ), wait: true );
			} ), UiAct | AutomationHints.RequiresLogin | AutomationHints.OpenWorld );

		fm.AddUi( "refresh", "Refresh the file manager",
			"Reloads the folder tree and the current folder's list from the server.",
			static ( _, _ ) =>
			{
				object vm = RequireFileManagerVm( out object _ );
				vm.GetType().GetMethod( "RefreshFromServer", BindingFlags.Instance | BindingFlags.Public )?.Invoke( vm, null );
				return new { refreshing = true };
			}, UiChange | AutomationHints.OpenWorld );
	}

	private static async Task<object?> OpenFolderAsync( AutomationArgs a, AutomationContext _, CancellationToken token )
	{
		TimeSpan timeout = a.TimeSpanMs( "timeout_ms", 60_000 );
		long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
		TimeSpan Remaining() => TimeSpan.FromMilliseconds( Math.Max( 0, deadline - Environment.TickCount64 ) );

		IReadOnlyList<string> segments = a.Int( "directory_id" ) is int dirId
			? await SegmentsOfDirectoryAsync( dirId, token )
			: a.PathSegments();
		string? fileName = a.String( "file_name" );
		string expectedTreePath = PwaPaths.ToServerName( segments );

		NavPageContribution fmContrib = ResolveNavPage( NavPageId.FileManager.Value );
		await EnsurePageAsync( NavPageId.FileManager, fmContrib.PageType, token );
		await WaitFileManagerOrThrowAsync(
			static v => GetVmProp( v, "ViewModel" ) is { } vm && GetVmBool( vm, "IsTreeLoaded" ) && !GetVmBool( vm, "IsTreeLoading" ),
			Remaining(),
			$"timed out waiting for file manager tree to load ({timeout.TotalMilliseconds:0} ms)", token );

		Task located = await UiThread.RunAsync( () =>
		{
			using IDisposable _ = AutomationAwareDialogService.BeginScope( AutomationDialogMode.AutoOk );
			IEditionServiceProvider sp = RequireServices();
			Task t = sp.GetRequired<FileManagerState>().RequestLocateAsync( segments, fileName, notifyOnFailure: false );
			sp.GetRequired<INavigationService>().NavigateTo( NavPageId.FileManager );
			return t;
		}, token );
		await located.WaitAsync( Remaining(), token );

		await WaitFileManagerOrThrowAsync(
			IsEntriesReady, Remaining(),
			$"timed out waiting for folder '{expectedTreePath}' entries to load ({timeout.TotalMilliseconds:0} ms)", token );

		return await UiThread.RunAsync( async () =>
		{
			using IDisposable _ = AutomationAwareDialogService.BeginScope( AutomationDialogMode.AutoOk );
			object vm = RequireFileManagerVm( out object view );
			DirectoryRef? dir = GetVmProp( vm, "SelectedDirectory" ) as DirectoryRef;
			if( dir is null || !PwaPaths.SameTreePath( dir.TreePath, expectedTreePath ) )
			{
				throw AutomationException.NotFound(
					$"folder '{string.Join( '/', segments )}' was not found (selected: '{dir?.TreePath ?? "<none>"}')" );
			}

			IReadOnlyList<EntryRow> selected = ( GetVmProp( vm, "SelectedEntries" ) as IEnumerable )?.OfType<EntryRow>().ToList() ?? [];
			IReadOnlyList<EntryRow> entries = ( GetVmProp( vm, "Entries" ) as IEnumerable )?.OfType<EntryRow>().ToList() ?? [];
			if( fileName is { Length: > 0 }
				&& !selected.Any( e => string.Equals( e.Name, fileName, StringComparison.OrdinalIgnoreCase ) ) )
			{
				EntryRow match = entries
					.FirstOrDefault( e => string.Equals( e.Name, fileName, StringComparison.OrdinalIgnoreCase ) )
					?? throw AutomationException.NotFound( $"file '{fileName}' was not found in '{dir.TreePath}'" );
				await SelectViewEntriesAsync( view, vm, [ match ] );
			}
			return (object)new
			{
				loaded = true,
				selectedDirectory = dir,
				entryCount = entries.Count,
				selectedEntries = EntriesToJson( GetVmProp( vm, "SelectedEntries" ) ),
			};
		}, token );
	}

	private static async Task<object?> SelectEntriesAsync( AutomationArgs a, AutomationContext _, CancellationToken token )
	{
		IReadOnlyList<int> ids = a.IntList( "ids" );
		HashSet<string> names = new( a.StringList( "names" ), StringComparer.OrdinalIgnoreCase );
		Task? pendingSelection = await UiThread.RunAsync(
			() => GetVmProp( RequireFileManagerView(), "TreeSelectionTask" ) as Task, token );
		if( pendingSelection is { IsCompleted: false } )
			await pendingSelection.WaitAsync( TimeSpan.FromSeconds( 10 ), token );
		await UiThread.WaitUntilAsync(
			() => IsEntriesReady( RequireFileManagerView() ), TimeSpan.FromSeconds( 10 ), token, pollMs: 25 );

		return await UiThread.RunAsync( async () =>
		{
			object vm = RequireFileManagerVm( out object view );
			IReadOnlyList<EntryRow> entries = ( GetVmProp( vm, "Entries" ) as IEnumerable )?.OfType<EntryRow>().ToList() ?? [];
			List<EntryRow> rows =
			[
				.. entries.Where(
					e => ( e.Id is int id && ids.Contains( id ) ) || ( e.Name is { } n && names.Contains( n ) ) )
			];
			List<string> missing =
			[
				.. names.Where( n => !rows.Any( e => string.Equals( e.Name, n, StringComparison.OrdinalIgnoreCase ) ) ),
				.. ids.Where( i => !rows.Any( e => e.Id == i ) ).Select( static i => $"#{i}" ),
			];
			await SelectViewEntriesAsync( view, vm, rows );
			return (object)new { selected = rows.Select( PdmAutomationCommands.EntryToJson ).ToList(), missing };
		}, token );
	}

	private static async Task SelectViewEntriesAsync( object view, object vm, List<EntryRow> rows )
	{
		MethodInfo? selectAsync = view.GetType().GetMethod(
			"SelectEntriesAsync",
			BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic );
		if( selectAsync is not null && selectAsync.Invoke( view, [ (IReadOnlyList<EntryRow>)rows ] ) is Task task )
		{
			await task;
			return;
		}
		MethodInfo? selectTest = view.GetType().GetMethod(
			"SelectEntriesForTest",
			BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic );
		if( selectTest is not null )
		{
			selectTest.Invoke( view, [ rows.ToArray() ] );
			return;
		}
		SetVmProp( vm, "SelectedEntries", (IReadOnlyList<EntryRow>)rows );
		if( vm.GetType().GetMethod( "ShowEntryDetailsAsync", BindingFlags.Instance | BindingFlags.Public ) is { } detailsMethod
			&& detailsMethod.Invoke( vm, [ rows.Count == 1 ? rows[ 0 ] : null ] ) is Task detailsTask )
		{
			await detailsTask;
		}
	}

	private static async Task WaitFileManagerOrThrowAsync(
		Func<object, bool> predicate, TimeSpan timeout, string timeoutMessage, CancellationToken token )
	{
		bool met = await UiThread.WaitUntilAsync( () =>
		{
			object? content = FindNavFrame()?.Content;
			if( content is not null && string.Equals( content.GetType().Name, "NotLoggedInView", StringComparison.Ordinal ) )
				throw AutomationException.NotLoggedIn( "not signed in to Odoo; call session.login first" );
			return content is not null
				&& string.Equals( content.GetType().Name, "HackFileManagerView", StringComparison.Ordinal )
				&& predicate( content );
		}, timeout, token );
		if( !met )
			throw new TimeoutException( timeoutMessage );
	}

	private static async Task<IReadOnlyList<string>> SegmentsOfDirectoryAsync( int directoryId, CancellationToken token )
	{
		PdmResult<IReadOnlyList<DirectorySummaryDto>> dirs = await RequireServices().Pdm.Reads.FindDirectoriesAsync(
			new FindDirectoriesQuery( Ids: [ directoryId ] ), token );
		string? complete = dirs.IsSuccess && dirs.Value is [ DirectorySummaryDto dir, .. ]
			? dir.CompleteName
			: null;
		return complete is not null
			? PwaPaths.SegmentsBelowRoot( complete )
			: throw AutomationException.NotFound( $"hp.directory {directoryId} not found{( dirs.IsSuccess ? "" : $": {dirs.Error?.Message}" )}" );
	}

	private static void RegisterSession( AutomationRegistry r )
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
			static ( a, ctx, token ) => RunWithSessionGateAsync( "Sign In", token, () => LoginSessionAsync( a, ctx, token ) ),
			AutomationHints.RequiresUi | AutomationHints.OpenWorld );

		session.Add( "logout", "Sign out",
			"Signs out of the Odoo session (Profile Manager's Sign out).",
			static ( a, ctx, token ) => RunWithSessionGateAsync( "Sign Out", token, async () =>
			{
				await EnsureProfileManagerIdleAsync( navigate: true, "ProfileManagerViewModel is busy", token );
				object? outcome = await InvokeVmCommandInScopeAsync( a, ctx, token, "ProfileManagerViewModel", "Logout" );
				bool loggedIn = RequireServices().Pdm.Session.Current.IsAuthenticated;
				ctx.Emit( "session.changed", new { loggedIn } );
				return (object)new { loggedIn, outcome };
			} ), UiChange );

		session.Add( "apply_profile", "Load a connection profile",
			"Applies a saved HackPDM profile JSON file.",
			static s => s.Path( "Absolute path of the profile .json", required: true ),
			static ( a, _, token ) => RunWithSessionGateAsync(
				"Load Profile", token, () => ApplyProfileAsync( a.RequiredString( "path" ), token ) ) );
	}

	private static async Task<object?> LoginSessionAsync( AutomationArgs a, AutomationContext ctx, CancellationToken token )
	{
		IEditionServiceProvider sp = RequireServices();
		await EnsureProfileManagerIdleAsync( navigate: true, ProfileBusyMessage, token );
		using( sp.Pdm.OperationLock.AcquireOrThrow( "Sign In" ) )
		{
			bool vaultChanged = await Task.Run( () => ApplyLoginOverrides( a ), token );
			await ResetSessionUiStateAsync( sp, clearSearch: false, token );
			if( vaultChanged )
				await OnVaultPathChangedAsync( sp );
		}

		TimeSpan timeout = a.TimeSpanMs( "timeout_ms", 120_000 );
		object? outcome = await InvokeVmCommandInScopeAsync(
			a, ctx, token, "ProfileManagerViewModel", "Login" ).WaitAsync( timeout, token );

		bool loggedIn = sp.Pdm.Session.Current.IsAuthenticated;
		if( loggedIn )
		{
			await UiThread.WaitUntilAsync(
				() => FindNavFrame()?.Content is Microsoft.UI.Xaml.FrameworkElement fm
					&& string.Equals( fm.GetType().Name, "HackFileManagerView", StringComparison.Ordinal )
					&& fm.IsLoaded
					&& IsEntriesReady( fm )
					&& GetVmProp( fm, "ViewModel" ) is { } vm
					&& GetVmBool( vm, "IsTreeLoaded" ),
				TimeSpan.FromSeconds( 15 ), token, pollMs: 25 );
		}
		ctx.Emit( "session.changed", new { loggedIn } );
		LoginSession? loginSession = sp.GetOptional<LoginSession>();
		return new
		{
			loggedIn,
			loginError = OdooDefaults.Instance.LoginError,
			versionMismatch = sp.Pdm.Session.Current.VersionMismatchMessage,
			messages = ( loginSession?.LastErrors ?? [] ).TakeLast( 15 )
				.Select( static m => new { status = m.Status.ToString(), m.Category, m.Message } )
				.ToList(),
			outcome,
		};
	}

	private static bool ApplyLoginOverrides( AutomationArgs a )
	{
		OdooDefaults odoo = OdooDefaults.Instance;
		void Set( string key, Action<string> assign )
		{
			if( a.String( key ) is { } val )
				assign( val );
		}

		Set( "address", v => odoo.OdooAddress = v );
		Set( "port", v => odoo.OdooPort = v );
		if( a.Bool( "https" ) is bool useHttps )
			odoo.OdooUseHttps = useHttps;
		Set( "database", v => odoo.OdooDb = v );
		Set( "user", v => odoo.OdooUser = v );
		Set( "password", v => odoo.OdooPass = v );
		if( a.Has( "address" ) || a.Has( "port" ) || a.Has( "https" ) )
		{
			odoo.OdooUrl = OdooEndpoint.BuildUrl(
				odoo.OdooAddress?.Trim() ?? "", odoo.OdooPort?.Trim() ?? "", odoo.OdooUseHttps );
		}

		bool vaultChanged = false;
		if( a.NonEmpty( "vault_path" ) is { } vault )
		{
			Directory.CreateDirectory( vault );
			vaultChanged = !string.Equals( HackDefaults.Instance.PwaPathAbsolute, vault, PwaPaths.PathComparison );
			HackDefaults.Instance.PwaPathAbsolute = vault;
		}
		odoo.OdooId = 0;
		odoo.Lookups = OdooLookupCache.Empty;
		return vaultChanged;
	}

	private static async Task<object?> ApplyProfileAsync( string path, CancellationToken token )
	{
		if( !File.Exists( path ) )
			throw AutomationException.NotFound( $"profile file '{path}' does not exist" );
		SavedProfileData profile;
		try
		{
			profile = await ProfileStore.ReadAsync( path ).WaitAsync( token )
				?? throw AutomationException.Invalid( "the file is not a HackPDM profile" );
		}
		catch( Exception ex ) when( ex is FileNotFoundException or DirectoryNotFoundException )
		{
			throw AutomationException.NotFound( ex.Message );
		}
		catch( JsonException ex )
		{
			throw AutomationException.Invalid( $"invalid profile JSON: {ex.Message}" );
		}
		catch( Exception ex ) when( ex is IOException or UnauthorizedAccessException )
		{
			throw AutomationException.Invalid( $"unable to read profile '{path}': {ex.Message}" );
		}

		IEditionServiceProvider sp = RequireServices();
		await EnsureProfileManagerIdleAsync( navigate: false, ProfileBusyMessage, token );
		using( sp.Pdm.OperationLock.AcquireOrThrow( "Load Profile" ) )
		{
			await ProfileStore.ApplyAsync( profile, token );
			await ResetSessionUiStateAsync( sp, clearSearch: true, token );
			await OnVaultPathChangedAsync( sp );
		}
		OdooDefaults odoo = OdooDefaults.Instance;
		return new
		{
			applied = true,
			odoo.OdooUrl,
			odoo.OdooDb,
			odoo.OdooUser,
			vault = PwaPaths.Vault,
			hasPassword = !string.IsNullOrEmpty( odoo.OdooPass ),
		};
	}

	private static Task OnVaultPathChangedAsync( IEditionServiceProvider sp )
	{
		sp.GetRequired<FileManagerState>().Reset();
		string vault = PwaPaths.Vault;
		return Task.Run( () => sp.Pdm.LocalFiles.Watch( vault ) );
	}

	private static async Task<object?> RunWithSessionGateAsync(
		string operationName, CancellationToken token, Func<Task<object?>> action )
	{
		IEditionServiceProvider sp = RequireServices();
		sp.Pdm.OperationLock.ThrowIfLockedByOther( operationName );
		await SessionGate.WaitAsync( token );
		try
		{
			sp.Pdm.OperationLock.ThrowIfLockedByOther( operationName );
			return await action();
		}
		finally
		{
			SessionGate.Release();
		}
	}

	private static async Task EnsureProfileManagerIdleAsync( bool navigate, string busyMessage, CancellationToken token )
	{
		if( navigate )
		{
			NavPageContribution pmContrib = ResolveNavPage( NavPageId.ProfileManager.Value );
			await EnsurePageAsync( NavPageId.ProfileManager, pmContrib.PageType, token );
			if( !await UiThread.WaitUntilAsync(
				() => FindNavFrame()?.Content?.GetType() == pmContrib.PageType, TimeSpan.FromSeconds( 10 ), token ) )
				throw AutomationException.Timeout( "ProfileManagerView did not become active within 10 s" );
		}
		if( !await UiThread.WaitUntilAsync(
			() =>
			{
				object? content = FindNavFrame()?.Content;
				if( content is null || !string.Equals( content.GetType().Name, "ProfileManagerView", StringComparison.Ordinal ) )
					return true;
				return GetVmProp( content, "ViewModel" ) is not { } vm || !GetVmBool( vm, "IsBusy" );
			},
			TimeSpan.FromSeconds( 10 ), token ) )
			throw AutomationException.Busy( busyMessage );
	}

	private static Task ResetSessionUiStateAsync( IEditionServiceProvider sp, bool clearSearch, CancellationToken token )
		=> UiThread.RunAsync( () =>
		{
			if( sp.GetOptional<LoginSession>() is { } session )
			{
				session.IsLoggedIn = false;
				session.VersionMismatchMessage = null;
			}
			if( clearSearch && TryResolveServiceByName( sp, "HackPDM.Search.SearchOdooViewModel" ) is { } searchVm )
				searchVm.GetType().GetMethod( "ResetForSessionChange", BindingFlags.Instance | BindingFlags.Public )?.Invoke( searchVm, null );
		}, token );

	private static object? TryResolveServiceByName( IEditionServiceProvider sp, string fullTypeName )
	{
		MethodInfo? getOpt = typeof( IEditionServiceProvider ).GetMethod( nameof( IEditionServiceProvider.GetOptional ) );
		Type? t = AppDomain.CurrentDomain.GetAssemblies()
			.Select( a => a.GetType( fullTypeName, throwOnError: false ) )
			.FirstOrDefault( static x => x is not null );
		return getOpt is null || t is null
			? null
			: AutomationSafe.TryGet( () => getOpt.MakeGenericMethod( t ).Invoke( sp, null ) );
	}
}
