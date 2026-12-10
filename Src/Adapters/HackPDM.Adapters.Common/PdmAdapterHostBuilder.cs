using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Odoo;
using HackPDM.Core.Pdm;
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
		IPdmPolicyEvaluatorRegistry policyEvaluators,
		IPdmPolicyGate policyGate,
		IPdmCallContextAccessor callContext,
		IPdmWorkflowInterceptorRegistry workflowInterceptors,
		IPdmReadInterceptorRegistry readInterceptors,
		IDocumentParserRegistry documentParsers,
		IWatcherNoiseFilterRegistry watcherNoiseFilters,
		IPreviewValidatorRegistry previewValidators,
		CompositeOperationCatalog catalog,
		OperationJobRegistry jobs,
		ILocalFileWatcher localFiles,
		LocalFileWatcher? ownedWatcher )
	{
		this.Session = session;
		this.OperationLock = operationLock;
		this.Reads = reads;
		this.Workflow = workflow;
		this.Graph = graph;
		this._eventStream = eventStream;
		this.PolicyEvaluators = policyEvaluators;
		this.PolicyGate = policyGate;
		this.CallContext = callContext;
		this.WorkflowInterceptors = workflowInterceptors;
		this.ReadInterceptors = readInterceptors;
		this.DocumentParsers = documentParsers;
		this.WatcherNoiseFilters = watcherNoiseFilters;
		this.PreviewValidators = previewValidators;
		this.Catalog = catalog;
		this.Jobs = jobs;
		this.LocalFiles = localFiles;
		this._ownedWatcher = ownedWatcher;

		this._onFilesChanged = batch => {
			string[] paths = [ .. batch.Select( static c => c.FullPath ) ];
			this._eventStream.Publish( PdmDomainEventKind.VaultFilesChanged, changedPaths: paths );
		};
		this._onWatcherOverflowed = () => this._eventStream.Publish( PdmDomainEventKind.VaultWatcherOverflowed );
		this._onLockChanged = () => {
			OperationLockInfo? info = this.OperationLock.Current;
			this._eventStream.Publish(
				PdmDomainEventKind.OperationLockChanged,
				operationId: info?.OperationId,
				operationName: info?.OperationName,
				callerId: info?.CallerId,
				isLocked: info is not null );
		};

		this.LocalFiles.Changed += this._onFilesChanged;
		this.LocalFiles.Overflowed += this._onWatcherOverflowed;
		this.OperationLock.StateChanged += this._onLockChanged;
	}

	public IPdmSessionContext Session { get; }
	public IPdmOperationLock OperationLock { get; }
	public IPdmReadClient Reads { get; }
	public IPdmWorkflowService Workflow { get; }
	public IDependencyGraphService Graph { get; }
	public IPdmEventStream Events => this._eventStream;
	public IPdmPolicyEvaluatorRegistry PolicyEvaluators { get; }
	public IPdmPolicyGate PolicyGate { get; }
	public IPdmCallContextAccessor CallContext { get; }
	public IPdmWorkflowInterceptorRegistry WorkflowInterceptors { get; }
	public IPdmReadInterceptorRegistry ReadInterceptors { get; }
	public IDocumentParserRegistry DocumentParsers { get; }
	public IWatcherNoiseFilterRegistry WatcherNoiseFilters { get; }
	public IPreviewValidatorRegistry PreviewValidators { get; }
	public CompositeOperationCatalog Catalog { get; }
	public OperationJobRegistry Jobs { get; }
	public ILocalFileWatcher LocalFiles { get; }

	public void Dispose()
	{
		if( this._disposed ) {
			return;
		}
		this._disposed = true;

		if( this._onFilesChanged is not null ) {
			this.LocalFiles.Changed -= this._onFilesChanged;
		}
		if( this._onWatcherOverflowed is not null ) {
			this.LocalFiles.Overflowed -= this._onWatcherOverflowed;
		}
		if( this._onLockChanged is not null ) {
			this.OperationLock.StateChanged -= this._onLockChanged;
		}

		this.Jobs.Dispose();
		this._ownedWatcher?.Dispose();
		this._eventStream.Dispose();
	}

	public async ValueTask DisposeAsync()
	{
		if( this._disposed ) {
			return;
		}
		try {
			this.Workflow.PrepareForShutdown();
			await this.Workflow.WaitActiveCommitCleanupAsync( TimeSpan.FromSeconds( 5 ) ).ConfigureAwait( false );
		} catch( Exception ex ) {
			HackLogger.Warn( "Adapters", $"Adapter host shutdown cleanup failed: {ex.Message}", ex );
		}
		this.Dispose();
	}
}

