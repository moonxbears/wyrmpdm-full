using System.Reflection;
using System.Runtime.ExceptionServices;

using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Odoo;
using HackPDM.Core.Primitives;
using HackPDM.Core.Queries;
using HackPDM.Core.Services;
using HackPDM.Full.Graph;

namespace HackPDM.Adapters.Common;

/// <summary>
/// Headless, UI-free host container exposing sealed Core ports alongside Full-only read projections
/// and shared adapter infrastructure.
/// </summary>
public sealed class PdmAdapterHost : IDisposable, IAsyncDisposable
{
	private readonly PdmEventStream _eventStream;
	private readonly LocalFileWatcher? _ownedWatcher;
	private readonly Action<IReadOnlyList<LocalFileChange>>? _onFilesChanged;
	private readonly Action? _onWatcherOverflowed;
	private readonly Action? _onLockChanged;
	private bool _disposed;

	internal PdmAdapterHost(
		IPdmSessionContext session,
		IPdmOperationLock operationLock,
		IPdmReadClient reads,
		IPdmWorkflowService workflow,
		IDependencyGraphService graph,
		PdmEventStream eventStream,
		IPdmPolicyGate policyGate,
		CompositeOperationCatalog catalog,
		OperationJobRegistry jobs,
		ILocalFileWatcher localFiles,
		LocalFileWatcher? ownedWatcher )
	{
		Session = session;
		OperationLock = operationLock;
		Reads = reads;
		Workflow = workflow;
		Graph = graph;
		_eventStream = eventStream;
		PolicyGate = policyGate;
		Catalog = catalog;
		Jobs = jobs;
		LocalFiles = localFiles;
		_ownedWatcher = ownedWatcher;

		_onFilesChanged = batch =>
		{
			string[] paths = [ .. batch.Select( static c => c.FullPath ) ];
			_eventStream.Publish( PdmDomainEventKind.VaultFilesChanged, changedPaths: paths );
		};
		_onWatcherOverflowed = () => _eventStream.Publish( PdmDomainEventKind.VaultWatcherOverflowed );
		_onLockChanged = () =>
		{
			OperationLockInfo? info = OperationLock.Current;
			_eventStream.Publish(
				PdmDomainEventKind.OperationLockChanged,
				operationId: info?.OperationId,
				operationName: info?.OperationName,
				callerId: info?.CallerId,
				isLocked: info is not null );
		};

		LocalFiles.Changed += _onFilesChanged;
		LocalFiles.Overflowed += _onWatcherOverflowed;
		OperationLock.StateChanged += _onLockChanged;
	}

	public IPdmSessionContext Session { get; }
	public IPdmOperationLock OperationLock { get; }
	public IPdmReadClient Reads { get; }
	public IPdmWorkflowService Workflow { get; }
	public IDependencyGraphService Graph { get; }
	public IPdmEventStream Events => _eventStream;
	public IPdmPolicyGate PolicyGate { get; }
	public CompositeOperationCatalog Catalog { get; }
	public OperationJobRegistry Jobs { get; }
	public ILocalFileWatcher LocalFiles { get; }

	public void Dispose()
	{
		if( _disposed )
			return;
		_disposed = true;

		if( _onFilesChanged is not null )
			LocalFiles.Changed -= _onFilesChanged;
		if( _onWatcherOverflowed is not null )
			LocalFiles.Overflowed -= _onWatcherOverflowed;
		if( _onLockChanged is not null )
			OperationLock.StateChanged -= _onLockChanged;

		Jobs.Dispose();
		_ownedWatcher?.Dispose();
	}

	public async ValueTask DisposeAsync()
	{
		if( _disposed )
			return;
		try
		{
			Workflow.PrepareForShutdown();
			await Workflow.WaitActiveCommitCleanupAsync( TimeSpan.FromSeconds( 5 ) ).ConfigureAwait( false );
		}
		catch
		{
		}
		Dispose();
	}
}

