using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;

namespace HackPDM.Adapters.Common;

public enum OperationJobStatus
{
	Pending,
	Running,
	Paused,
	Completed,
	Failed,
	Cancelled,
}

public sealed record OperationJobSnapshot(
	string OperationId,
	string OperationName,
	string CallId,
	string CallerPrincipal,
	string Transport,
	OperationJobStatus Status,
	DateTimeOffset StartedAtUtc,
	DateTimeOffset? CompletedAtUtc,
	PdmProgressEvent? LatestProgress,
	PdmError? Error,
	object? Outcome );

public sealed record OperationJobSnapshot<TOutcome>(
	string OperationId,
	string OperationName,
	string CallId,
	string CallerPrincipal,
	string Transport,
	OperationJobStatus Status,
	DateTimeOffset StartedAtUtc,
	DateTimeOffset? CompletedAtUtc,
	PdmProgressEvent? LatestProgress,
	PdmError? Error,
	TOutcome? Outcome );

public sealed record OperationJobHandle<TOutcome>(
	string OperationId,
	OperationPauseController PauseController,
	Task<PdmResult<TOutcome>> Completion );

/// <summary>
/// Tracks async adapter workflow runs with bounded progress history, live subscriber streaming,
/// and cooperative pause/resume/cancel controls for REST <c>202 Accepted</c>, SSE, and subscriptions.
/// </summary>
public sealed class OperationJobRegistry : IDisposable, IAsyncDisposable
{
	public const int DefaultMaxRetainedCompletedJobs = 256;
	public const int DefaultMaxProgressHistoryPerJob = 256;

	private readonly int _maxRetainedCompletedJobs;
	private readonly int _maxProgressHistoryPerJob;
	private readonly ConcurrentDictionary<string, JobEntry> _jobs = new( StringComparer.Ordinal );
	private readonly ConcurrentQueue<string> _completedOrder = new();
	private readonly Lock _evictionGate = new();
	private bool _disposed;

	public OperationJobRegistry(
		int maxRetainedCompletedJobs = DefaultMaxRetainedCompletedJobs,
		int maxProgressHistoryPerJob = DefaultMaxProgressHistoryPerJob )
	{
		ArgumentOutOfRangeException.ThrowIfLessThan( maxRetainedCompletedJobs, 1 );
		ArgumentOutOfRangeException.ThrowIfLessThan( maxProgressHistoryPerJob, 16 );
		_maxRetainedCompletedJobs = maxRetainedCompletedJobs;
		_maxProgressHistoryPerJob = maxProgressHistoryPerJob;
	}

	private abstract class JobEntry(
		string operationId,
		string operationName,
		PdmCallContext callContext,
		OperationPauseController pauseController,
		CancellationTokenSource cts,
		int maxProgressHistory )
	{
		private readonly Lock _gate = new();
		private readonly List<PdmProgressEvent> _history = [];
		private readonly List<Channel<PdmProgressEvent>> _subscribers = [];

		public string OperationId { get; } = operationId;
		public string OperationName { get; } = operationName;
		public PdmCallContext CallContext { get; } = callContext;
		public OperationPauseController PauseController { get; } = pauseController;
		public CancellationTokenSource Cts { get; } = cts;
		public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;

		private OperationJobStatus _status = OperationJobStatus.Running;
		private DateTimeOffset? _completedAtUtc;
		private PdmProgressEvent? _latestProgress;
		private PdmError? _error;
		private object? _outcome;

		public bool IsTerminal
		{
			get
			{
				lock( _gate )
					return IsTerminalStatus( _status );
			}
		}

		public OperationJobSnapshot CreateSnapshot()
		{
			lock( _gate )
			{
				return new OperationJobSnapshot(
					OperationId,
					OperationName,
					CallContext.CallId,
					CallContext.CallerPrincipal,
					CallContext.Transport,
					_status,
					StartedAtUtc,
					_completedAtUtc,
					_latestProgress,
					_error,
					_outcome );
			}
		}

		public void RecordProgress( PdmProgressEvent ev )
		{
			lock( _gate )
			{
				_latestProgress = ev;
				if( _history.Count >= maxProgressHistory )
				{
					int dropIdx = _history.FindIndex( static e => e.Kind == PdmProgressKind.TransferBytes );
					_history.RemoveAt( dropIdx >= 0 ? dropIdx : 0 );
				}
				_history.Add( ev );
				foreach( Channel<PdmProgressEvent> ch in _subscribers )
					ch.Writer.TryWrite( ev );
			}
		}

		public bool TryPause()
		{
			lock( _gate )
			{
				if( _status != OperationJobStatus.Running )
					return false;
				_status = OperationJobStatus.Paused;
			}
			PauseController.RequestPause();
			return true;
		}

		public bool TryResume()
		{
			lock( _gate )
			{
				if( _status != OperationJobStatus.Paused )
					return false;
				_status = OperationJobStatus.Running;
			}
			PauseController.Resume();
			return true;
		}

		public bool TryCancel()
		{
			lock( _gate )
			{
				if( IsTerminalStatus( _status ) )
					return false;
			}
			PauseController.Resume();
			try
			{
				Cts.Cancel();
			}
			catch( ObjectDisposedException )
			{
				return false;
			}
			return true;
		}

		public void Complete( OperationJobStatus status, PdmError? error, object? outcome )
		{
			lock( _gate )
			{
				_status = status;
				_completedAtUtc = DateTimeOffset.UtcNow;
				_error = error;
				_outcome = outcome;
				foreach( Channel<PdmProgressEvent> ch in _subscribers )
					ch.Writer.TryComplete();
				_subscribers.Clear();
			}
		}

		public async IAsyncEnumerable<PdmProgressEvent> StreamAsync(
			int? afterIndex,
			[EnumeratorCancellation] CancellationToken ct )
		{
			Channel<PdmProgressEvent>? channel = null;
			List<PdmProgressEvent> backlog;
			bool terminal;

			lock( _gate )
			{
				int start = afterIndex is int idx and >= 0 ? Math.Min( idx + 1, _history.Count ) : 0;
				backlog = _history.GetRange( start, _history.Count - start );
				terminal = IsTerminalStatus( _status );
				if( !terminal )
				{
					channel = Channel.CreateBounded<PdmProgressEvent>(
						new BoundedChannelOptions( 128 )
						{
							FullMode = BoundedChannelFullMode.DropOldest,
							SingleReader = true,
							SingleWriter = false,
							AllowSynchronousContinuations = false,
						} );
					_subscribers.Add( channel );
				}
			}

			try
			{
				foreach( PdmProgressEvent ev in backlog )
				{
					ct.ThrowIfCancellationRequested();
					yield return ev;
				}

				if( channel is null )
					yield break;

				await foreach( PdmProgressEvent ev in channel.Reader.ReadAllAsync( ct ).ConfigureAwait( false ) )
					yield return ev;
			}
			finally
			{
				if( channel is not null )
				{
					lock( _gate )
						_subscribers.Remove( channel );
					channel.Writer.TryComplete();
				}
			}
		}

		private static bool IsTerminalStatus( OperationJobStatus status )
			=> status is OperationJobStatus.Completed or OperationJobStatus.Failed or OperationJobStatus.Cancelled;
	}

