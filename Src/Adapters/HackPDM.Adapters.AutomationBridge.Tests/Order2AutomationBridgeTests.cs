using System.Reflection;
using System.Runtime.CompilerServices;

using Microsoft.UI.Xaml;

namespace HackPDM.Adapters.AutomationBridge.Tests;

public sealed class Order2PluginStub : IAutomationPlugin
{
	public static int InitializeCount;
	public string Name => "Order2TestPlugin";

	public void Initialize( AutomationPluginContext context )
	{
		Interlocked.Increment( ref InitializeCount );
		context.Registry.Register(
			"plugin.ping", "Plugin Ping", "Registered by test plugin", null, AutomationHints.ReadOnly,
			( _, _ ) => new { plugin = Name } );
	}
}

[Collection( SharedStateCollection.Name )]
public class Order2AutomationBridgeTests
{
	[Fact]
	public async Task P2_9_AutomationOptions_FromEnvironment_ValidatesAndLogsWarnings_AndManagesDiscovery()
	{
		using TempDir logDir = new( "opt-logs" );
		using TempDir discoveryDir = new( "opt-disc" );
		HackLogger.Configure( logDirectory: logDir.Path, minimumLevel: HackLogLevel.Warning );
		try {
			using IDisposable _1 = TestKit.WithEnvVar( AutomationOptions.EnabledVariable, "not-a-bool" );
			using IDisposable _2 = TestKit.WithEnvVar( AutomationOptions.PipeVariable, "bad/pipe\\name" );
			using IDisposable _3 = TestKit.WithEnvVar( AutomationOptions.TokenVariable, "short" );
			using IDisposable _4 = TestKit.WithEnvVar( AutomationOptions.ReadOnlyVariable, "true" );
			using IDisposable _5 = TestKit.WithEnvVar( AutomationOptions.NoDestructiveVariable, "1" );
			using IDisposable _6 = TestKit.WithEnvVar( AutomationOptions.DenyVariable, "pdm.delete, ui.act ; files.open" );

			AutomationOptions invalidFallback = AutomationOptions.FromEnvironment();
			Assert.False( invalidFallback.BridgeEnabled );
			Assert.Equal( AutomationOptions.DefaultPipeName(), invalidFallback.PipeName );
			Assert.Equal( 64, invalidFallback.Token.Length );
			Assert.True( invalidFallback.Policy.ReadOnly );
			Assert.False( invalidFallback.Policy.AllowDestructive );
			Assert.True( invalidFallback.Policy.Denied.Contains( "PDM.DELETE" ) );
			Assert.True( invalidFallback.Policy.Denied.Contains( "ui.act" ) );
			Assert.True( invalidFallback.Policy.Denied.Contains( "files.open" ) );

			using IDisposable _7 = TestKit.WithEnvVar( AutomationOptions.EnabledVariable, "yes" );
			using IDisposable _8 = TestKit.WithEnvVar( AutomationOptions.PipeVariable, "custom-pipe-01" );
			using IDisposable _9 = TestKit.WithEnvVar( AutomationOptions.TokenVariable, "0123456789abcdef_valid_token" );

			AutomationOptions valid = AutomationOptions.FromEnvironment();
			Assert.True( valid.BridgeEnabled );
			Assert.Equal( "custom-pipe-01", valid.PipeName );
			Assert.Equal( "0123456789abcdef_valid_token", valid.Token );

			await HackLogger.FlushAsync();
			string combinedLogs = string.Concat( Directory.EnumerateFiles( logDir.Path, "*.log" ).Select( File.ReadAllText ) );
			Assert.Contains( "Ignoring unrecognized boolean value", combinedLogs );
			Assert.Contains( "Ignoring invalid pipe name", combinedLogs );
			Assert.Contains( "shorter than 16 characters", combinedLogs );
		} finally {
			HackLogger.ResetToDefaults();
		}

		// EnsureDiscoveryDirectory & CleanStaleDiscoveryFiles
		string subDisc = discoveryDir.Combine( "nested" );
		AutomationOptions.EnsureDiscoveryDirectory( subDisc );
		Assert.True( Directory.Exists( subDisc ) );

		string staleJson = Path.Combine( subDisc, "bridge-99999991.json" );
		string staleTmp = Path.Combine( subDisc, "bridge-99999992.tmp" );
		string stalePartial = Path.Combine( subDisc, "bridge-99999993.json.tmp" );
		string liveCurrent = Path.Combine( subDisc, $"bridge-{Environment.ProcessId}.json" );
		string unrelated = Path.Combine( subDisc, "notes.txt" );
		foreach( string f in new[] { staleJson, staleTmp, stalePartial, liveCurrent, unrelated } )
			File.WriteAllText( f, "{}" );

		AutomationOptions.CleanStaleDiscoveryFiles( subDisc );
		Assert.False( File.Exists( staleJson ) );
		Assert.False( File.Exists( staleTmp ) );
		Assert.False( File.Exists( stalePartial ) );
		Assert.True( File.Exists( liveCurrent ) );
		Assert.True( File.Exists( unrelated ) );
	}

