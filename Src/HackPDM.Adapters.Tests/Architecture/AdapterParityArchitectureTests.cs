using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

using HackPDM.Adapters.GraphQl;
using HackPDM.Adapters.Grpc;
using HackPDM.Adapters.Mcp;
using HackPDM.Adapters.Rest;

using NetArchTest.Rules;

namespace HackPDM.Adapters.Tests.Architecture;

public sealed class AdapterParityArchitectureTests
{
	private static readonly Assembly CommonAssembly = typeof( PdmAdapterHostBuilder ).Assembly;
	private static readonly Assembly ApiAssembly = typeof( WyrmPdmClient ).Assembly;
	private static readonly Assembly McpAssembly = typeof( McpToolCatalogAdapter ).Assembly;
	private static readonly Assembly RestAssembly = typeof( WyrmPdmRestExtensions ).Assembly;
	private static readonly Assembly GrpcAssembly = typeof( WyrmPdmGrpcExtensions ).Assembly;
	private static readonly Assembly GraphQlAssembly = typeof( WyrmPdmGraphQlExtensions ).Assembly;

	private static readonly Assembly[] PureNet10AdapterAssemblies =
	[
		CommonAssembly,
		ApiAssembly,
		McpAssembly,
		RestAssembly,
		GrpcAssembly,
		GraphQlAssembly,
	];

	private static readonly Type[] ForbiddenCoreInterfaces =
	[
		typeof( IPdmWorkflowService ),
		typeof( IPdmReadClient ),
		typeof( IOdooReadOnlyGateway ),
	];

	private static readonly string[] ForbiddenCoreInterfaceNames =
	[
		typeof( IPdmWorkflowService ).FullName!,
		typeof( IPdmReadClient ).FullName!,
		typeof( IOdooReadOnlyGateway ).FullName!,
	];

	private static readonly string[] ForbiddenDependencyTokens =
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

	private static readonly string[] ForbiddenUiAndEditionAssemblyPrefixes =
	[
		"Microsoft.UI.",
		"Uno.",
		"Uno",
		"Microsoft.WinUI",
		"HackPDM.Lite",
		"HackPDM.Full.Presentation",
		"HackPDM.Full.Theming",
		"HackPDM.Presentation",
	];