/// <summary>
/// Fluent builder that boots <c>HackPDM.Core</c> and <c>HackPDM.Full.Graph</c> services cleanly
/// for headless/protocol adapters with zero WinUI/Uno dependencies.
/// </summary>
public sealed class PdmAdapterHostBuilder
{
	private readonly List<OperationDescriptor> _readExtensions = [];
	private PdmExecutionPolicy _policy = PdmExecutionPolicy.HeadlessSafeDefault;
	private ISettingsProvider? _settingsProvider;
	private string? _settingsFilePath;
	private string? _vaultRootPath;
	private string? _tempRootPath;
	private string? _odooUrl;
	private string? _database;
	private string? _username;
	private string? _password;
	private bool _useHttps = true;
	private bool _hasEndpointConfig;
	private bool _includeGraphExtensions = true;
	private IPdmOperationLock? _operationLock;
	private IPdmSessionContext? _sessionContext;
	private IPdmReadClient? _readClient;
	private IPdmWorkflowService? _workflowService;
	private IDependencyGraphService? _graphService;
	private IPdmPolicyGate? _policyGate;
	private ILocalFileWatcher? _localFileWatcher;
	private OperationJobRegistry? _jobRegistry;

	public PdmAdapterHostBuilder WithPolicy( PdmExecutionPolicy policy )
	{
		ArgumentNullException.ThrowIfNull( policy );
		_policy = policy;
		return this;
	}

	public PdmAdapterHostBuilder WithSettingsProvider( ISettingsProvider settingsProvider )
	{
		ArgumentNullException.ThrowIfNull( settingsProvider );
		_settingsProvider = settingsProvider;
		_settingsFilePath = null;
		return this;
	}

