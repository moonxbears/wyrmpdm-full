using System.Security.Cryptography;

namespace HackPDM.Adapters.AutomationBridge.Tests.TestHelpers;

[CollectionDefinition( Name, DisableParallelization = true )]
public sealed class SharedStateCollection
{
	public const string Name = "Automation bridge process-wide state";
}

internal sealed class TempDir : IDisposable
{
	public string Path { get; }

	public TempDir( string prefix = "test", bool create = true )
	{
		Path = System.IO.Path.Combine( System.IO.Path.GetTempPath(), $"hackpdm-{prefix}-{Guid.NewGuid():N}" );
		if( create )
			Directory.CreateDirectory( Path );
	}

	public string Combine( params string[] segments ) => System.IO.Path.Combine( [ Path, .. segments ] );

	public string WriteText( string relativePath, string content )
	{
		string full = Combine( relativePath.Split( '/', '\\' ) );
		Directory.CreateDirectory( System.IO.Path.GetDirectoryName( full )! );
		File.WriteAllText( full, content );
		return full;
	}

	public void Dispose()
	{
		TestKit.TryIgnore( () => {
			if( Directory.Exists( Path ) )
				Directory.Delete( Path, recursive: true );
		} );
	}
}

internal sealed class PwaScope : IDisposable
{
	private readonly ISettingsProvider? _previousSettings = HackDefaults.Instance.SettingsProvider;
	private readonly string _previousRelative = HackDefaults.Instance.PwaPathRelative;
	private readonly TempDir? _ownedRoot;

	public string Absolute { get; }
	public string Relative { get; }

	public PwaScope( bool create = false )
	{
		_ownedRoot = new TempDir( "auto-pwa", create: false );
		Absolute = _ownedRoot.Combine( "PWA" );
		if( create )
			Directory.CreateDirectory( Absolute );
		Relative = Path.GetFileName( Absolute );
		HackDefaults.Instance.SettingsProvider = new InMemorySettingsProvider();
		HackDefaults.Instance.PwaPathAbsolute = Absolute;
		HackDefaults.Instance.PwaPathRelative = Relative;
	}

	public void Dispose()
	{
		HackDefaults.Instance.SettingsProvider = _previousSettings;
		HackDefaults.Instance.PwaPathRelative = _previousRelative;
		_ownedRoot?.Dispose();
	}
}

internal static class TestKit
{
	public static readonly TimeSpan Timeout = TimeSpan.FromSeconds( 5 );
	public static readonly CancellationToken Canceled = new( canceled: true );
	public static readonly byte[] PngHeader = [ 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A ];

	public static TaskCompletionSource Tcs() => new( TaskCreationOptions.RunContinuationsAsynchronously );
	public static Task Wait5s( this Task task ) => task.WaitAsync( Timeout );
	public static Task<T> Wait5s<T>( this Task<T> task ) => task.WaitAsync( Timeout );

	public static bool TryIgnore( Action action )
	{
		try {
			action();
			return true;
		} catch {
			return false;
		}
	}

	public static IDisposable WithEnvVar( string name, string? value )
	{
		string? previous = Environment.GetEnvironmentVariable( name );
		Environment.SetEnvironmentVariable( name, value );
		return new CallbackDisposable( () => Environment.SetEnvironmentVariable( name, previous ) );
	}

	public static async Task<IAsyncDisposable> HoldLockAsync( PdmOperationLock opLock, string operationName )
	{
		TaskCompletionSource locked = Tcs();
		TaskCompletionSource release = Tcs();
		Task holder;
		using( ExecutionContext.SuppressFlow() ) {
			holder = Task.Run( async () => {
				using IDisposable lease = opLock.AcquireOrThrow( operationName );
				locked.TrySetResult();
				await release.Task;
			} );
		}
		await locked.Task.Wait5s();
		return new AsyncCallbackDisposable( async () => {
			release.TrySetResult();
			await holder.Wait5s();
		} );
	}