	[Fact]
	public void AllPureNet10Adapters_NeverImplement_CoreWorkflowOrReadPorts()
	{
		foreach( Assembly asm in PureNet10AdapterAssemblies )
		{
			foreach( Type iface in ForbiddenCoreInterfaces )
			{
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
		foreach( Assembly asm in PureNet10AdapterAssemblies )
		{
			string[] refs = [ .. asm.GetReferencedAssemblies().Select( static a => a.Name! ) ];
			foreach( string prefix in ForbiddenUiAndEditionAssemblyPrefixes )
			{
				string[] hits = refs.Where( r =>
					prefix.EndsWith( '.' )
						? r.StartsWith( prefix, StringComparison.OrdinalIgnoreCase )
						: string.Equals( r, prefix, StringComparison.OrdinalIgnoreCase )
							|| r.StartsWith( prefix + ".", StringComparison.OrdinalIgnoreCase ) ).ToArray();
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

		foreach( Assembly asm in new[] { CommonAssembly, ApiAssembly } )
		{
			string[] refs = [ .. asm.GetReferencedAssemblies().Select( static a => a.Name! ) ];
			foreach( string prefix in ForbiddenUiAndEditionAssemblyPrefixes.Concat( forbiddenApiTransportRefs ) )
			{
				string[] hits = refs.Where( r => r.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ).ToArray();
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
			"HackPDM.Adapters.Rest",
			"HackPDM.Adapters.Grpc",
			"HackPDM.Adapters.GraphQl",
			"HackPDM.Adapters.AutomationBridge",
		];

		foreach( string expected in expectedAdapters )
		{
			Assert.Contains( adapterDlls, p => Path.GetFileNameWithoutExtension( p ).Equals( expected, StringComparison.OrdinalIgnoreCase ) );
		}

		foreach( string dll in adapterDlls )
		{
			bool isAutomationBridge = Path.GetFileNameWithoutExtension( dll )
				.Contains( "AutomationBridge", StringComparison.OrdinalIgnoreCase );
			AssertAssemblyMetadataParity( dll, disallowUiFrameworks: !isAutomationBridge );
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

		IReadOnlySet<string> compositeMutations = composite.GetMutationNames();
		Assert.Subset( coreMutations, compositeMutations.ToHashSet( StringComparer.OrdinalIgnoreCase ) );
		Assert.Equal( coreMutations.Count, compositeMutations.Count );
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

	private static void AssertAssemblyMetadataParity( string assemblyPath, bool disallowUiFrameworks )
	{
		using FileStream stream = File.OpenRead( assemblyPath );
		using PEReader peReader = new( stream );
		MetadataReader reader = peReader.GetMetadataReader();
		string assemblyName = reader.GetString( reader.GetAssemblyDefinition().Name );

		foreach( AssemblyReferenceHandle handle in reader.AssemblyReferences )
		{
			string refName = reader.GetString( reader.GetAssemblyReference( handle ).Name );
			Assert.False(
				string.Equals( refName, "System.Net.Http", StringComparison.OrdinalIgnoreCase ),
				$"{assemblyName} must not reference System.Net.Http." );

			if( disallowUiFrameworks )
			{
				bool isUiOrEdition = ForbiddenUiAndEditionAssemblyPrefixes.Any( prefix =>
					prefix.EndsWith( '.' )
						? refName.StartsWith( prefix, StringComparison.OrdinalIgnoreCase )
						: string.Equals( refName, prefix, StringComparison.OrdinalIgnoreCase )
							|| refName.StartsWith( prefix + ".", StringComparison.OrdinalIgnoreCase ) );
				Assert.False( isUiOrEdition, $"{assemblyName} references forbidden UI/edition assembly '{refName}'." );
			}
		}

		foreach( TypeDefinitionHandle tdHandle in reader.TypeDefinitions )
		{
			TypeDefinition td = reader.GetTypeDefinition( tdHandle );
			string typeName = GetFullName( reader, td.Namespace, td.Name );
			foreach( InterfaceImplementationHandle iiHandle in td.GetInterfaceImplementations() )
			{
				string? ifaceName = ResolveEntityName( reader, reader.GetInterfaceImplementation( iiHandle ).Interface );
				if( ifaceName is not null )
				{
					Assert.False(
						ForbiddenCoreInterfaceNames.Contains( ifaceName, StringComparer.Ordinal ),
						$"{assemblyName}: type '{typeName}' must not implement '{ifaceName}'." );
				}
			}
		}

		foreach( TypeReferenceHandle trHandle in reader.TypeReferences )
		{
			TypeReference tr = reader.GetTypeReference( trHandle );
			string fullName = GetFullName( reader, tr.Namespace, tr.Name );
			foreach( string token in ForbiddenDependencyTokens )
			{
				Assert.False(
					fullName.Contains( token, StringComparison.Ordinal ),
					$"{assemblyName}: references forbidden type '{fullName}' (matched '{token}')." );
			}
		}
	}

	private static string? ResolveEntityName( MetadataReader reader, EntityHandle handle ) => handle.Kind switch
	{
		HandleKind.TypeReference => ResolveTypeRef( reader, (TypeReferenceHandle)handle ),
		HandleKind.TypeDefinition => ResolveTypeDef( reader, (TypeDefinitionHandle)handle ),
		_ => null,
	};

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
		for( DirectoryInfo? dir = new( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
		{
			if( Directory.Exists( Path.Combine( dir.FullName, "Src", "Adapters" ) ) )
				return dir.FullName;
		}
		return null;
	}

	private static string? TryLocateAdaptersRoot()
		=> TryLocateRepoRoot() is { } root ? Path.Combine( root, "Src", "Adapters" ) : null;
}
