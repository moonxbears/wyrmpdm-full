using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

using HackPDM.Adapters.Mcp;

using NetArchTest.Rules;

namespace HackPDM.Adapters.Tests.Architecture;

public sealed class AdapterParityArchitectureTests
{
	private static readonly Assembly s_commonAssembly = typeof( PdmAdapterHostBuilder ).Assembly;
	private static readonly Assembly s_apiAssembly = typeof( WyrmPdmClient ).Assembly;
	private static readonly Assembly s_mcpAssembly = typeof( McpToolCatalogAdapter ).Assembly;

	private static readonly Assembly[] s_pureNet10AdapterAssemblies =
	[
		s_commonAssembly,
		s_apiAssembly,
		s_mcpAssembly,
	];

	private static readonly Type[] s_forbiddenCoreInterfaces =
	[
		typeof( IPdmWorkflowService ),
		typeof( IPdmReadClient ),
		typeof( IOdooReadOnlyGateway ),
	];

	private static readonly string[] s_forbiddenCoreInterfaceNames =
	[
		typeof( IPdmWorkflowService ).FullName!,
		typeof( IPdmReadClient ).FullName!,
		typeof( IOdooReadOnlyGateway ).FullName!,
	];

	private static readonly string[] s_forbiddenDependencyTokens =
	[
		"HackPDM.Core.Ops",
		"OdooRpc",
		"OdooTransport",
		"System.Net.Http.HttpClient",
		"System.Net.Http.HttpMessageInvoker",
		"System.Net.Http.SocketsHttpHandler",
		"System.Net.Http.HttpClientHandler",
		"System.Net.WebClient",
		"System.Net.WebRequest",
		"System.Net.Sockets.TcpClient",
	];

	private static readonly string[] s_forbiddenEditionAssembliesForAllAdapters =
	[
		"HackPDM.Lite",
		"HackPDM.Full.Presentation",
		"HackPDM.Full.Theming",
	];

	private static readonly string[] s_forbiddenUiAndEditionAssemblyPrefixes =
	[
		"Microsoft.UI.",
		"Uno.",
		"Uno",
		"Microsoft.WinUI",
		"HackPDM.UI.Contracts",
		"HackPDM.Lite",
		"HackPDM.Full.Presentation",
		"HackPDM.Full.Theming",
		"HackPDM.Presentation",
	];

	private static readonly string[] s_deferredAdapterAssemblies =
	[
		"HackPDM.Adapters.Rest",
		"HackPDM.Adapters.Grpc",
		"HackPDM.Adapters.GraphQl",
	];

	[Fact]
	public void AllPureNet10Adapters_NeverImplement_CoreWorkflowOrReadPorts()
	{
		foreach( Assembly asm in s_pureNet10AdapterAssemblies ) {
			foreach( Type iface in s_forbiddenCoreInterfaces ) {
				TestResult result = Types.InAssembly( asm )
					.That()
					.ImplementInterface( iface )
					.Should()
					.HaveName( "__NeverExpected__" )
					.GetResult();

				Assert.True(
					result.IsSuccessful,
					$"{asm.GetName().Name} must not implement '{iface.FullName}'. Violations: {string.Join( ", ", ( result.FailingTypes ?? [] ).Select( static t => t.FullName ) )}" );
			}
		}
	}

	[Fact]
	public void AllPureNet10Adapters_HaveZeroUiReferences()
	{
		foreach( Assembly asm in s_pureNet10AdapterAssemblies ) {
			string[] refs = [ .. asm.GetReferencedAssemblies().Select( static a => a.Name! ) ];
			foreach( string prefix in s_forbiddenUiAndEditionAssemblyPrefixes ) {
				string[] hits = refs.Where( r => MatchesAssemblyPrefix( r, prefix ) ).ToArray();
				Assert.True(
					hits.Length == 0,
					$"{asm.GetName().Name} has forbidden UI/edition reference(s): {string.Join( ", ", hits )}" );
			}
		}
	}