	private sealed class CallbackDisposable( Action onDispose ) : IDisposable
	{
		public void Dispose() => onDispose();
	}

	private sealed class AsyncCallbackDisposable( Func<Task> onDispose ) : IAsyncDisposable
	{
		public async ValueTask DisposeAsync() => await onDispose();
	}
}

internal sealed class InMemorySettingsProvider : ISettingsProvider
{
	private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object?> _values = new();

	public T? Get<T>( string key, T? defaultValue = default )
		=> _values.TryGetValue( key, out object? v ) && v is T t ? t : defaultValue;

	public void Set<T>( string key, T value )
	{
		if( value is null )
			_values.TryRemove( key, out _ );
		else
			_values[ key ] = value;
	}

	public bool Contains( string key ) => _values.ContainsKey( key );
	public void Remove( string key ) => _values.TryRemove( key, out _ );
}

internal class FakeReadOnlyGateway : System.Reflection.DispatchProxy
{
	internal FakeReadClient? State { get; set; }

	protected override object? Invoke( System.Reflection.MethodInfo? targetMethod, object?[]? args )
	{
		if( this.State?.GatewayHandler is { } handler
			&& args is [ string model, string method, IReadOnlyList<object?> callArgs, .. ] ) {
			return Task.FromResult( PdmResult<JsonElement>.Success( handler( model, method, callArgs ) ) );
		}
		return Task.FromResult( PdmResult<JsonElement>.Success( JsonSerializer.SerializeToElement( Array.Empty<object>() ) ) );
	}
}

internal class WorkflowDispatchProxy : System.Reflection.DispatchProxy
{
	internal FakeWorkflowService State { get; set; } = null!;

	private static readonly System.Reflection.MethodInfo RunTypedMethod =
		typeof( WorkflowDispatchProxy ).GetMethod( nameof( RunTypedAsync ), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic )!;

	private static async Task<PdmResult<T>> RunTypedAsync<T>( FakeWorkflowService state, object? value, CancellationToken ct )
	{
		await state.WaitGateAsync( ct ).ConfigureAwait( false );
		return PdmResult<T>.Success( ( T )value! );
	}

	protected override object? Invoke( System.Reflection.MethodInfo? targetMethod, object?[]? args )
	{
		string name = targetMethod!.Name;
		if( !name.StartsWith( "get_", StringComparison.Ordinal ) )
			State.InvokedMethods.Add( name );
		if( name == "get_OperationLock" )
			return State.OperationLock;
		if( name == "get_HasActiveCommit" )
			return false;
		if( name == nameof( IPdmWorkflowService.PrepareForShutdown ) )
			return true;
		if( name == nameof( IPdmWorkflowService.WaitActiveCommitCleanupAsync ) )
			return Task.CompletedTask;

		CancellationToken ct = args is { Length: > 0 } && args[ ^1 ] is CancellationToken t ? t : default;
		if( targetMethod.ReturnType == typeof( Task<PdmResult> ) )
			return State.RunVoidResultAsync( ct );

		Type resultType = targetMethod.ReturnType.GetGenericArguments()[ 0 ];
		Type valueType = resultType.GetGenericArguments()[ 0 ];
		object value = valueType.Name switch
		{
			nameof( SessionStatusDto ) => new SessionStatusDto( true, 1, "test", "db", "https://localhost", 1, "node", 1, @"C:\vault", @"C:\temp" ),
			nameof( GetLatestPlanDto ) => new GetLatestPlanDto( "d", null, false, [], [], [], [], 0 ),
			nameof( DownloadOutcomeDto ) => new DownloadOutcomeDto( 0, 0, 0, 0, false, [] ),
			nameof( CheckoutPlanDto ) => new CheckoutPlanDto( "d", [], [], [], [], [] ),
			nameof( CheckoutOutcomeDto ) => new CheckoutOutcomeDto( [], 0, 0, 0 ),
			nameof( UnCheckoutPlanDto ) => new UnCheckoutPlanDto( "d", [], [], [] ),
			nameof( UnCheckoutOutcomeDto ) => new UnCheckoutOutcomeDto( [], 0, 0 ),
			nameof( CommitPlanDto ) => new CommitPlanDto( "d", [], [], [], [], 0 ),
			nameof( CommitOutcomeDto ) => new CommitOutcomeDto( 0, 0, 0, 0, 0, [] ),
			nameof( DeletePlanDto ) => new DeletePlanDto( "d", [], [] ),
			nameof( DeleteOutcomeDto ) => new DeleteOutcomeDto( [], 0 ),
			nameof( RestorePlanDto ) => new RestorePlanDto( "d", [], null, false ),
			nameof( RestoreOutcomeDto ) => new RestoreOutcomeDto( [], 0 ),
			nameof( PermanentDeletePlanDto ) => new PermanentDeletePlanDto( "d", [], RequiresAdmin: true, CurrentUserIsAdmin: State.WaitOnGate ),
			nameof( VersionDownloadPlanDto ) => new VersionDownloadPlanDto( "d", [], DownloadTargetKind.WorkingFolder, [], [], 0 ),
			nameof( PreviewUploadOutcomeDto ) => new PreviewUploadOutcomeDto( 1, true, 0 ),
			nameof( LocalDeletePlanDto ) => new LocalDeletePlanDto( "d", [], [] ),
			nameof( LocalDeleteOutcomeDto ) => new LocalDeleteOutcomeDto( [], 0 ),
			_ => throw new NotSupportedException( valueType.FullName ),
		};
		return RunTypedMethod.MakeGenericMethod( valueType ).Invoke( null, [ State, value, ct ] );
	}
}