	[Fact]
	public async Task P2_9_AutomationPluginLoader_LogsInvalidPathsAndBadImages_AndLoadsValidPlugin()
	{
		using TempDir dir = new( "plugins" );
		using TempDir logDir = new( "plugin-logs" );
		string corruptDll = dir.WriteText( "bad.dll", "not-a-pe-image" );
		string missingDll = dir.Combine( "missing.dll" );
		string testAssemblyDll = typeof( Order2PluginStub ).Assembly.Location;

		HackLogger.Configure( logDirectory: logDir.Path, minimumLevel: HackLogLevel.Warning );
		int beforeCount = Volatile.Read( ref Order2PluginStub.InitializeCount );
		try {
			AutomationRegistry registry = new();
			AutomationPluginContext context = new()
			{
				Registry = registry,
				Options = new AutomationOptions(),
				Shutdown = CancellationToken.None,
			};

			string spec = string.Join( Path.PathSeparator, missingDll, corruptDll, testAssemblyDll );
			using IDisposable _ = TestKit.WithEnvVar( AutomationPluginLoader.PluginsVariable, spec );

			IReadOnlyList<IAutomationPlugin> loaded = AutomationPluginLoader.LoadFromEnvironment( context );
			IAutomationPlugin plugin = Assert.Single( loaded );
			Assert.Equal( "Order2TestPlugin", plugin.Name );
			Assert.Equal( beforeCount + 1, Volatile.Read( ref Order2PluginStub.InitializeCount ) );

			JsonNode ping = await registry.InvokeOkAsync( "plugin.ping" );
			Assert.Equal( "Order2TestPlugin", ping[ "plugin" ]!.GetValue<string>() );

			await HackLogger.FlushAsync();
			string combinedLogs = string.Concat( Directory.EnumerateFiles( logDir.Path, "*.log" ).Select( File.ReadAllText ) );
			Assert.Contains( "does not exist", combinedLogs );
			Assert.Contains( "Skipping automation plugin assembly", combinedLogs );
		} finally {
			HackLogger.ResetToDefaults();
		}
	}