	[Fact]
	public void CoreWave1Adapters_HaveZeroUiOrWebDependencies()
	{
		string[] forbiddenApiTransportRefs =
		[
			"Microsoft.AspNetCore",
			"Grpc.",
			"HotChocolate",
			"ModelContextProtocol",
			"System.Net.Http",
		];

		foreach( Assembly asm in new[] { s_commonAssembly, s_apiAssembly } ) {
			string[] refs = [ .. asm.GetReferencedAssemblies().Select( static a => a.Name! ) ];
			foreach( string prefix in s_forbiddenUiAndEditionAssemblyPrefixes.Concat( forbiddenApiTransportRefs ) ) {
				string[] hits = refs.Where( r => MatchesAssemblyPrefix( r, prefix ) ).ToArray();
				Assert.True(
					hits.Length == 0,
					$"{asm.GetName().Name} has forbidden reference(s): {string.Join( ", ", hits )}" );
			}
		}
	}

	[Fact]
	public void AllBuiltAdapterAssemblies_EnforceParity_NoOps_NoDirectHttp_AndUiIsolation()
	{
		string? adaptersRoot = TryLocateAdaptersRoot();
		Assert.NotNull( adaptersRoot );

		string[] adapterDlls = Directory.GetFiles( adaptersRoot!, "HackPDM.Adapters.*.dll", SearchOption.AllDirectories )
			.Where( static path => path.Contains( $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase ) )
			.GroupBy( static path => Path.GetFileName( path ), StringComparer.OrdinalIgnoreCase )
			.Select( static g => g.OrderByDescending( File.GetLastWriteTimeUtc ).First() )
			.Where( static path => !Path.GetFileNameWithoutExtension( path ).EndsWith( ".Tests", StringComparison.OrdinalIgnoreCase ) )
			.ToArray();

		string[] expectedAdapters =
		[
			"HackPDM.Adapters.Common",
			"HackPDM.Adapters.Api",
			"HackPDM.Adapters.Mcp",
			"HackPDM.Adapters.AutomationBridge",
		];

		foreach( string expected in expectedAdapters )
			Assert.Contains( adapterDlls, p => Path.GetFileNameWithoutExtension( p ).Equals( expected, StringComparison.OrdinalIgnoreCase ) );

		foreach( string deferred in s_deferredAdapterAssemblies )
			Assert.DoesNotContain( adapterDlls, p => Path.GetFileNameWithoutExtension( p ).Equals( deferred, StringComparison.OrdinalIgnoreCase ) );

		foreach( string dll in adapterDlls ) {
			bool isAutomationBridge = Path.GetFileNameWithoutExtension( dll )
				.Equals( "HackPDM.Adapters.AutomationBridge", StringComparison.OrdinalIgnoreCase );
			AssertAssemblyMetadataParity( dll, isAutomationBridge );
		}
	}

	[Fact]
	public void CompositeOperationCatalog_MutationsAreExactSubsetOf_CoreOperationCatalogMutations()
	{
		CompositeOperationCatalog composite = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );

		HashSet<string> coreMutations = CoreOperationCatalog.Instance.GetAll()
			.Where( static d => d.Kind == OperationKind.Mutation )
			.Select( static d => d.Name )
			.ToHashSet( StringComparer.OrdinalIgnoreCase );

		Assert.Contains( "pdm.execute_resume_download", coreMutations );
		Assert.Contains( "pdm.clear_resumable_download", coreMutations );