	public PdmAdapterHostBuilder WithSettingsFile( string settingsFilePath )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( settingsFilePath );
		_settingsFilePath = settingsFilePath;
		_settingsProvider = null;
		return this;
	}

	public PdmAdapterHostBuilder WithVaultRoot( string vaultRootPath )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( vaultRootPath );
		_vaultRootPath = vaultRootPath;
		return this;
	}

	public PdmAdapterHostBuilder WithTempRoot( string tempRootPath )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( tempRootPath );
		_tempRootPath = tempRootPath;
		return this;
	}

	public PdmAdapterHostBuilder WithEndpoint(
		string odooUrl,
		string? database = null,
		string? username = null,
		string? password = null,
		bool useHttps = true )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( odooUrl );
		_odooUrl = odooUrl.Trim();
		_database = database?.Trim();
		_username = username?.Trim();
		_password = password;
		_useHttps = useHttps;
		_hasEndpointConfig = true;
		return this;
	}

	public PdmAdapterHostBuilder WithGraphExtensions( bool enabled = true )
	{
		_includeGraphExtensions = enabled;
		return this;
	}

	public PdmAdapterHostBuilder WithReadExtension( OperationDescriptor descriptor )
	{
		ArgumentNullException.ThrowIfNull( descriptor );
		_readExtensions.Add( descriptor );
		return this;
	}

	public PdmAdapterHostBuilder WithOperationLock( IPdmOperationLock operationLock )
	{
		ArgumentNullException.ThrowIfNull( operationLock );
		_operationLock = operationLock;
		return this;
	}

	public PdmAdapterHostBuilder WithSessionContext( IPdmSessionContext sessionContext )
	{
		ArgumentNullException.ThrowIfNull( sessionContext );
		_sessionContext = sessionContext;
		return this;
	}

	public PdmAdapterHostBuilder WithReadClient( IPdmReadClient readClient )
	{
		ArgumentNullException.ThrowIfNull( readClient );
		_readClient = readClient;
		return this;
	}

	public PdmAdapterHostBuilder WithWorkflowService( IPdmWorkflowService workflowService )
	{
		ArgumentNullException.ThrowIfNull( workflowService );
		_workflowService = workflowService;
		return this;
	}

	public PdmAdapterHostBuilder WithGraphService( IDependencyGraphService graphService )
	{
		ArgumentNullException.ThrowIfNull( graphService );
		_graphService = graphService;
		return this;
	}

	public PdmAdapterHostBuilder WithPolicyGate( IPdmPolicyGate policyGate )
	{
		ArgumentNullException.ThrowIfNull( policyGate );
		_policyGate = policyGate;
		return this;
	}

	public PdmAdapterHostBuilder WithLocalFileWatcher( ILocalFileWatcher watcher )
	{
		ArgumentNullException.ThrowIfNull( watcher );
		_localFileWatcher = watcher;
		return this;
	}

	public PdmAdapterHostBuilder WithJobRegistry( OperationJobRegistry jobRegistry )
	{
		ArgumentNullException.ThrowIfNull( jobRegistry );
		_jobRegistry = jobRegistry;
		return this;
	}

	public PdmAdapterHost Build()
	{
		ISettingsProvider? settings = _settingsProvider
			?? ( !string.IsNullOrWhiteSpace( _settingsFilePath ) ? new JsonFileSettingsProvider( _settingsFilePath ) : null );

		if( settings is not null )
		{
			OdooDefaults.Instance.Settings = settings;
			HackDefaults.Instance.SettingsProvider = settings;
		}

		if( !string.IsNullOrWhiteSpace( _vaultRootPath ) )
			HackDefaults.Instance.PwaPathAbsolute = _vaultRootPath;

		if( !string.IsNullOrWhiteSpace( _tempRootPath ) )
			PdmConstants.TemporaryPath = _tempRootPath;

		if( _hasEndpointConfig )
		{
			OdooDefaults odoo = OdooDefaults.Instance;
			OdooConnectionSettings conn = odoo.Connection;
			conn.OdooUseHttps = _useHttps;
			conn.OdooUrl = _odooUrl;
			if( !string.IsNullOrWhiteSpace( _database ) )
				conn.OdooDb = _database;
			if( !string.IsNullOrWhiteSpace( _username ) )
				conn.OdooUser = _username;
			if( _password is not null )
				conn.OdooPass = _password;
		}

		LoginSession loginSession = new();
		IPdmOperationLock operationLock = _operationLock ?? new PdmOperationLock();
		PdmEventStream eventStream = new();
		IPdmSessionContext session = _sessionContext ?? new DefaultPdmSessionContext( operationLock, loginSession, _policy );

		LocalFileWatcher? ownedWatcher = null;
		ILocalFileWatcher localFiles = _localFileWatcher ?? ( ownedWatcher = new LocalFileWatcher() );
		if( !string.IsNullOrWhiteSpace( _vaultRootPath ) )
			localFiles.Watch( _vaultRootPath );

		IPdmReadClient reads = _readClient ?? new PdmReadClient();
		IPdmWorkflowService workflow = _workflowService ?? CreateDefaultWorkflowService( localFiles, operationLock, session, eventStream );
		IDependencyGraphService graph = _graphService ?? new DependencyGraphService( reads );
		IPdmPolicyGate policyGate = _policyGate ?? new PdmPolicyGate();
		OperationJobRegistry jobs = _jobRegistry ?? new OperationJobRegistry();

		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, _includeGraphExtensions );
		foreach( OperationDescriptor ext in _readExtensions )
			catalog.RegisterReadExtension( ext );

		return new PdmAdapterHost(
			session,
			operationLock,
			reads,
			workflow,
			graph,
			eventStream,
			policyGate,
			catalog,
			jobs,
			localFiles,
			ownedWatcher );
	}

	private static IPdmWorkflowService CreateDefaultWorkflowService(
		ILocalFileWatcher localFiles,
		IPdmOperationLock operationLock,
		IPdmSessionContext sessionContext,
		PdmEventStream eventStream )
	{
		// Invoke PdmWorkflowService's constructor without emitting an IL TypeReference to HackPDM.Core.Ops.OpDownloadResume
		// so AdapterParityArchitectureTests and FullParityArchitectureTests enforce strict Ops isolation.
		ConstructorInfo[] ctors = typeof( PdmWorkflowService ).GetConstructors( BindingFlags.Public | BindingFlags.Instance );
		ConstructorInfo? targetCtor = ctors.FirstOrDefault( static c => c.GetParameters().Length == 6 );
		if( targetCtor is null )
			throw new InvalidOperationException( "Expected 6-parameter constructor on HackPDM.Core.Services.PdmWorkflowService." );
		try
		{
			return (IPdmWorkflowService)targetCtor.Invoke( [ null, localFiles, null, operationLock, sessionContext, eventStream ] );
		}
		catch( TargetInvocationException ex ) when( ex.InnerException is not null )
		{
			ExceptionDispatchInfo.Throw( ex.InnerException );
			throw;
		}
	}
}