	[Fact]
	public void P2_9_UiInspector_ClampsQueryBounds_EnforcesWalkDepth_AndPrunesWeakIds()
	{
		Assembly bridgeAsm = typeof( AutomationOptions ).Assembly;
		Type uiInspectorType = bridgeAsm.GetType( "HackPDM.Adapters.AutomationBridge.UiInspector", throwOnError: true )!;
		Type uiQueryType = bridgeAsm.GetType( "HackPDM.Adapters.AutomationBridge.UiQuery", throwOnError: true )!;

		Assert.Equal( 128, ( int )uiInspectorType.GetField( "MaxAllowedDepth", BindingFlags.NonPublic | BindingFlags.Static )!.GetRawConstantValue()! );
		Assert.Equal( 20_000, ( int )uiInspectorType.GetField( "MaxAllowedNodes", BindingFlags.NonPublic | BindingFlags.Static )!.GetRawConstantValue()! );
		Assert.Equal( 4096, ( int )uiInspectorType.GetField( "PruneThreshold", BindingFlags.NonPublic | BindingFlags.Static )!.GetRawConstantValue()! );
		Assert.Equal( 20_000, ( int )uiInspectorType.GetField( "MaxTrackedElements", BindingFlags.NonPublic | BindingFlags.Static )!.GetRawConstantValue()! );

		MethodInfo clampMethod = uiInspectorType.GetMethod( "Clamp", BindingFlags.NonPublic | BindingFlags.Static )!;
		object tooLow = Activator.CreateInstance( uiQueryType, null, null, true, false, true, -3, 0, null, null, null, null )!;
		object clampedLow = clampMethod.Invoke( null, [ tooLow ] )!;
		Assert.Equal( 0, ( int )uiQueryType.GetProperty( "MaxDepth" )!.GetValue( clampedLow )! );
		Assert.Equal( 1, ( int )uiQueryType.GetProperty( "MaxNodes" )!.GetValue( clampedLow )! );

		object tooHigh = Activator.CreateInstance( uiQueryType, null, null, true, false, true, 500, 999_999, null, null, null, null )!;
		object clampedHigh = clampMethod.Invoke( null, [ tooHigh ] )!;
		Assert.Equal( 128, ( int )uiQueryType.GetProperty( "MaxDepth" )!.GetValue( clampedHigh )! );
		Assert.Equal( 20_000, ( int )uiQueryType.GetProperty( "MaxNodes" )!.GetValue( clampedHigh )! );

		Assert.True(
			typeof( DependencyObject ).IsInterface,
			"Expected Uno net10.0-desktop DependencyObject to be an interface so synthetic walk and pruning assertions run." );

		// Verify Walk clamps excessive depth (999 -> 128) cleanly on a deep synthetic tree
		MethodInfo walkMethod = uiInspectorType.GetMethod( "Walk", BindingFlags.NonPublic | BindingFlags.Static )!;
		List<DependencyObject> chain = Enumerable.Range( 0, 150 ).Select( _ => CreateFakeDepObj() ).ToList();
		Dictionary<DependencyObject, int> indexByNode = new();
		for( int i = 0; i < chain.Count; i++ )
			indexByNode[ chain[ i ] ] = i;

		int maxVisitedIndex = -1;
		Predicate<DependencyObject> visit = node => {
			if( indexByNode.TryGetValue( node, out int idx ) && idx > maxVisitedIndex )
				maxVisitedIndex = idx;
			return true;
		};
		Func<DependencyObject, IEnumerable<DependencyObject>> childrenOf = node =>
			indexByNode.TryGetValue( node, out int idx ) && idx + 1 < chain.Count ? [ chain[ idx + 1 ] ] : [];

		_ = ( ( IEnumerable<FrameworkElement> )walkMethod.Invoke( null, [ chain[ 0 ], visit, childrenOf, 999 ] )! ).ToList();
		Assert.Equal( 128, maxVisitedIndex );

		// Verify bounded ID tracking prunes dead WeakReferences at PruneThreshold (4096)
		MethodInfo idOfMethod = uiInspectorType.GetMethod( "IdOf", BindingFlags.Public | BindingFlags.Static )!;
		FieldInfo byIdField = uiInspectorType.GetField( "ById", BindingFlags.NonPublic | BindingFlags.Static )!;
		System.Collections.IDictionary byId = ( System.Collections.IDictionary )byIdField.GetValue( null )!;

		RegisterEphemeralElements( idOfMethod, 4200 );
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();

		DependencyObject survivor = CreateFakeDepObj();
		string survivorId = ( string )idOfMethod.Invoke( null, [ survivor ] )!;
		Assert.StartsWith( "e", survivorId );
		Assert.Same( survivorId, ( string )idOfMethod.Invoke( null, [ survivor ] )! );
		Assert.True( byId.Count < 4096, $"Expected pruned ById map, observed {byId.Count}" );
		GC.KeepAlive( survivor );
	}

	[MethodImpl( MethodImplOptions.NoInlining )]
	private static void RegisterEphemeralElements( MethodInfo idOfMethod, int count )
	{
		for( int i = 0; i < count; i++ ) {
			DependencyObject ephemeral = CreateFakeDepObj();
			idOfMethod.Invoke( null, [ ephemeral ] );
		}
	}

	private static DependencyObject CreateFakeDepObj()
		=> DispatchProxy.Create<DependencyObject, FakeDependencyProxy>();