	private sealed class JobEntry<TOutcome>(
		string operationId,
		string operationName,
		PdmCallContext callContext,
		OperationPauseController pauseController,
		CancellationTokenSource cts,
		int maxProgressHistory )
		: JobEntry( operationId, operationName, callContext, pauseController, cts, maxProgressHistory )
	{
		public Task<PdmResult<TOutcome>>? Completion { get; set; }
	}

	public OperationJobHandle<TOutcome> Start<TOutcome>(
		string operationName,
		PdmCallContext callContext,
		Func<IProgress<PdmProgressEvent>, OperationPauseController, CancellationToken, Task<PdmResult<TOutcome>>> run,
		CancellationToken externalCt = default )
	{
		ObjectDisposedException.ThrowIf( _disposed, this );
		ArgumentException.ThrowIfNullOrWhiteSpace( operationName );
		ArgumentNullException.ThrowIfNull( callContext );
		ArgumentNullException.ThrowIfNull( run );

		string opId = Guid.NewGuid().ToString( "N" );
		OperationPauseController pause = new();
		CancellationTokenSource cts = externalCt.CanBeCanceled
			? CancellationTokenSource.CreateLinkedTokenSource( externalCt )
			: new CancellationTokenSource();

		JobEntry<TOutcome> entry = new( opId, operationName, callContext, pause, cts, _maxProgressHistoryPerJob );
		_jobs[ opId ] = entry;

		SyncProgress progress = new( ev =>
		{
			PdmProgressEvent normalized = string.IsNullOrWhiteSpace( ev.OperationId )
				? ev with { OperationId = opId, OperationName = operationName }
				: ev;
			entry.RecordProgress( normalized );
		} );

		entry.RecordProgress( new PdmProgressEvent(
			OperationId: opId,
			OperationName: operationName,
			Kind: PdmProgressKind.Started,
			TimestampUtc: DateTimeOffset.UtcNow ) );

		Task<PdmResult<TOutcome>> task = Task.Run( async () =>
		{
			PdmResult<TOutcome> result;
			try
			{
				result = await run( progress, pause, cts.Token ).ConfigureAwait( false );
			}
			catch( OperationCanceledException )
			{
				result = PdmResult<TOutcome>.Failure( PdmErrorCode.Cancelled, "Operation cancelled." );
			}
			catch( Exception ex )
			{
				result = PdmResult<TOutcome>.Failure( PdmErrorCode.InternalError, ex.Message );
			}

			OperationJobStatus finalStatus = result.IsSuccess
				? OperationJobStatus.Completed
				: result.Error?.Code == PdmErrorCode.Cancelled
					? OperationJobStatus.Cancelled
					: OperationJobStatus.Failed;

			PdmProgressKind terminalKind = finalStatus switch
			{
				OperationJobStatus.Completed => PdmProgressKind.Completed,
				OperationJobStatus.Cancelled => PdmProgressKind.Cancelled,
				_ => PdmProgressKind.Failed,
			};

			entry.RecordProgress( new PdmProgressEvent(
				OperationId: opId,
				OperationName: operationName,
				Kind: terminalKind,
				Message: result.Error?.Message,
				TimestampUtc: DateTimeOffset.UtcNow ) );

			entry.Complete( finalStatus, result.Error, result.Value );
			pause.ResetForCompletion();
			RecordCompletedForEviction( opId );
			cts.Dispose();
			return result;
		}, CancellationToken.None );

		entry.Completion = task;
		return new OperationJobHandle<TOutcome>( opId, pause, task );
	}