internal sealed class FakeWorkflowService
{
	public bool WaitOnGate { get; }
	public IPdmOperationLock OperationLock { get; }
	public bool ThrowInternalCancel { get; set; }
	public TaskCompletionSource Entered { get; } = TestKit.Tcs();
	public TaskCompletionSource Gate { get; } = TestKit.Tcs();
	public List<string> InvokedMethods { get; } = [];
	public IPdmWorkflowService Service { get; }

	public FakeWorkflowService( bool waitOnGate = false, PdmOperationLock? operationLock = null )
	{
		WaitOnGate = waitOnGate;
		OperationLock = operationLock ?? new PdmOperationLock();
		IPdmWorkflowService proxy = System.Reflection.DispatchProxy.Create<IPdmWorkflowService, WorkflowDispatchProxy>();
		( ( WorkflowDispatchProxy )( object )proxy ).State = this;
		Service = proxy;
	}

	internal async Task WaitGateAsync( CancellationToken token = default )
	{
		if( !WaitOnGate )
			return;
		token.ThrowIfCancellationRequested();
		Entered.TrySetResult();
		if( ThrowInternalCancel )
			throw new OperationCanceledException( "user clicked cancel" );
		await Gate.Task.WaitAsync( token );
	}

	internal async Task<PdmResult> RunVoidResultAsync( CancellationToken token = default )
	{
		await WaitGateAsync( token );
		return PdmResult.Success();
	}
}

internal class ReadDispatchProxy : System.Reflection.DispatchProxy
{
	internal FakeReadClient State { get; set; } = null!;

	private static readonly System.Reflection.MethodInfo RunTypedMethod =
		typeof( ReadDispatchProxy ).GetMethod( nameof( RunTypedAsync ), System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic )!;

	private static async Task<PdmResult<T>> RunTypedAsync<T>( FakeReadClient state, object? value, CancellationToken ct )
	{
		await state.WaitGateAsync( ct ).ConfigureAwait( false );
		return PdmResult<T>.Success( ( T )value! );
	}