	public class FakeDependencyProxy : DispatchProxy
	{
		protected override object? Invoke( MethodInfo? targetMethod, object?[]? args ) => null;
	}

	[Fact]
	public async Task PdmAutomationCommands_PropagateOrder2Fields_AndGateForceOtherMachine()
	{
		PdmSessionSnapshot snapshot = new(
			SessionId: "s1",
			AccountKey: "https://odoo.test|pdm|alice",
			OdooUrl: "https://odoo.test",
			Database: "pdm",
			Username: "alice",
			UserId: 7,
			NodeId: 12,
			NodeName: "WS-01",
			RootDirectoryId: 1,
			VaultRootPath: @"C:\vault",
			TempRootPath: @"C:\temp",
			IsAuthenticated: true,
			VersionMismatchMessage: null,
			PersistDownloadResume: false,
			IsPdmAdmin: false,
			CredentialStoreDegraded: false );
		StaticSessionContext session = new( snapshot );

		DirectoryTreeQuery? lastTreeQuery = null;
		ListEntriesQuery? lastListQuery = null;
		EntryDetailQuery? lastParentsQuery = null;
		SearchEntriesQuery? lastSearchQuery = null;
		PlanUnCheckoutRequest? lastPlanUnCheckout = null;
		ExecuteUnCheckoutCommand? lastExecUnCheckout = null;
		PlanLogicalDeleteRequest? lastPlanLogicalDelete = null;
		ExecuteLogicalDeleteCommand? lastExecLogicalDelete = null;

		IPdmReadClient reads = CreateCapturingReads(
			() => new SessionStatusDto(
				true, 7, "alice", "pdm", "https://odoo.test", 12, "WS-01", 1, @"C:\vault", @"C:\temp",
				IsPdmAdmin: true, CredentialStoreDegraded: true ),
			q =>
			{
				lastTreeQuery = q;
				return new DirectoryTreeNodeDto(
					1, "root", "root", null, 0,
					[ new DirectoryTreeNodeDto( 2, "deleted_dir", "root\\deleted_dir", 1, 0, [], IsDeleted: true ) ],
					IsDeleted: false );
			},
			q =>
			{
				lastListQuery = q;
				EntryDto entry = new(
					"part.sldprt", "root\\part.sldprt", ".sldprt", "Part", "CAD", "bob", @"C:\vault\part.sldprt",
					EntryId: 100, DirectoryId: 1, LatestVersionId: 200, Revision: 1, SizeBytes: 128, Checksum: "abc",
					LocalDate: null, RemoteDate: null, Status: FileStatus.Co, Deleted: false, LocalOnly: false,
					CheckedOutToCurrentUser: false, CheckoutNodeId: 77, CheckoutNodeName: "WS-CAD-02" );
				return new EntryListPageDto( [ entry ], 1, 0, 1 );
			},
			q => lastParentsQuery = q,
			q => lastSearchQuery = q );

		IPdmWorkflowService wf = CreateCapturingWorkflow(
			r => lastPlanUnCheckout = r,
			c => lastExecUnCheckout = c,
			r => lastPlanLogicalDelete = r,
			c => lastExecLogicalDelete = c );

		AutomationRegistry registry = AutomationTestKit.CreatePdmRegistry( new PdmAutomationServices
		{
			Workflow = () => wf,
			Reads = reads,
			Session = session,
		} );

		// session.status: isPdmAdmin & credentialStoreDegraded
		JsonNode st = await registry.InvokeOkAsync( "session.status" );
		Assert.True( st[ "isPdmAdmin" ]!.GetValue<bool>() );
		Assert.True( st[ "credentialStoreDegraded" ]!.GetValue<bool>() );

		// dirs.tree: include_deleted & isDeleted
		JsonNode tree = await registry.InvokeOkAsync( "dirs.tree", """{"include_deleted":true}""" );
		Assert.True( lastTreeQuery?.IncludeDeleted );
		Assert.True( tree[ "children" ]![ 0 ]![ "isDeleted" ]!.GetValue<bool>() );

		// entries.list: include_deleted & checkoutNodeId/checkoutNodeName
		JsonNode list = await registry.InvokeOkAsync( "entries.list", """{"directory_id":1,"include_deleted":true}""" );
		Assert.True( lastListQuery?.IncludeDeleted );
		JsonNode row0 = list[ "rows" ]![ 0 ]!;
		Assert.Equal( 77L, row0[ "checkoutNodeId" ]!.GetValue<long>() );
		Assert.Equal( "WS-CAD-02", row0[ "checkoutNodeName" ]!.GetValue<string>() );

		// entries.parents: all_versions
		await registry.InvokeOkAsync( "entries.parents", """{"entry_id":55,"all_versions":true}""" );
		Assert.True( lastParentsQuery?.AllVersions );

		// search.entries: all_versions & present_locally
		await registry.InvokeOkAsync( "search.entries", """{"file_name":"part","all_versions":true,"present_locally":true}""" );
		Assert.True( lastSearchQuery?.AllVersions );
		Assert.True( lastSearchQuery?.PresentLocally );

		// pdm.undo_checkout: force_other_machine gated on AllowDestructive=false
		registry.Policy = new AutomationPolicy { AllowDestructive = false };
		await registry.InvokeErrorAsync(
			"pdm.undo_checkout",
			"""{"entry_ids":[5],"force_other_machine":true}""",
			AutomationErrorCodes.Disabled );
		Assert.Null( lastExecUnCheckout );

		// pdm.undo_checkout: AllowDestructive=true forwards force_other_machine
		registry.Policy = AutomationPolicy.Default;
		await registry.InvokeOkAsync( "pdm.undo_checkout", """{"entry_ids":[5],"force_other_machine":true}""" );
		Assert.True( lastPlanUnCheckout?.ForceOtherMachine );
		Assert.True( lastExecUnCheckout?.ForceOtherMachine );

		// pdm.delete: forwards delete_unmodified_local_files
		await registry.InvokeOkAsync( "pdm.delete", """{"entry_ids":[9],"delete_unmodified_local_files":true}""" );
		Assert.True( lastPlanLogicalDelete?.DeleteUnmodifiedLocalFiles );
		Assert.True( lastExecLogicalDelete?.DeleteUnmodifiedLocalFiles );
	}