	public bool TryGet( string operationId, out OperationJobSnapshot snapshot )
	{
		if( !string.IsNullOrWhiteSpace( operationId ) && _jobs.TryGetValue( operationId, out JobEntry? entry ) )
		{
			snapshot = entry.CreateSnapshot();
			return true;
		}
		snapshot = null!;
		return false;
	}

	public bool TryGet<TOutcome>( string operationId, out OperationJobSnapshot<TOutcome> snapshot )
	{
		if( !string.IsNullOrWhiteSpace( operationId ) && _jobs.TryGetValue( operationId, out JobEntry? entry ) )
		{
			OperationJobSnapshot raw = entry.CreateSnapshot();
			TOutcome? typedOutcome = raw.Outcome is TOutcome t ? t : default;
			snapshot = new OperationJobSnapshot<TOutcome>(
				raw.OperationId,
				raw.OperationName,
				raw.CallId,
				raw.CallerPrincipal,
				raw.Transport,
				raw.Status,
				raw.StartedAtUtc,
				raw.CompletedAtUtc,
				raw.LatestProgress,
				raw.Error,
				typedOutcome );
			return true;
		}
		snapshot = null!;
		return false;
	}

	public IReadOnlyList<OperationJobSnapshot> List( bool activeOnly = false )
	{
		List<OperationJobSnapshot> items = [];
		foreach( JobEntry entry in _jobs.Values )
		{
			if( activeOnly && entry.IsTerminal )
				continue;
			items.Add( entry.CreateSnapshot() );
		}
		items.Sort( static ( a, b ) => b.StartedAtUtc.CompareTo( a.StartedAtUtc ) );
		return items;
	}

	public bool Pause( string operationId )
		=> !string.IsNullOrWhiteSpace( operationId )
			&& _jobs.TryGetValue( operationId, out JobEntry? entry )
			&& entry.TryPause();

	public bool Resume( string operationId )
		=> !string.IsNullOrWhiteSpace( operationId )
			&& _jobs.TryGetValue( operationId, out JobEntry? entry )
			&& entry.TryResume();

	public bool Cancel( string operationId )
		=> !string.IsNullOrWhiteSpace( operationId )
			&& _jobs.TryGetValue( operationId, out JobEntry? entry )
			&& entry.TryCancel();

	public async Task<PdmResult<TOutcome>?> WaitAsync<TOutcome>( string operationId, CancellationToken ct = default )
	{
		if( string.IsNullOrWhiteSpace( operationId )
			|| !_jobs.TryGetValue( operationId, out JobEntry? entry )
			|| entry is not JobEntry<TOutcome> { Completion: { } task } )
		{
			return null;
		}
		return await task.WaitAsync( ct ).ConfigureAwait( false );
	}

	public IAsyncEnumerable<PdmProgressEvent> StreamProgressAsync(
		string operationId,
		int? afterIndex = null,
		CancellationToken ct = default )
	{
		if( string.IsNullOrWhiteSpace( operationId ) || !_jobs.TryGetValue( operationId, out JobEntry? entry ) )
			return EmptyStream();
		return entry.StreamAsync( afterIndex, ct );
	}

	private sealed class SyncProgress( Action<PdmProgressEvent> onReport ) : IProgress<PdmProgressEvent>
	{
		public void Report( PdmProgressEvent value ) => onReport( value );
	}

	private static async IAsyncEnumerable<PdmProgressEvent> EmptyStream()
	{
		await Task.CompletedTask;
		yield break;
	}

	private void RecordCompletedForEviction( string operationId )
	{
		lock( _evictionGate )
		{
			_completedOrder.Enqueue( operationId );
			while( _completedOrder.Count > _maxRetainedCompletedJobs && _completedOrder.TryDequeue( out string? oldestId ) )
			{
				if( _jobs.TryGetValue( oldestId, out JobEntry? candidate ) && candidate.IsTerminal )
					_jobs.TryRemove( oldestId, out _ );
			}
		}
	}

	public void Dispose()
	{
		if( _disposed )
			return;
		_disposed = true;
		foreach( JobEntry entry in _jobs.Values )
			entry.TryCancel();
	}

	public ValueTask DisposeAsync()
	{
		Dispose();
		return ValueTask.CompletedTask;
	}
}