		IReadOnlySet<string> compositeMutations = composite.GetMutationNames();
		Assert.Subset( coreMutations, compositeMutations.ToHashSet( StringComparer.OrdinalIgnoreCase ) );
		Assert.Equal( coreMutations.Count, compositeMutations.Count );
	}

	[Fact]
	public void ExtensibleOperationCatalog_EnforcesExactCoreMutationParity_AndRejectsNonReadOnlyExtensions()
	{
		IReadOnlyList<OperationDescriptor> coreAll = CoreOperationCatalog.Instance.GetAll();
		Assert.Equal( 33, coreAll.Count );
		Assert.Equal( 10, coreAll.Count( static d => d.Kind == OperationKind.Query ) );
		Assert.Equal( 9, coreAll.Count( static d => d.Kind == OperationKind.Plan ) );
		Assert.Equal( 14, coreAll.Count( static d => d.Kind == OperationKind.Mutation ) );

		HashSet<string> coreMutations = coreAll
			.Where( static d => d.Kind == OperationKind.Mutation )
			.Select( static d => d.Name )
			.ToHashSet( StringComparer.OrdinalIgnoreCase );

		IExtensibleOperationCatalog catalog = new ExtensibleOperationCatalog( CoreOperationCatalog.Instance );
		catalog.AddQuery( CompositeOperationCatalog.DependencyGraphDescriptor );

		IReadOnlySet<string> catalogMutations = catalog.GetMutationNames();
		Assert.Subset( coreMutations, catalogMutations.ToHashSet( StringComparer.OrdinalIgnoreCase ) );
		Assert.Equal( coreMutations.Count, catalogMutations.Count );
		Assert.True( catalog.TryGet( CompositeOperationCatalog.DependencyGraphDescriptor.Name, out OperationDescriptor _ ) );

		OperationDescriptor illegalMutation = new(
			"plugin.illegal_mutation", "plugin", "Illegal", "Must fail.",
			OperationKind.Mutation, PdmOperationCapabilities.RequiresAuth, [], null, null );
		Assert.Throws<InvalidOperationException>( () => catalog.AddQuery( illegalMutation ) );

		OperationDescriptor nonReadOnlyQuery = new(
			"plugin.non_readonly_query", "plugin", "Non-RO", "Must fail.",
			OperationKind.Query, PdmOperationCapabilities.RequiresAuth, [], null, null );
		Assert.Throws<InvalidOperationException>( () => catalog.AddQuery( nonReadOnlyQuery ) );

		OperationDescriptor destructiveQuery = new(
			"plugin.destructive_query", "plugin", "Destructive", "Must fail.",
			OperationKind.Query, PdmOperationCapabilities.ReadOnly | PdmOperationCapabilities.Destructive, [], null, null );
		Assert.Throws<InvalidOperationException>( () => catalog.AddQuery( destructiveQuery ) );

		Assert.Throws<InvalidOperationException>( () => catalog.RemoveQuery( "pdm.execute_commit" ) );
		Assert.True( catalog.RemoveQuery( CompositeOperationCatalog.DependencyGraphDescriptor.Name ) );
		Assert.False( catalog.TryGet( CompositeOperationCatalog.DependencyGraphDescriptor.Name, out OperationDescriptor _ ) );
	}

	[Fact]
	public void BannedSymbolsFullTxt_ContainsAllSevenForbiddenNetworkTypes()
	{
		string? repoRoot = TryLocateRepoRoot();
		Assert.NotNull( repoRoot );

		string path = Path.Combine( repoRoot!, "BannedSymbols.Full.txt" );
		Assert.True( File.Exists( path ), $"Missing BannedSymbols.Full.txt at '{path}'." );
		string text = File.ReadAllText( path );

		string[] expected =
		[
			"T:System.Net.Http.HttpClient",
			"T:System.Net.Http.HttpMessageInvoker",
			"T:System.Net.Http.SocketsHttpHandler",
			"T:System.Net.Http.HttpClientHandler",
			"T:System.Net.WebClient",
			"T:System.Net.WebRequest",
			"T:System.Net.Sockets.TcpClient",
		];

		foreach( string token in expected )
			Assert.Contains( token, text, StringComparison.Ordinal );
	}

	private static bool MatchesAssemblyPrefix( string assemblyName, string prefix )
	{
		return prefix.EndsWith( '.' )
			? assemblyName.StartsWith( prefix, StringComparison.OrdinalIgnoreCase )
			: string.Equals( assemblyName, prefix, StringComparison.OrdinalIgnoreCase )
				|| assemblyName.StartsWith( prefix + ".", StringComparison.OrdinalIgnoreCase );
	}

	private static void AssertAssemblyMetadataParity( string assemblyPath, bool isAutomationBridge )
	{
		using FileStream stream = File.OpenRead( assemblyPath );
		using PEReader peReader = new( stream );
		MetadataReader reader = peReader.GetMetadataReader();
		string assemblyName = reader.GetString( reader.GetAssemblyDefinition().Name );
		bool referencesFullGraph = false;

		foreach( AssemblyReferenceHandle handle in reader.AssemblyReferences ) {
			string refName = reader.GetString( reader.GetAssemblyReference( handle ).Name );
			Assert.False(
				string.Equals( refName, "System.Net.Http", StringComparison.OrdinalIgnoreCase ),
				$"{assemblyName} must not reference System.Net.Http." );

			if( string.Equals( refName, "HackPDM.Full.Graph", StringComparison.OrdinalIgnoreCase ) )
				referencesFullGraph = true;

			bool isForbiddenEdition = s_forbiddenEditionAssembliesForAllAdapters.Any(
				prefix => MatchesAssemblyPrefix( refName, prefix ) );
			Assert.False( isForbiddenEdition, $"{assemblyName} references forbidden edition assembly '{refName}'." );

			if( !isAutomationBridge ) {
				bool isUiOrEdition = s_forbiddenUiAndEditionAssemblyPrefixes.Any(
					prefix => MatchesAssemblyPrefix( refName, prefix ) );
				Assert.False( isUiOrEdition, $"{assemblyName} references forbidden UI/edition assembly '{refName}'." );
			}
		}

		if( isAutomationBridge )
			Assert.True( referencesFullGraph, $"{assemblyName} must reference HackPDM.Full.Graph directly for graph parsing." );

		foreach( TypeDefinitionHandle tdHandle in reader.TypeDefinitions ) {
			TypeDefinition td = reader.GetTypeDefinition( tdHandle );
			string typeName = GetFullName( reader, td.Namespace, td.Name );
			foreach( InterfaceImplementationHandle iiHandle in td.GetInterfaceImplementations() ) {
				string? ifaceName = ResolveEntityName( reader, reader.GetInterfaceImplementation( iiHandle ).Interface );
				if( ifaceName is not null ) {
					Assert.False(
						s_forbiddenCoreInterfaceNames.Contains( ifaceName, StringComparer.Ordinal ),
						$"{assemblyName}: type '{typeName}' must not implement '{ifaceName}'." );
				}
			}
		}

		foreach( TypeReferenceHandle trHandle in reader.TypeReferences ) {
			TypeReference tr = reader.GetTypeReference( trHandle );
			string fullName = GetFullName( reader, tr.Namespace, tr.Name );
			foreach( string token in s_forbiddenDependencyTokens ) {
				Assert.False(
					fullName.Contains( token, StringComparison.Ordinal ),
					$"{assemblyName}: references forbidden type '{fullName}' (matched '{token}')." );
			}
		}
	}

	private static string? ResolveEntityName( MetadataReader reader, EntityHandle handle )
	{
		return handle.Kind switch {
			HandleKind.TypeReference => ResolveTypeRef( reader, ( TypeReferenceHandle )handle ),
			HandleKind.TypeDefinition => ResolveTypeDef( reader, ( TypeDefinitionHandle )handle ),
			_ => null,
		};
	}

	private static string ResolveTypeRef( MetadataReader reader, TypeReferenceHandle handle )
	{
		TypeReference tr = reader.GetTypeReference( handle );
		return GetFullName( reader, tr.Namespace, tr.Name );
	}

	private static string ResolveTypeDef( MetadataReader reader, TypeDefinitionHandle handle )
	{
		TypeDefinition td = reader.GetTypeDefinition( handle );
		return GetFullName( reader, td.Namespace, td.Name );
	}

	private static string GetFullName( MetadataReader reader, StringHandle nsHandle, StringHandle nameHandle )
	{
		string ns = reader.GetString( nsHandle );
		string name = reader.GetString( nameHandle );
		return string.IsNullOrEmpty( ns ) ? name : $"{ns}.{name}";
	}

	private static string? TryLocateRepoRoot()
	{
		for( DirectoryInfo? dir = new( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent ) {
			if( Directory.Exists( Path.Combine( dir.FullName, "Src", "Adapters" ) ) )
				return dir.FullName;
		}
		return null;
	}

	private static string? TryLocateAdaptersRoot()
	{
		return TryLocateRepoRoot() is { } root ? Path.Combine( root, "Src", "Adapters" ) : null;
	}
}