	private sealed class StaticSessionContext( PdmSessionSnapshot snapshot ) : IPdmSessionContext
	{
		public PdmSessionSnapshot Current => snapshot;
		public PdmExecutionPolicy Policy => PdmExecutionPolicy.DesktopDefault;
		public IPdmOperationLock OperationLock { get; } = new PdmOperationLock();
		public event Action<PdmSessionSnapshot>? Changed { add { } remove { } }
	}

	private static IPdmReadClient CreateCapturingReads(
		Func<SessionStatusDto> onGetSessionStatus,
		Func<DirectoryTreeQuery, DirectoryTreeNodeDto> onGetDirectoryTree,
		Func<ListEntriesQuery, EntryListPageDto> onListDirectoryEntries,
		Action<EntryDetailQuery> onGetEntryParents,
		Action<SearchEntriesQuery> onSearchEntries )
	{
		IPdmReadClient proxy = DispatchProxy.Create<IPdmReadClient, Order2ReadProxy>();
		Order2ReadProxy state = (Order2ReadProxy)(object)proxy;
		state.Inner = new FakeReadClient().Service;
		state.OnGetSessionStatus = onGetSessionStatus;
		state.OnGetDirectoryTree = onGetDirectoryTree;
		state.OnListDirectoryEntries = onListDirectoryEntries;
		state.OnGetEntryParents = onGetEntryParents;
		state.OnSearchEntries = onSearchEntries;
		return proxy;
	}

	private static IPdmWorkflowService CreateCapturingWorkflow(
		Action<PlanUnCheckoutRequest> onPlanUnCheckout,
		Action<ExecuteUnCheckoutCommand> onExecuteUnCheckout,
		Action<PlanLogicalDeleteRequest> onPlanLogicalDelete,
		Action<ExecuteLogicalDeleteCommand> onExecuteLogicalDelete )
	{
		IPdmWorkflowService proxy = DispatchProxy.Create<IPdmWorkflowService, Order2WorkflowProxy>();
		Order2WorkflowProxy state = (Order2WorkflowProxy)(object)proxy;
		state.Inner = new FakeWorkflowService().Service;
		state.OnPlanUnCheckout = onPlanUnCheckout;
		state.OnExecuteUnCheckout = onExecuteUnCheckout;
		state.OnPlanLogicalDelete = onPlanLogicalDelete;
		state.OnExecuteLogicalDelete = onExecuteLogicalDelete;
		return proxy;
	}