/// <summary>
/// Fluent builder that boots <c>HackPDM.Core</c> and <c>HackPDM.Full.Graph</c> services cleanly
/// for headless/protocol adapters with zero WinUI/Uno dependencies.
/// </summary>
public sealed class PdmAdapterHostBuilder
{
	private readonly List<OperationDescriptor> _readExtensions = [];
	private readonly List<IPdmPolicyEvaluator> _policyEvaluators = [];
	private readonly List<IPdmWorkflowInterceptor> _workflowInterceptors = [];
	private readonly List<IPdmReadInterceptor> _readInterceptors = [];
	private readonly List<IDocumentMetadataParser> _documentParsers = [];
	private readonly List<IWatcherNoiseFilter> _watcherNoiseFilters = [];
	private readonly List<IPreviewValidator> _previewValidators = [];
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
	private IPdmPolicyEvaluatorRegistry? _policyEvaluatorRegistry;
	private IPdmPolicyGate? _policyGate;
	private IPdmCallContextAccessor? _callContextAccessor;
	private ILocalFileWatcher? _localFileWatcher;
	private OperationJobRegistry? _jobRegistry;

	public PdmAdapterHostBuilder WithPolicy( PdmExecutionPolicy policy )
	{
		ArgumentNullException.ThrowIfNull( policy );
		this._policy = policy;
		return this;
	}

	public PdmAdapterHostBuilder WithSettingsProvider( ISettingsProvider settingsProvider )
	{
		ArgumentNullException.ThrowIfNull( settingsProvider );
		this._settingsProvider = settingsProvider;
		this._settingsFilePath = null;
		return this;
	}

