using System.Text.Json;

using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;
using HackPDM.Core.Services;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.Navigation;
using HackPDM.Presentation.State;
using HackPDM.UI.Contracts;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>
/// Implements <see cref="IUiAutomationBootstrap"/> for the desktop head: registers Core/PDM, UI, and
/// <see cref="IAutomationCommandRegistry"/> commands, bridges typed domain/UI events to
/// <see cref="AutomationEventHub"/>, and manages the deferred <see cref="AutomationBridgeServer"/> lifecycle.
/// </summary>
public sealed class AutomationHost(
	IEditionServiceProvider services,
	AutomationRegistry? registry = null,
	AutomationDialogTracker? dialogs = null,
	AutomationWindows? windows = null ) : IUiAutomationBootstrap, IAsyncDisposable
{
	private const string LogCategory = "Automation";

	private readonly IEditionServiceProvider _services = services ?? throw new ArgumentNullException( nameof( services ) );
	private readonly AutomationRegistry _registry = registry ?? new AutomationRegistry();
	private readonly AutomationDialogTracker _dialogs = dialogs ?? new AutomationDialogTracker();
	private readonly AutomationWindows _windows = windows ?? new AutomationWindows();
	private readonly CancellationTokenSource _shutdown = new();
	private readonly Lock _stopGate = new();
	private readonly Lock _externalCmdGate = new();
	private readonly HashSet<string> _syncedExternalCommands = new( StringComparer.OrdinalIgnoreCase );
	private readonly List<Action> _detachActions = [];
	private AutomationBridgeServer? _bridge;
	private Task? _stopTask;
	private int _initialized;

	public AutomationRegistry Registry => this._registry;
	public AutomationOptions Options { get; private set; } = new();
	public AutomationBridgeServer? Bridge => this._bridge;

	public void Initialize( object mainWindowObj )
	{
		if( mainWindowObj is not Window mainWindow ) {
			throw new ArgumentException( "Expected a Microsoft.UI.Xaml.Window instance.", nameof( mainWindowObj ) );
		}
		if( Interlocked.Exchange( ref this._initialized, 1 ) != 0 ) {
			return;
		}

		try {
			this._windows.MainWindow = mainWindow;
			UiThread.AttachWindows( this._windows );
			UiThread.AttachDispatcher( mainWindow.DispatcherQueue );
			UiInspector.AttachWindows( this._windows );

			this.Options = AutomationOptions.FromEnvironment( this._services.Pdm.Settings );
			this._registry.Policy = this.Options.Policy;
			this._registry.IsUiAvailable = () => this._windows.MainWindow?.Content is not null;
			this._registry.IsLoggedIn = () => this._services.Pdm.Session.Current.IsAuthenticated;

			PdmAutomationCommands.Register( this._registry, new PdmAutomationServices {
				Workflow = () => this._services.Pdm.Workflow,
				Reads = this._services.Pdm.Reads,
				Session = this._services.Pdm.Session,
				DesktopShell = this._services.GetOptional<IDesktopShellService>(),
				Settings = this._services.Pdm.Settings,
				LoginSession = this._services.GetOptional<LoginSession>(),
				TrackOperation = this.TrackOperationAsync,
				CancelOperation = this.CancelOperationSilent,
				AfterStateChange = () => {
					if( this._services.GetOptional<FileManagerState>() is { } state ) {
						_ = UiThread.RunAsync( () => state.MarkStale( FileManagerRefresh.All ) );
					}
				},
			} );

			UiAutomationCommands.Register( this._registry, this._services, this._windows, this._dialogs );
			this.SyncExternalAutomationCommands();

			this._windows.TrackWindow( mainWindow );
			this.HookEvents( mainWindow );

			if( this.Options.BridgeEnabled ) {
				this.StartBridgeDeferred( mainWindow );
			}

			string bridgeNote = this.Options.BridgeEnabled
				? $"on (pipe '{this.Options.PipeName}', deferred until first frame)"
				: "off";
			HackLogger.Info(
				LogCategory,
				$"Automation ready: {this._registry.Count} commands, bridge {bridgeNote}, "
				+ $"policy readOnly={this.Options.Policy.ReadOnly} destructive={this.Options.Policy.AllowDestructive}" );
		} catch( Exception ex ) {
			HackLogger.Error( LogCategory, $"Automation setup failed: {ex.Message}", ex );
		}
	}

	public Task StopAsync( CancellationToken ct = default )
	{
		Task stopTask;
		lock( this._stopGate ) {
			stopTask = this._stopTask ??= this.StopCoreAsync();
		}
		return ct.CanBeCanceled ? stopTask.WaitAsync( ct ) : stopTask;
	}

	public void Stop()
	{
		_ = this.StopAsync();
	}

	public async ValueTask DisposeAsync()
	{
		await this.StopAsync().ConfigureAwait( false );
	}

	/// <summary>
	/// Synchronizes module-contributed <see cref="AutomationCommandDescriptor"/> entries from
	/// <see cref="IAutomationCommandRegistry"/> into <see cref="AutomationRegistry"/> cleanly.
	/// </summary>
	internal static void SyncExternalCommands(
		AutomationRegistry registry,
		IAutomationCommandRegistry externalRegistry,
		Lock syncGate,
		HashSet<string> trackedNames )
	{
		ArgumentNullException.ThrowIfNull( registry );
		ArgumentNullException.ThrowIfNull( externalRegistry );
		if( syncGate is null ) {
			throw new ArgumentNullException( nameof( syncGate ) );
		}
		ArgumentNullException.ThrowIfNull( trackedNames );

		IReadOnlyList<AutomationCommandDescriptor> current = externalRegistry.GetAll();
		HashSet<string> activeNames = new( StringComparer.OrdinalIgnoreCase );

		lock( syncGate ) {
			for( int i = 0; i < current.Count; i++ ) {
				AutomationCommandDescriptor desc = current[ i ];
				string name = BuildCanonicalCommandName( desc.Category, desc.Action );
				activeNames.Add( name );
				trackedNames.Add( name );

				registry.Register(
					name,
					$"{desc.Category}.{desc.Action}",
					desc.Description,
					schema: null,
					AutomationHints.None,
					( args, _, ct ) => {
						JsonElement? payload = args.Raw.ValueKind == JsonValueKind.Object ? args.Raw : null;
						return desc.Handler( payload, ct );
					} );
			}

			List<string>? removed = null;
			foreach( string existing in trackedNames ) {
				if( !activeNames.Contains( existing ) ) {
					removed ??= [];
					removed.Add( existing );
				}
			}

			if( removed is not null ) {
				for( int i = 0; i < removed.Count; i++ ) {
					registry.Unregister( removed[ i ] );
					trackedNames.Remove( removed[ i ] );
				}
			}
		}
	}

	private static string BuildCanonicalCommandName( string category, string action )
	{
		return $"{category.Trim().ToLowerInvariant()}.{action.Trim().ToLowerInvariant()}";
	}

	private void SyncExternalAutomationCommands()
	{
		SyncExternalCommands(
			this._registry,
			this._services.AutomationCommands,
			this._externalCmdGate,
			this._syncedExternalCommands );
	}

	private void CancelOperationSilent()
	{
		if( this._services.GetOptional<IOperationReporterEvents>() is { } reporterEvents ) {
			reporterEvents.CancelSilent();
		} else {
			this._services.GetOptional<IOperationReporter>()?.Cancel();
		}
	}

	private void StartBridgeDeferred( Window mainWindow )
	{
		AutomationBridgeServer bridge = new( this._registry, this.Options );
		lock( this._stopGate ) {
			if( this._stopTask is not null ) {
				_ = Task.Run( () => AutomationSafe.WaitQuietAsync( bridge.DisposeAsync().AsTask(), 2 ) );
				return;
			}
			this._bridge = bridge;
		}

		void EnqueueStart()
		{
			if( this._shutdown.IsCancellationRequested ) {
				return;
			}
			if( !mainWindow.DispatcherQueue.TryEnqueue( DispatcherQueuePriority.Low, () => this.TryStartDeferredBridge( bridge ) ) ) {
				this.TryStartDeferredBridge( bridge );
			}
		}

		if( mainWindow.Content is not FrameworkElement { IsLoaded: false } root ) {
			EnqueueStart();
			return;
		}

		RoutedEventHandler? onLoaded = null;
		onLoaded = ( _, _ ) => {
			root.Loaded -= onLoaded;
			EnqueueStart();
		};
		root.Loaded += onLoaded;
		if( !this.TryRegisterDetach( [ DetachOnUi( mainWindow.DispatcherQueue, () => root.Loaded -= onLoaded ) ] ) ) {
			root.Loaded -= onLoaded;
		}
	}

	private void TryStartDeferredBridge( AutomationBridgeServer bridge )
	{
		if( this._shutdown.IsCancellationRequested ) {
			return;
		}
		lock( this._stopGate ) {
			if( this._stopTask is not null || !ReferenceEquals( this._bridge, bridge ) ) {
				return;
			}
		}
		try {
			bridge.Start();
		} catch( ObjectDisposedException ) {
		} catch( Exception ex ) {
			HackLogger.Error( LogCategory, $"Deferred automation bridge start failed: {ex.Message}", ex );
		}
	}

	private async Task StopCoreAsync()
	{
		Action[] detach;
		lock( this._stopGate ) {
			detach = [ .. this._detachActions ];
			this._detachActions.Clear();
		}
		foreach( Action action in detach ) {
			RunWarned( action, "Failed to detach automation event handler" );
		}

		AutomationBridgeServer? bridge = Interlocked.Exchange( ref this._bridge, null );
		bridge?.CleanupDiscoveryFile();
		RunWarned( this._shutdown.Cancel, "Error cancelling automation shutdown", ignoreDisposed: true );

		if( bridge is not null ) {
			await Task.Run( () => DisposeBridgeAsync( bridge ) ).ConfigureAwait( false );
		}

		RunWarned( this._shutdown.Dispose, "Error disposing automation shutdown token", ignoreDisposed: true );
	}

	private static async Task DisposeBridgeAsync( AutomationBridgeServer bridge )
	{
		try {
			await bridge.DisposeAsync().AsTask().WaitAsync( TimeSpan.FromSeconds( 2 ) ).ConfigureAwait( false );
		} catch( TimeoutException ex ) {
			HackLogger.Warn( LogCategory, $"Timed out stopping automation bridge: {ex.Message}" );
		} catch( Exception ex ) {
			HackLogger.Warn( LogCategory, $"Error stopping automation bridge: {ex.Message}", ex );
		}
	}

	private async Task<OperationOutcome> TrackOperationAsync( Func<Task> operation )
	{
		if( this._services.GetOptional<IOperationReporterEvents>() is { } reporterEvents ) {
			using IOperationTrackingScope scope = reporterEvents.BeginTrackingScope();
			await operation().ConfigureAwait( false );
			return new OperationOutcome( scope.CompletedWithoutErrors, scope.HasErrors, scope.WasCancelled );
		}

		await operation().ConfigureAwait( false );
		return new OperationOutcome( true, false, false );
	}

	private void HookEvents( Window mainWindow )
	{
		AutomationEventHub events = this._registry.Events;
		List<Action> detach = [];

		void Sub<THandler>( Action<THandler> add, Action<THandler> remove, THandler handler )
		{
			add( handler );
			detach.Add( () => remove( handler ) );
		}

		Sub<Action>(
			h => this._services.AutomationCommands.Changed += h,
			h => this._services.AutomationCommands.Changed -= h,
			this.SyncExternalAutomationCommands );

		if( this._services.GetOptional<IOperationReporterEvents>() is { } reporterEvents ) {
			Sub<Action<StatusMessage, string>>(
				h => reporterEvents.Logged += h,
				h => reporterEvents.Logged -= h,
				( status, message ) => events.Publish( "status.log", new { status = status.ToString(), message } ) );
		}

		if( this._services.GetOptional<LoginSession>() is { } loginSession ) {
			Sub<Action<BasicStatusMessage>>(
				h => loginSession.MessageLogged += h,
				h => loginSession.MessageLogged -= h,
				m => events.Publish( "session.message", new { status = m.Status.ToString(), m.Category, m.Message } ) );
		}

		Sub<Action<int, Window, bool>>(
			h => this._windows.Changed += h,
			h => this._windows.Changed -= h,
			( id, window, opened ) => events.Publish(
				opened ? "window.opened" : "window.closed",
				new { windowId = id, title = AutomationSafe.TryGet( () => window.Title ) } ) );

		if( this._services.GetOptional<IUiShellHost>() is { } shellHost ) {
			Action<NavPageId?, Type?> onNavigated = ( pageId, pageType ) => events.Publish(
				"ui.navigated",
				new { page = pageType?.Name, pageId = pageId?.Value } );
			shellHost.Navigated += onNavigated;
			detach.Add( DetachOnUi( mainWindow.DispatcherQueue, () => shellHost.Navigated -= onNavigated ) );
		}

		Sub<Action<IReadOnlyList<LocalFileChange>>>(
			h => this._services.Pdm.LocalFiles.Changed += h,
			h => this._services.Pdm.LocalFiles.Changed -= h,
			batch => events.Publish( "vault.changed", new {
				count = batch.Count,
				changes = batch.Take( 25 ).Select( static c => new { kind = c.Kind.ToString(), path = c.FullPath } ).ToList(),
			} ) );

		Sub<Action<AutomationCommandInfo, AutomationContext, AutomationResult>>(
			h => this._registry.Invoked += h,
			h => this._registry.Invoked -= h,
			( info, ctx, result ) => {
				if( !info.IsReadOnly ) {
					events.Publish(
						"automation.invoked",
						new { command = info.Name, caller = ctx.Caller, ok = result.Ok, error = result.ErrorCode },
						ctx.CallId );
				}
			} );

		if( !this.TryRegisterDetach( detach ) ) {
			foreach( Action action in detach ) {
				AutomationSafe.RunQuiet( action );
			}
		}
	}

	private static Action DetachOnUi( DispatcherQueue queue, Action remove )
	{
		return () => {
			if( queue.HasThreadAccess ) {
				AutomationSafe.RunQuiet( remove );
			} else {
				queue.TryEnqueue( () => AutomationSafe.RunQuiet( remove ) );
			}
		};
	}

	private bool TryRegisterDetach( IEnumerable<Action> detach )
	{
		lock( this._stopGate ) {
			if( this._stopTask is not null ) {
				return false;
			}
			this._detachActions.AddRange( detach );
			return true;
		}
	}

	private static void RunWarned( Action action, string prefix, bool ignoreDisposed = false )
	{
		try {
			action();
		} catch( ObjectDisposedException ) when( ignoreDisposed ) {
		} catch( Exception ex ) {
			HackLogger.Warn( LogCategory, $"{prefix}: {ex.Message}", ex );
		}
	}
}