	protected override object? Invoke( System.Reflection.MethodInfo? targetMethod, object?[]? args )
	{
		string name = targetMethod!.Name;
		if( name == "get_ReadOnlyGateway" )
			return State.ReadOnlyGateway;

		CancellationToken ct = args is { Length: > 0 } && args[ ^1 ] is CancellationToken t ? t : default;
		Type resultType = targetMethod.ReturnType.GetGenericArguments()[ 0 ];
		Type valueType = resultType.GetGenericArguments()[ 0 ];
		object? value = name switch
		{
			nameof( IPdmReadClient.ProbeServerAsync ) => new ServerProbeDto( ( (ProbeServerQuery)args![ 0 ]! ).Url, true, "16.0", 2 ),
			nameof( IPdmReadClient.GetSessionStatusAsync ) => new SessionStatusDto( true, 1, "test", "db", "https://localhost", 1, "node", 1, HackDefaults.Instance.PwaPathAbsolute, PdmConstants.TemporaryPath ),
			nameof( IPdmReadClient.GetLookupTablesAsync ) => new LookupTablesDto( [], [], [], [] ),
			nameof( IPdmReadClient.IsCurrentUserPdmAdminAsync ) => State.WaitOnGate,
			nameof( IPdmReadClient.GetDirectoryTreeAsync ) => new DirectoryTreeNodeDto( 1, "root", "root", null, 0, [] ),
			nameof( IPdmReadClient.GetDirectoryEntryIdsAsync ) => (IReadOnlyList<int>)( State.WaitOnGate ? [ 1, 2 ] : [] ),
			nameof( IPdmReadClient.ListDirectoryEntriesAsync ) => new EntryListPageDto( [], 0, 0, 0 ),
			nameof( IPdmReadClient.GetVersionsBatchAsync ) => new Dictionary<int, VersionDetailDto>(),
			nameof( IPdmReadClient.GetEntryDetailsBatchAsync ) => new Dictionary<int, EntryDetailsBundleDto>(),
			nameof( IPdmReadClient.SearchEntriesAsync ) => State.SearchHandler?.Invoke( (SearchEntriesQuery)args![ 0 ]! ) ?? new SearchResultsDto( [], 0, false ),
			nameof( IPdmReadClient.OpenVersionContentStreamAsync ) => new VersionContentStream( ( (ReadVersionContentQuery)args![ 0 ]! ).VersionId, "file.bin", 0, null, Stream.Null ),
			_ => CreateDefaultValue( valueType ),
		};
		return RunTypedMethod.MakeGenericMethod( valueType ).Invoke( null, [ State, value, ct ] );
	}

	private static object? CreateDefaultValue( Type valueType )
	{
		if( valueType.IsGenericType && valueType.GetGenericTypeDefinition() == typeof( IReadOnlyList<> ) )
			return Array.CreateInstance( valueType.GetGenericArguments()[ 0 ], 0 );
		return null;
	}
}

internal sealed class FakeReadClient
{
	public bool WaitOnGate { get; }
	public TaskCompletionSource Entered { get; } = TestKit.Tcs();
	public TaskCompletionSource Gate { get; } = TestKit.Tcs();
	public IOdooReadOnlyGateway ReadOnlyGateway { get; }
	public Func<SearchEntriesQuery, SearchResultsDto>? SearchHandler { get; set; }
	public Func<string, string, IReadOnlyList<object?>, JsonElement>? GatewayHandler { get; set; }
	public IPdmReadClient Service { get; }

	public FakeReadClient( bool waitOnGate = false )
	{
		this.WaitOnGate = waitOnGate;
		IOdooReadOnlyGateway gateway = System.Reflection.DispatchProxy.Create<IOdooReadOnlyGateway, FakeReadOnlyGateway>();
		( ( FakeReadOnlyGateway )( object )gateway ).State = this;
		this.ReadOnlyGateway = gateway;

		IPdmReadClient proxy = System.Reflection.DispatchProxy.Create<IPdmReadClient, ReadDispatchProxy>();
		( ( ReadDispatchProxy )( object )proxy ).State = this;
		this.Service = proxy;
	}

	internal async Task WaitGateAsync( CancellationToken ct )
	{
		if( !WaitOnGate )
			return;
		ct.ThrowIfCancellationRequested();
		Entered.TrySetResult();
		await Gate.Task.WaitAsync( ct );
	}
}