	public PdmAdapterHostBuilder WithSettingsFile( string settingsFilePath )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( settingsFilePath );
		this._settingsFilePath = settingsFilePath;
		this._settingsProvider = null;
		return this;
	}

	public PdmAdapterHostBuilder WithVaultRoot( string vaultRootPath )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( vaultRootPath );
		this._vaultRootPath = vaultRootPath;
		return this;
	}

	public PdmAdapterHostBuilder WithTempRoot( string tempRootPath )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( tempRootPath );
		this._tempRootPath = tempRootPath;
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
		this._odooUrl = odooUrl.Trim();
		this._database = database?.Trim();
		this._username = username?.Trim();
		this._password = password;
		this._useHttps = useHttps;
		this._hasEndpointConfig = true;
		return this;
	}

	public PdmAdapterHostBuilder WithGraphExtensions( bool enabled = true )
	{
		this._includeGraphExtensions = enabled;
		return this;
	}

	public PdmAdapterHostBuilder WithReadExtension( OperationDescriptor descriptor )
	{
		ArgumentNullException.ThrowIfNull( descriptor );
		this._readExtensions.Add( descriptor );
		return this;
	}

	public PdmAdapterHostBuilder WithOperationLock( IPdmOperationLock operationLock )
	{
		ArgumentNullException.ThrowIfNull( operationLock );
		this._operationLock = operationLock;
		return this;
	}

	public PdmAdapterHostBuilder WithSessionContext( IPdmSessionContext sessionContext )
	{
		ArgumentNullException.ThrowIfNull( sessionContext );
		this._sessionContext = sessionContext;
		return this;
	}

	public PdmAdapterHostBuilder WithReadClient( IPdmReadClient readClient )
	{
		ArgumentNullException.ThrowIfNull( readClient );
		this._readClient = readClient;
		return this;
	}

	public PdmAdapterHostBuilder WithWorkflowService( IPdmWorkflowService workflowService )
	{
		ArgumentNullException.ThrowIfNull( workflowService );
		this._workflowService = workflowService;
		return this;
	}

	public PdmAdapterHostBuilder WithGraphService( IDependencyGraphService graphService )
	{
		ArgumentNullException.ThrowIfNull( graphService );
		this._graphService = graphService;
		return this;
	}

	public PdmAdapterHostBuilder WithPolicyEvaluatorRegistry( IPdmPolicyEvaluatorRegistry registry )
	{
		ArgumentNullException.ThrowIfNull( registry );
		this._policyEvaluatorRegistry = registry;
		return this;
	}

	public PdmAdapterHostBuilder WithPolicyEvaluator( IPdmPolicyEvaluator evaluator )
	{
		ArgumentNullException.ThrowIfNull( evaluator );
		this._policyEvaluators.Add( evaluator );
		return this;
	}

	public PdmAdapterHostBuilder WithPolicyGate( IPdmPolicyGate policyGate )
	{
		ArgumentNullException.ThrowIfNull( policyGate );
		this._policyGate = policyGate;
		return this;
	}

	public PdmAdapterHostBuilder WithCallContextAccessor( IPdmCallContextAccessor callContextAccessor )
	{
		ArgumentNullException.ThrowIfNull( callContextAccessor );
		this._callContextAccessor = callContextAccessor;
		return this;
	}

	public PdmAdapterHostBuilder WithWorkflowInterceptor( IPdmWorkflowInterceptor interceptor )
	{
		ArgumentNullException.ThrowIfNull( interceptor );
		this._workflowInterceptors.Add( interceptor );
		return this;
	}

	public PdmAdapterHostBuilder WithReadInterceptor( IPdmReadInterceptor interceptor )
	{
		ArgumentNullException.ThrowIfNull( interceptor );
		this._readInterceptors.Add( interceptor );
		return this;
	}

	public PdmAdapterHostBuilder WithDocumentParser( IDocumentMetadataParser parser )
	{
		ArgumentNullException.ThrowIfNull( parser );
		this._documentParsers.Add( parser );
		return this;
	}

	public PdmAdapterHostBuilder WithWatcherNoiseFilter( IWatcherNoiseFilter filter )
	{
		ArgumentNullException.ThrowIfNull( filter );
		this._watcherNoiseFilters.Add( filter );
		return this;
	}

	public PdmAdapterHostBuilder WithPreviewValidator( IPreviewValidator validator )
	{
		ArgumentNullException.ThrowIfNull( validator );
		this._previewValidators.Add( validator );
		return this;
	}

	public PdmAdapterHostBuilder WithLocalFileWatcher( ILocalFileWatcher watcher )
	{
		ArgumentNullException.ThrowIfNull( watcher );
		this._localFileWatcher = watcher;
		return this;
	}

	public PdmAdapterHostBuilder WithJobRegistry( OperationJobRegistry jobRegistry )
	{
		ArgumentNullException.ThrowIfNull( jobRegistry );
		this._jobRegistry = jobRegistry;
		return this;
	}

	public PdmAdapterHost Build()
	{
		this.ApplyHostEnvironmentDefaults();

		LoginSession loginSession = new();
		IPdmOperationLock operationLock = this._operationLock ?? new PdmOperationLock();
		PdmEventStream eventStream = new();
		IPdmSessionContext session = this._sessionContext ?? new DefaultPdmSessionContext( operationLock, loginSession, this._policy );

		IPdmPolicyEvaluatorRegistry policyEvaluators = this._policyEvaluatorRegistry ?? new PdmPolicyEvaluatorRegistry();
		for( int i = 0; i < this._policyEvaluators.Count; i++ ) {
			policyEvaluators.Add( this._policyEvaluators[ i ] );
		}

		IPdmPolicyGate policyGate = this._policyGate ?? new PdmPolicyGate( policyEvaluators );
		IPdmCallContextAccessor callContextAccessor = this._callContextAccessor ?? new PdmCallContextAccessor();

		PdmWorkflowInterceptorRegistry workflowInterceptors = new();
		for( int i = 0; i < this._workflowInterceptors.Count; i++ ) {
			workflowInterceptors.Add( this._workflowInterceptors[ i ] );
		}

		PdmReadInterceptorRegistry readInterceptors = new();
		for( int i = 0; i < this._readInterceptors.Count; i++ ) {
			readInterceptors.Add( this._readInterceptors[ i ] );
		}

		DocumentParserRegistry documentParsers = new();
		for( int i = 0; i < this._documentParsers.Count; i++ ) {
			documentParsers.Add( this._documentParsers[ i ] );
		}

		WatcherNoiseFilterRegistry watcherNoiseFilters = new();
		for( int i = 0; i < this._watcherNoiseFilters.Count; i++ ) {
			watcherNoiseFilters.Add( this._watcherNoiseFilters[ i ] );
		}

		PreviewValidatorRegistry previewValidators = new();
		for( int i = 0; i < this._previewValidators.Count; i++ ) {
			previewValidators.Add( this._previewValidators[ i ] );
		}

		LocalFileWatcher? ownedWatcher = null;
		ILocalFileWatcher localFiles = this._localFileWatcher ?? ( ownedWatcher = new LocalFileWatcher( watcherNoiseFilters ) );
		if( !string.IsNullOrWhiteSpace( this._vaultRootPath ) ) {
			localFiles.Watch( this._vaultRootPath );
		}

		IPdmReadClient reads = this._readClient ?? new PdmReadClient(
			queryDetails: new QueryEntryDetails( documentParsers ),
			readInterceptors: readInterceptors,
			callContextAccessor: callContextAccessor );
		IPdmWorkflowService workflow = this._workflowService ?? CreateDefaultWorkflowService(
			localFiles,
			operationLock,
			session,
			eventStream,
			policyGate,
			callContextAccessor,
			workflowInterceptors,
			previewValidators,
			documentParsers );
		IDependencyGraphService graph = this._graphService ?? new DependencyGraphService( reads );
		OperationJobRegistry jobs = this._jobRegistry ?? new OperationJobRegistry();

		ExtensibleOperationCatalog extensibleCatalog = new( CoreOperationCatalog.Instance );
		CompositeOperationCatalog catalog = new( extensibleCatalog, this._includeGraphExtensions );
		for( int i = 0; i < this._readExtensions.Count; i++ ) {
			catalog.RegisterReadExtension( this._readExtensions[ i ] );
		}

		return new PdmAdapterHost(
			session,
			operationLock,
			reads,
			workflow,
			graph,
			eventStream,
			policyEvaluators,
			policyGate,
			callContextAccessor,
			workflowInterceptors,
			readInterceptors,
			documentParsers,
			watcherNoiseFilters,
			previewValidators,
			catalog,
			jobs,
			localFiles,
			ownedWatcher );
	}

	private void ApplyHostEnvironmentDefaults()
	{
		ISettingsProvider? settings = this._settingsProvider
			?? ( !string.IsNullOrWhiteSpace( this._settingsFilePath ) ? new JsonFileSettingsProvider( this._settingsFilePath ) : null );

		if( settings is not null ) {
			OdooDefaults.Instance.Settings = settings;
			HackDefaults.Instance.SettingsProvider = settings;
		}

		if( !string.IsNullOrWhiteSpace( this._vaultRootPath ) ) {
			HackDefaults.Instance.PwaPathAbsolute = this._vaultRootPath;
		}

		if( !string.IsNullOrWhiteSpace( this._tempRootPath ) ) {
			PdmConstants.TemporaryPath = this._tempRootPath;
		}

		if( this._hasEndpointConfig ) {
			OdooDefaults odoo = OdooDefaults.Instance;
			OdooConnectionSettings conn = odoo.Connection;
			conn.OdooUseHttps = this._useHttps;
			conn.OdooUrl = this._odooUrl;
			if( !string.IsNullOrWhiteSpace( this._database ) ) {
				conn.OdooDb = this._database;
			}
			if( !string.IsNullOrWhiteSpace( this._username ) ) {
				conn.OdooUser = this._username;
			}
			if( this._password is not null ) {
				conn.OdooPass = this._password;
			}
		}
	}

	private static IPdmWorkflowService CreateDefaultWorkflowService(
		ILocalFileWatcher localFiles,
		IPdmOperationLock operationLock,
		IPdmSessionContext sessionContext,
		PdmEventStream eventStream,
		IPdmPolicyGate policyGate,
		IPdmCallContextAccessor callContextAccessor,
		IPdmWorkflowInterceptorRegistry workflowInterceptors,
		IPreviewValidatorRegistry previewValidators,
		IDocumentParserRegistry documentParsers )
	{
		return PdmWorkflowService.Create(
			reporter: null,
			localFiles: localFiles,
			operationLock: operationLock,
			sessionContext: sessionContext,
			eventStream: eventStream,
			policyGate: policyGate,
			callContextAccessor: callContextAccessor,
			workflowInterceptors: workflowInterceptors,
			previewValidators: previewValidators,
			documentParsers: documentParsers );
	}
}