	public class Order2ReadProxy : DispatchProxy
	{
		internal IPdmReadClient Inner { get; set; } = null!;
		internal Func<SessionStatusDto> OnGetSessionStatus { get; set; } = null!;
		internal Func<DirectoryTreeQuery, DirectoryTreeNodeDto> OnGetDirectoryTree { get; set; } = null!;
		internal Func<ListEntriesQuery, EntryListPageDto> OnListDirectoryEntries { get; set; } = null!;
		internal Action<EntryDetailQuery> OnGetEntryParents { get; set; } = null!;
		internal Action<SearchEntriesQuery> OnSearchEntries { get; set; } = null!;

		protected override object? Invoke( MethodInfo? targetMethod, object?[]? args )
		{
			switch( targetMethod!.Name ) {
				case nameof( IPdmReadClient.GetSessionStatusAsync ):
				return Task.FromResult( PdmResult<SessionStatusDto>.Success( OnGetSessionStatus() ) );
				case nameof( IPdmReadClient.GetDirectoryTreeAsync ):
				return Task.FromResult( PdmResult<DirectoryTreeNodeDto>.Success( OnGetDirectoryTree( ( DirectoryTreeQuery )args![ 0 ]! ) ) );
				case nameof( IPdmReadClient.FindDirectoriesAsync ):
				return Task.FromResult( PdmResult<IReadOnlyList<DirectorySummaryDto>>.Success( [ new DirectorySummaryDto( 1, "root", "root", null, [ "root" ] ) ] ) );
				case nameof( IPdmReadClient.ListDirectoryEntriesAsync ):
				return Task.FromResult( PdmResult<EntryListPageDto>.Success( OnListDirectoryEntries( ( ListEntriesQuery )args![ 0 ]! ) ) );
				case nameof( IPdmReadClient.GetEntryParentsAsync ):
				OnGetEntryParents( ( EntryDetailQuery )args![ 0 ]! );
				break;
				case nameof( IPdmReadClient.SearchEntriesAsync ):
				OnSearchEntries( ( SearchEntriesQuery )args![ 0 ]! );
				break;
			}
			return targetMethod.Invoke( Inner, args );
		}
	}

	public class Order2WorkflowProxy : DispatchProxy
	{
		internal IPdmWorkflowService Inner { get; set; } = null!;
		internal Action<PlanUnCheckoutRequest> OnPlanUnCheckout { get; set; } = null!;
		internal Action<ExecuteUnCheckoutCommand> OnExecuteUnCheckout { get; set; } = null!;
		internal Action<PlanLogicalDeleteRequest> OnPlanLogicalDelete { get; set; } = null!;
		internal Action<ExecuteLogicalDeleteCommand> OnExecuteLogicalDelete { get; set; } = null!;

		protected override object? Invoke( MethodInfo? targetMethod, object?[]? args )
		{
			switch( targetMethod!.Name ) {
				case nameof( IPdmWorkflowService.PlanUnCheckoutAsync ):
				OnPlanUnCheckout( ( PlanUnCheckoutRequest )args![ 0 ]! );
				break;
				case nameof( IPdmWorkflowService.ExecuteUnCheckoutAsync ):
				OnExecuteUnCheckout( ( ExecuteUnCheckoutCommand )args![ 0 ]! );
				break;
				case nameof( IPdmWorkflowService.PlanLogicalDeleteAsync ):
				OnPlanLogicalDelete( ( PlanLogicalDeleteRequest )args![ 0 ]! );
				break;
				case nameof( IPdmWorkflowService.ExecuteLogicalDeleteAsync ):
				OnExecuteLogicalDelete( ( ExecuteLogicalDeleteCommand )args![ 0 ]! );
				break;
			}
			return targetMethod.Invoke( Inner, args );
		}
	}

}