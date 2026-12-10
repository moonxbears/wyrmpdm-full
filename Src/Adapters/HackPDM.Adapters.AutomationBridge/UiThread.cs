using HackPDM.Presentation.Contracts;

using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>Runs automation work on the UI thread and returns its result to the (background) caller.</summary>
internal static class UiThread
{
	private static DispatcherQueue? s_dispatcher;
	private static AutomationWindows? s_windows;

	public static void AttachDispatcher( DispatcherQueue? dispatcher )
	{
		s_dispatcher = dispatcher;
	}

	public static void AttachWindows( AutomationWindows? windows )
	{
		s_windows = windows;
	}

	private static DispatcherQueue? ResolveDispatcher()
	{
		return s_dispatcher ?? s_windows?.MainWindow?.DispatcherQueue ?? DispatcherQueue.GetForCurrentThread();
	}

	public static Task<T> RunAsync<T>( Func<T> work, CancellationToken token = default )
	{
		return RunAsync( () => Task.FromResult( work() ), token );
	}

	public static Task RunAsync( Action work, CancellationToken token = default )
	{
		return RunAsync( () => {
			work();
			return Task.FromResult( true );
		}, token );
	}

	public static Task<T> RunAsync<T>( Func<Task<T>> work, CancellationToken token = default )
	{
		if( token.IsCancellationRequested ) {
			return Task.FromCanceled<T>( token );
		}

		DispatcherQueue? queue = ResolveDispatcher();
		if( queue is null ) {
			return Task.FromException<T>( AutomationException.UiUnavailable( "the UI dispatcher is not initialized" ) );
		}

		if( queue.HasThreadAccess ) {
			return work();
		}

		TaskCompletionSource<T> tcs = new( TaskCreationOptions.RunContinuationsAsynchronously );
		CancellationTokenRegistration reg = token.Register( () => tcs.TrySetCanceled( token ) );
		bool posted = queue.TryEnqueue( async () =>
		{
			try {
				token.ThrowIfCancellationRequested();
				tcs.TrySetResult( await work() );
			} catch( OperationCanceledException ) when( token.IsCancellationRequested ) {
				tcs.TrySetCanceled( token );
			} catch( Exception e ) {
				tcs.TrySetException( e );
			}
		} );
		if( !posted ) {
			reg.Dispose();
			tcs.TrySetException( AutomationException.UiUnavailable( "the UI dispatcher did not accept the work item (shutting down?)" ) );
		} else {
			_ = tcs.Task.ContinueWith( _ => reg.Dispose(), TaskScheduler.Default );
		}
		return tcs.Task;
	}

	public static async Task YieldSliceAsync( CancellationToken token = default )
	{
		if( token.IsCancellationRequested ) {
			throw new OperationCanceledException( token );
		}
		if( DispatcherQueue.GetForCurrentThread() is { } queue ) {
			TaskCompletionSource tcs = new( TaskCreationOptions.RunContinuationsAsynchronously );
			using CancellationTokenRegistration reg = token.Register( static s => ( (TaskCompletionSource)s! ).TrySetCanceled(), tcs );
			if( queue.TryEnqueue( DispatcherQueuePriority.Low, () => tcs.TrySetResult() ) ) {
				await tcs.Task.ConfigureAwait( false );
			}
		} else {
			await Task.Yield();
		}
#if !WINDOWS
		await Task.Delay( 1, token ).ConfigureAwait( false );
#endif
	}

	public static async Task<bool> WaitUntilAsync( Func<bool> condition, TimeSpan timeout, CancellationToken token = default, int pollMs = 100 )
	{
		long deadline = Environment.TickCount64 + Math.Max( 0L, (long)timeout.TotalMilliseconds );
		while( true ) {
			if( await RunAsync( condition, token ).ConfigureAwait( false ) ) {
				return true;
			}
			if( Environment.TickCount64 >= deadline ) {
				return false;
			}
			await Task.Delay( pollMs, token ).ConfigureAwait( false );
		}
	}
}

/// <summary>Tracks every open desktop window (main window, detached panels, message boxes, PiP) for automation.</summary>
public sealed class AutomationWindows : IWindowTracker
{
	private readonly Lock _gate = new();
	private readonly List<(int Id, WeakReference<Window> Window)> _windows = [];
	private int _nextId;
	private WeakReference<Window>? _mainWindow;

	public Window? MainWindow {
		get {
			lock( this._gate ) {
				return this._mainWindow is not null && this._mainWindow.TryGetTarget( out Window? w ) ? w : null;
			}
		}
		internal set {
			lock( this._gate ) {
				this._mainWindow = value is null ? null : new WeakReference<Window>( value );
			}
		}
	}

	public event Action<int, Window, bool>? Changed;

	public void Track( object window )
	{
		if( window is Window w ) {
			this.TrackWindow( w );
		}
	}

	public int TrackWindow( Window window )
	{
		ArgumentNullException.ThrowIfNull( window );
		int trackId;
		lock( this._gate ) {
			this._mainWindow ??= new WeakReference<Window>( window );
			foreach( (int id, WeakReference<Window> weak) in this._windows ) {
				if( weak.TryGetTarget( out Window? existing ) && ReferenceEquals( existing, window ) ) {
					return id;
				}
			}
			trackId = ++this._nextId;
			this._windows.Add( (trackId, new WeakReference<Window>( window )) );
			window.Closed += ( _, _ ) => {
				lock( this._gate ) {
					this._windows.RemoveAll( w => w.Id == trackId );
				}
				AutomationSafe.RunQuiet( () => this.Changed?.Invoke( trackId, window, false ) );
			};
		}
		AutomationSafe.RunQuiet( () => this.Changed?.Invoke( trackId, window, true ) );
		return trackId;
	}

	public IReadOnlyList<(int Id, Window Window)> All {
		get {
			lock( this._gate ) {
				this._windows.RemoveAll( static w => !w.Window.TryGetTarget( out _ ) );
				return [ .. this._windows
					.Select( static w => (w.Id, w.Window.TryGetTarget( out Window? win ) ? win : null!) )
					.Where( static w => w.Item2 is not null ) ];
			}
		}
	}

	public Window? Find( int id )
	{
		return this.All.FirstOrDefault( w => w.Id == id ).Window;
	}
}