using System.Reflection;

using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;
using HackPDM.Core.Services;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.State;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>
/// Implements <see cref="IUiAutomationBootstrap"/> for the desktop head: registers Core/PDM and UI
/// automation commands, bridges domain/UI events to <see cref="AutomationEventHub"/>, loads optional
/// plugins, and manages the deferred <see cref="AutomationBridgeServer"/> lifecycle.
/// </summary>
public sealed class AutomationHost(
	IEditionServiceProvider services,
	AutomationAwareDialogService? dialogService = null,
	AutomationWindows? windows = null ) : IUiAutomationBootstrap
{
	private const string LogCategory = "Automation";

	private readonly CancellationTokenSource _shutdown = new();
	private readonly Lock _stopGate = new();
	private readonly List<Action> _detachActions = [];
	private readonly AutomationWindows _windows = windows ?? AutomationWindows.Shared;
	private AutomationBridgeServer? _bridge;
	private Task? _stopTask;
	private int _initialized;

	public AutomationRegistry Registry => AutomationRegistry.Shared;
	public AutomationOptions Options { get; private set; } = new();
	public AutomationBridgeServer? Bridge => _bridge;

	public void Initialize( object mainWindowObj )
	{
		if( mainWindowObj is not Window mainWindow )
			throw new ArgumentException( "Expected a Microsoft.UI.Xaml.Window instance.", nameof( mainWindowObj ) );
		if( Interlocked.Exchange( ref _initialized, 1 ) != 0 )
			return;

		try
		{
			_windows.MainWindow = mainWindow;
			UiThread.AttachDispatcher( mainWindow.DispatcherQueue );
			ViewModelAutomation.AttachServices( services );

			Options = AutomationOptions.FromEnvironment( services.Pdm.Settings );
			AutomationRegistry registry = Registry;
			registry.Policy = Options.Policy;
			registry.IsUiAvailable = () => _windows.MainWindow?.Content is not null;
			registry.IsLoggedIn = () => services.Pdm.Session.Current.IsAuthenticated;

			PdmAutomationCommands.Register( registry, new PdmAutomationServices
			{
				Workflow = () => services.Pdm.Workflow,
				Reads = services.Pdm.Reads,
				Session = services.Pdm.Session,
				DesktopShell = services.GetOptional<IDesktopShellService>(),
				Settings = services.Pdm.Settings,
				LoginSession = services.GetOptional<LoginSession>(),
				TrackOperation = TrackOperationAsync,
				CancelOperation = () =>
				{
					if( services.GetOptional<IOperationReporter>() is { } reporter )
					{
						if( reporter.GetType().GetMethod( "CancelSilent", BindingFlags.Instance | BindingFlags.Public ) is { } silent )
							silent.Invoke( reporter, null );
						else
							reporter.Cancel();
					}
				},
				AfterStateChange = () =>
				{
					if( services.GetOptional<FileManagerState>() is { } state )
						_ = UiThread.RunAsync( () => state.MarkStale( FileManagerRefresh.All ) );
				},
			} );

			UiAutomationCommands.Register( registry, services, dialogService );

			_windows.TrackWindow( mainWindow );
			HookEvents( mainWindow, registry );
			AutomationPluginLoader.LoadFromEnvironment(
				new AutomationPluginContext { Registry = registry, Options = Options, Shutdown = _shutdown.Token } );

			if( Options.BridgeEnabled )
				StartBridgeDeferred( mainWindow, registry );

			string bridgeNote = Options.BridgeEnabled
				? $"on (pipe '{Options.PipeName}', deferred until first frame)"
				: "off";
			HackLogger.Info(
				LogCategory,
				$"Automation ready: {registry.Count} commands, bridge {bridgeNote}, "
				+ $"policy readOnly={Options.Policy.ReadOnly} destructive={Options.Policy.AllowDestructive}" );
		}
		catch( Exception ex )
		{
			HackLogger.Error( LogCategory, $"Automation setup failed: {ex.Message}", ex );
		}
	}

	public Task StopAsync( CancellationToken ct = default )
	{
		Task stopTask;
		lock( _stopGate )
			stopTask = _stopTask ??= StopCoreAsync();
		return ct.CanBeCanceled ? stopTask.WaitAsync( ct ) : stopTask;
	}

	public void Stop() => _ = StopAsync();

	private void StartBridgeDeferred( Window mainWindow, AutomationRegistry registry )
	{
		AutomationBridgeServer bridge = new( registry, Options );
		lock( _stopGate )
		{
			if( _stopTask is not null )
			{
				_ = Task.Run( () => AutomationSafe.WaitQuietAsync( bridge.DisposeAsync().AsTask(), 2 ) );
				return;
			}
			_bridge = bridge;
		}

		void EnqueueStart()
		{
			if( _shutdown.IsCancellationRequested )
				return;
			if( !mainWindow.DispatcherQueue.TryEnqueue( DispatcherQueuePriority.Low, () => TryStartDeferredBridge( bridge ) ) )
				TryStartDeferredBridge( bridge );
		}

		if( mainWindow.Content is not FrameworkElement { IsLoaded: false } root )
		{
			EnqueueStart();
			return;
		}

		RoutedEventHandler? onLoaded = null;
		onLoaded = ( _, _ ) =>
		{
			root.Loaded -= onLoaded;
			EnqueueStart();
		};
		root.Loaded += onLoaded;
		if( !TryRegisterDetach( [ DetachOnUi( mainWindow.DispatcherQueue, () => root.Loaded -= onLoaded ) ] ) )
			root.Loaded -= onLoaded;
	}

	private void TryStartDeferredBridge( AutomationBridgeServer bridge )
	{
		if( _shutdown.IsCancellationRequested )
			return;
		lock( _stopGate )
		{
			if( _stopTask is not null || !ReferenceEquals( _bridge, bridge ) )
				return;
		}
		try
		{
			bridge.Start();
		}
		catch( ObjectDisposedException )
		{
		}
		catch( Exception ex )
		{
			HackLogger.Error( LogCategory, $"Deferred automation bridge start failed: {ex.Message}", ex );
		}
	}

	private async Task StopCoreAsync()
	{
		Action[] detach;
		lock( _stopGate )
		{
			detach = [ .. _detachActions ];
			_detachActions.Clear();
		}
		foreach( Action action in detach )
			RunWarned( action, "Failed to detach automation event handler" );

		AutomationBridgeServer? bridge = Interlocked.Exchange( ref _bridge, null );
		bridge?.CleanupDiscoveryFile();
		RunWarned( _shutdown.Cancel, "Error cancelling automation shutdown", ignoreDisposed: true );

		if( bridge is not null )
			await Task.Run( () => DisposeBridgeAsync( bridge ) ).ConfigureAwait( false );
	}

	private static async Task DisposeBridgeAsync( AutomationBridgeServer bridge )
	{
		try
		{
			await bridge.DisposeAsync().AsTask().WaitAsync( TimeSpan.FromSeconds( 2 ) ).ConfigureAwait( false );
		}
		catch( TimeoutException ex )
		{
			HackLogger.Warn( LogCategory, $"Timed out stopping automation bridge: {ex.Message}" );
		}
		catch( Exception ex )
		{
			HackLogger.Warn( LogCategory, $"Error stopping automation bridge: {ex.Message}", ex );
		}
	}

	private async Task<OperationOutcome> TrackOperationAsync( Func<Task> operation )
	{
		IOperationReporter? reporter = services.GetOptional<IOperationReporter>();
		MethodInfo? beginScope = reporter?.GetType().GetMethod( "BeginTrackingScope", BindingFlags.Instance | BindingFlags.Public );
		if( beginScope?.Invoke( reporter, null ) is IDisposable scope )
		{
			using( scope )
			{
				await operation().ConfigureAwait( false );
				bool ok = scope.GetType().GetProperty( "CompletedWithoutErrors" )?.GetValue( scope ) is true;
				bool err = scope.GetType().GetProperty( "HasErrors" )?.GetValue( scope ) is true;
				bool can = scope.GetType().GetProperty( "WasCancelled" )?.GetValue( scope ) is true;
				return new OperationOutcome( ok, err, can );
			}
		}

		await operation().ConfigureAwait( false );
		return new OperationOutcome( true, false, false );
	}

	private void HookEvents( Window mainWindow, AutomationRegistry registry )
	{
		AutomationEventHub events = registry.Events;
		List<Action> detach = [];

		void Sub<THandler>( Action<THandler> add, Action<THandler> remove, THandler handler )
		{
			add( handler );
			detach.Add( () => remove( handler ) );
		}

		if( services.GetOptional<IOperationReporter>() is { } reporter
			&& reporter.GetType().GetEvent( "Logged" ) is { } loggedEvent )
		{
			Action<StatusMessage, string> handler = ( status, message ) =>
				events.Publish( "status.log", new { status = status.ToString(), message } );
			loggedEvent.AddEventHandler( reporter, handler );
			detach.Add( () => loggedEvent.RemoveEventHandler( reporter, handler ) );
		}

		if( services.GetOptional<LoginSession>() is { } loginSession )
		{
			Sub<Action<BasicStatusMessage>>(
				h => loginSession.MessageLogged += h, h => loginSession.MessageLogged -= h,
				m => events.Publish( "session.message", new { status = m.Status.ToString(), m.Category, m.Message } ) );
		}

		Sub<Action<int, Window, bool>>(
			h => _windows.Changed += h, h => _windows.Changed -= h,
			( id, window, opened ) => events.Publish(
				opened ? "window.opened" : "window.closed",
				new { windowId = id, title = AutomationSafe.TryGet( () => window.Title ) } ) );

		if( UiAutomationCommands.FindNavFrame() is { } frame )
		{
			NavigatedEventHandler onNavigated = ( _, e ) => events.Publish(
				"ui.navigated", new { page = e.SourcePageType?.Name } );
			frame.Navigated += onNavigated;
			detach.Add( DetachOnUi( mainWindow.DispatcherQueue, () => frame.Navigated -= onNavigated ) );
		}

		Sub<Action<IReadOnlyList<LocalFileChange>>>(
			h => services.Pdm.LocalFiles.Changed += h, h => services.Pdm.LocalFiles.Changed -= h,
			batch => events.Publish( "vault.changed", new
			{
				count = batch.Count,
				changes = batch.Take( 25 ).Select( static c => new { kind = c.Kind.ToString(), path = c.FullPath } ).ToList(),
			} ) );

		Sub<Action<AutomationCommandInfo, AutomationContext, AutomationResult>>(
			h => registry.Invoked += h, h => registry.Invoked -= h,
			( info, ctx, result ) =>
			{
				if( !info.IsReadOnly )
				{
					events.Publish(
						"automation.invoked",
						new { command = info.Name, caller = ctx.Caller, ok = result.Ok, error = result.ErrorCode },
						ctx.CallId );
				}
			} );

		if( !TryRegisterDetach( detach ) )
		{
			foreach( Action action in detach )
				AutomationSafe.RunQuiet( action );
		}
	}

	private static Action DetachOnUi( DispatcherQueue queue, Action remove )
		=> () =>
		{
			if( queue.HasThreadAccess )
				AutomationSafe.RunQuiet( remove );
			else
				queue.TryEnqueue( () => AutomationSafe.RunQuiet( remove ) );
		};

	private bool TryRegisterDetach( IEnumerable<Action> detach )
	{
		lock( _stopGate )
		{
			if( _stopTask is not null )
				return false;
			_detachActions.AddRange( detach );
			return true;
		}
	}

	private static void RunWarned( Action action, string prefix, bool ignoreDisposed = false )
	{
		try
		{
			action();
		}
		catch( ObjectDisposedException ) when( ignoreDisposed )
		{
		}
		catch( Exception ex )
		{
			HackLogger.Warn( LogCategory, $"{prefix}: {ex.Message}", ex );
		}
	}
}
