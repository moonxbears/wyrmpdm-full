using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

using HackPDM.Core.Pdm;
using HackPDM.Full.Presentation.Graph;

namespace HackPDM.Full.Tests.Architecture;

public sealed class FullParityArchitectureTests
{
	private static readonly Assembly s_fullGraphAssembly = typeof( DependencyGraphService ).Assembly;
	private static readonly Assembly s_fullThemingAssembly = typeof( ThemePresets ).Assembly;
	private static readonly Assembly s_fullPresentationAssembly = typeof( GraphViewRules ).Assembly;

	private static readonly Assembly[] s_fullEngineAssemblies =
	[
		s_fullGraphAssembly,
		s_fullThemingAssembly,
		s_fullPresentationAssembly,
	];

	private static readonly string[] s_activeAdapterNames =
	[
		"HackPDM.Adapters.Common",
		"HackPDM.Adapters.Api",
		"HackPDM.Adapters.Mcp",
		"HackPDM.Adapters.AutomationBridge",
	];

	private static readonly string[] s_forbiddenInterfaces =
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
	];

	private static readonly string[] s_forbiddenServerFrameworkPrefixes =
	[
		"Microsoft.AspNetCore",
		"Grpc.",
		"HotChocolate",
		"ModelContextProtocol",
	];

	private static readonly string[] s_forbiddenFullHeadPrefixes =
	[
		"HackPDM.Adapters",
		.. s_forbiddenServerFrameworkPrefixes,
	];

	private static readonly string[] s_forbiddenHeadlessEditionPrefixes =
	[
		"HackPDM.Full.Presentation",
		"HackPDM.Full.Theming",
		"HackPDM.Presentation",
		"HackPDM.UI.Contracts",
		"HackPDM.Lite",
	];

	[Fact]
	public void FullEngineAssemblies_NeverImplement_CoreWorkflowOrGatewayInterfaces()
	{
		foreach( Assembly asm in s_fullEngineAssemblies ) {
			foreach( Type type in asm.GetTypes() ) {
				foreach( Type iface in type.GetInterfaces() ) {
					Assert.False(
						s_forbiddenInterfaces.Contains( iface.FullName, StringComparer.Ordinal ),
						$"{asm.GetName().Name}: type '{type.FullName}' must not implement '{iface.FullName}'." );
				}
			}

			AssertMetadataParityRules( asm.Location, disallowUiFrameworks: true );
		}
	}

	[Fact]
	public void FullEngineAssemblies_HaveZeroReferencesTo_Ops_OdooRpc_OdooTransport_OrHttpClient()
	{
		foreach( Assembly asm in s_fullEngineAssemblies ) {
			AssertNoForbiddenAssemblyOrMemberRefs( asm, disallowUiFrameworks: true );
			AssertMetadataParityRules( asm.Location, disallowUiFrameworks: true );
		}
	}

	[Fact]
	public void FullTheming_DoesNotReference_PdmWorkflow_Graph_OrOdoo()
	{
		string[] disallowedRefs = s_fullThemingAssembly.GetReferencedAssemblies()
			.Select( static a => a.Name! )
			.Where( static name => name.Contains( "Graph", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "Microsoft.UI", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "Uno.", StringComparison.OrdinalIgnoreCase ) )
			.ToArray();
		Assert.Empty( disallowedRefs );

		foreach( Type type in s_fullThemingAssembly.GetTypes() ) {
			AssertNoForbiddenTypeRefs(
				type,
				s_fullThemingAssembly,
				[ typeof( IPdmWorkflowService ).FullName!, .. s_forbiddenDependencyTokens ] );
		}
	}

	[Fact]
	public void FullGraph_ConsumesReadClientGatewayOnly_AndHasNoOdooOrUiDependencies()
	{
		string[] disallowedRefs = s_fullGraphAssembly.GetReferencedAssemblies()
			.Select( static a => a.Name! )
			.Where( static name =>
				!name.StartsWith( "System.", StringComparison.Ordinal )
				&& !string.Equals( name, "System", StringComparison.Ordinal )
				&& !string.Equals( name, "netstandard", StringComparison.Ordinal )
				&& !string.Equals( name, "mscorlib", StringComparison.Ordinal )
				&& !string.Equals( name, "HackPDM.Core", StringComparison.Ordinal )
				&& !string.Equals( name, "HackPDM.Full.Theming", StringComparison.Ordinal ) )
			.ToArray();
		Assert.Empty( disallowedRefs );

		Assert.NotNull( s_fullGraphAssembly.GetType( typeof( IDependencyGraphService ).FullName!, throwOnError: false ) );
		Assert.NotNull( s_fullGraphAssembly.GetType( typeof( DependencyGraphService ).FullName!, throwOnError: false ) );
	}

	[Fact]
	public void BuiltFullHeadAssembly_EnforcesZeroCorePorts_ZeroBannedTokens_AndZeroDefaultAdapters()
	{
		string? repoRoot = TryLocateRepoRoot();
		Assert.NotNull( repoRoot );

		string fullBinRoot = Path.Combine( repoRoot!, "Src", "HackPDM.Full", "bin" );
		Assert.True(
			Directory.Exists( fullBinRoot ),
			$"Built HackPDM.Full output directory not found at '{fullBinRoot}'. Build HackPDM.Full.sln before running HackPDM.Full.Tests." );

#if DEBUG
		const string ActiveConfiguration = "Debug";
#else
		const string ActiveConfiguration = "Release";
#endif
		string configSegment = $"{Path.DirectorySeparatorChar}{ActiveConfiguration}{Path.DirectorySeparatorChar}";
		string refSegment = $"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}";
		string[] fullHeadDlls = Directory.GetFiles( fullBinRoot, "HackPDM.dll", SearchOption.AllDirectories )
			.Where( path => path.Contains( configSegment, StringComparison.OrdinalIgnoreCase )
				&& !path.Contains( refSegment, StringComparison.OrdinalIgnoreCase ) )
			.ToArray();

		Assert.True(
			fullHeadDlls.Length > 0,
			$"Built HackPDM.Full assembly (HackPDM.dll) was not found under '{fullBinRoot}' for configuration '{ActiveConfiguration}'. Build HackPDM.Full.sln -c {ActiveConfiguration} before running HackPDM.Full.Tests." );

		foreach( string dll in fullHeadDlls ) {
			AssertMetadataParityRules( dll, disallowUiFrameworks: false );
			AssertNoForbiddenAssemblyPrefixes( dll, s_forbiddenFullHeadPrefixes );
		}
	}

	[Fact]
	public void BuiltAdapterAssemblies_WhenPresent_EnforceSameParityAndUiIsolationRules()
	{
		string? adaptersRoot = TryLocateAdaptersRoot();
		if( adaptersRoot is null ) {
			return;
		}

		string refSegment = $"{Path.DirectorySeparatorChar}ref{Path.DirectorySeparatorChar}";
		foreach( string adapterName in s_activeAdapterNames ) {
			string projectDir = Path.Combine( adaptersRoot, adapterName );
			string binDir = Path.Combine( projectDir, "bin" );
			if( !Directory.Exists( binDir ) ) {
				continue;
			}

			string? dll = Directory.GetFiles( binDir, $"{adapterName}.dll", SearchOption.AllDirectories )
				.Where( path => !path.Contains( refSegment, StringComparison.OrdinalIgnoreCase ) )
				.OrderByDescending( File.GetLastWriteTimeUtc )
				.FirstOrDefault();
			if( dll is null ) {
				continue;
			}

			string csprojPath = Path.Combine( projectDir, $"{adapterName}.csproj" );
			if( File.Exists( csprojPath ) && File.GetLastWriteTimeUtc( dll ) < File.GetLastWriteTimeUtc( csprojPath ) ) {
				continue;
			}

			bool isAutomationBridge = string.Equals( adapterName, "HackPDM.Adapters.AutomationBridge", StringComparison.OrdinalIgnoreCase );
			AssertMetadataParityRules( dll, disallowUiFrameworks: !isAutomationBridge );

			if( isAutomationBridge ) {
				AssertNoForbiddenAssemblyPrefixes( dll, [ "HackPDM.Full.Presentation", .. s_forbiddenServerFrameworkPrefixes ] );
			} else {
				AssertNoForbiddenAssemblyPrefixes( dll, s_forbiddenHeadlessEditionPrefixes );
				if( !string.Equals( adapterName, "HackPDM.Adapters.Mcp", StringComparison.OrdinalIgnoreCase ) ) {
					AssertNoForbiddenAssemblyPrefixes( dll, s_forbiddenServerFrameworkPrefixes );
				}
			}
		}
	}

	private static void AssertMetadataParityRules( string assemblyPath, bool disallowUiFrameworks )
	{
		using FileStream stream = File.OpenRead( assemblyPath );
		using PEReader peReader = new( stream );
		MetadataReader reader = peReader.GetMetadataReader();
		string assemblyName = reader.GetString( reader.GetAssemblyDefinition().Name );

		foreach( AssemblyReferenceHandle handle in reader.AssemblyReferences ) {
			AssemblyReference asmRef = reader.GetAssemblyReference( handle );
			string refName = reader.GetString( asmRef.Name );

			Assert.False(
				string.Equals( refName, "System.Net.Http", StringComparison.OrdinalIgnoreCase ),
				$"{assemblyName} must not reference System.Net.Http." );

			if( disallowUiFrameworks ) {
				bool isUi = refName.StartsWith( "Microsoft.UI.", StringComparison.OrdinalIgnoreCase )
					|| refName.StartsWith( "Uno.", StringComparison.OrdinalIgnoreCase )
					|| string.Equals( refName, "Uno", StringComparison.OrdinalIgnoreCase )
					|| string.Equals( refName, "Microsoft.WinUI", StringComparison.OrdinalIgnoreCase )
					|| string.Equals( refName, "HackPDM.UI.Contracts", StringComparison.OrdinalIgnoreCase );
				Assert.False( isUi, $"{assemblyName} references forbidden UI assembly '{refName}'." );
			}
		}

		foreach( TypeDefinitionHandle tdHandle in reader.TypeDefinitions ) {
			TypeDefinition td = reader.GetTypeDefinition( tdHandle );
			string typeName = GetFullName( reader, td.Namespace, td.Name );
			foreach( InterfaceImplementationHandle iiHandle in td.GetInterfaceImplementations() ) {
				InterfaceImplementation ii = reader.GetInterfaceImplementation( iiHandle );
				string? ifaceName = ResolveEntityName( reader, ii.Interface );
				if( ifaceName is not null ) {
					Assert.False(
						s_forbiddenInterfaces.Contains( ifaceName, StringComparer.Ordinal ),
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

	private static void AssertNoForbiddenAssemblyPrefixes( string assemblyPath, IReadOnlyList<string> forbiddenPrefixes )
	{
		using FileStream stream = File.OpenRead( assemblyPath );
		using PEReader peReader = new( stream );
		MetadataReader reader = peReader.GetMetadataReader();
		string assemblyName = reader.GetString( reader.GetAssemblyDefinition().Name );

		foreach( AssemblyReferenceHandle handle in reader.AssemblyReferences ) {
			string refName = reader.GetString( reader.GetAssemblyReference( handle ).Name );
			foreach( string prefix in forbiddenPrefixes ) {
				bool matched = prefix.EndsWith( '.' )
					? refName.StartsWith( prefix, StringComparison.OrdinalIgnoreCase )
					: string.Equals( refName, prefix, StringComparison.OrdinalIgnoreCase )
						|| refName.StartsWith( prefix + ".", StringComparison.OrdinalIgnoreCase );
				Assert.False( matched, $"{assemblyName} ({assemblyPath}) references forbidden assembly '{refName}' (matched '{prefix}')." );
			}
		}
	}

	private static string? ResolveEntityName( MetadataReader reader, EntityHandle handle )
	{
		switch( handle.Kind ) {
			case HandleKind.TypeReference: {
				TypeReference tr = reader.GetTypeReference( (TypeReferenceHandle)handle );
				return GetFullName( reader, tr.Namespace, tr.Name );
			}
			case HandleKind.TypeDefinition: {
				TypeDefinition td = reader.GetTypeDefinition( (TypeDefinitionHandle)handle );
				return GetFullName( reader, td.Namespace, td.Name );
			}
			default:
			return null;
		}
	}

	private static string GetFullName( MetadataReader reader, StringHandle nsHandle, StringHandle nameHandle )
	{
		string ns = reader.GetString( nsHandle );
		string name = reader.GetString( nameHandle );
		return string.IsNullOrEmpty( ns ) ? name : $"{ns}.{name}";
	}

	private static void AssertNoForbiddenAssemblyOrMemberRefs( Assembly asm, bool disallowUiFrameworks )
	{
		if( disallowUiFrameworks ) {
			string[] uiRefs = asm.GetReferencedAssemblies()
				.Select( static a => a.Name! )
				.Where( static name =>
					name.StartsWith( "Microsoft.UI.", StringComparison.OrdinalIgnoreCase )
					|| name.StartsWith( "Uno.", StringComparison.OrdinalIgnoreCase )
					|| string.Equals( name, "Uno", StringComparison.OrdinalIgnoreCase )
					|| string.Equals( name, "HackPDM.UI.Contracts", StringComparison.OrdinalIgnoreCase ) )
				.ToArray();
			Assert.True( uiRefs.Length == 0, $"{asm.GetName().Name} references forbidden UI assemblies: {string.Join( ", ", uiRefs )}" );
		}

		string[] disallowedNetRefs = asm.GetReferencedAssemblies()
			.Select( static a => a.Name! )
			.Where( static name => string.Equals( name, "System.Net.Http", StringComparison.OrdinalIgnoreCase ) )
			.ToArray();
		Assert.True( disallowedNetRefs.Length == 0, $"{asm.GetName().Name} must not reference System.Net.Http." );

		foreach( Type type in asm.GetTypes() ) {
			AssertNoForbiddenTypeRefs( type, asm, s_forbiddenDependencyTokens );
		}
	}

	private static void AssertNoForbiddenTypeRefs( Type type, Assembly ownerAssembly, IReadOnlyList<string> forbiddenTokens )
	{
		const BindingFlags AllMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
		HashSet<Type> visited = [];

		void CheckType( Type? referenced )
		{
			if( referenced is null || !visited.Add( referenced ) ) {
				return;
			}

			if( referenced.HasElementType ) {
				CheckType( referenced.GetElementType() );
				return;
			}

			if( referenced.IsGenericParameter ) {
				foreach( Type constraint in referenced.GetGenericParameterConstraints() ) {
					CheckType( constraint );
				}

				return;
			}

			string? fullName = referenced.FullName ?? referenced.Name;
			if( fullName is not null ) {
				foreach( string token in forbiddenTokens ) {
					Assert.False(
						fullName.Contains( token, StringComparison.Ordinal ),
						$"{ownerAssembly.GetName().Name}: type '{type.FullName}' references forbidden '{fullName}' (matched '{token}')." );
				}
			}

			if( referenced.IsGenericType ) {
				foreach( Type arg in referenced.GetGenericArguments() ) {
					CheckType( arg );
				}
			}
		}

		CheckType( type.BaseType );
		foreach( Type iface in type.GetInterfaces() ) {
			CheckType( iface );
		}

		foreach( FieldInfo field in type.GetFields( AllMembers ) ) {
			CheckType( field.FieldType );
		}

		foreach( PropertyInfo prop in type.GetProperties( AllMembers ) ) {
			CheckType( prop.PropertyType );
		}

		foreach( ConstructorInfo ctor in type.GetConstructors( AllMembers ) ) {
			foreach( ParameterInfo pi in ctor.GetParameters() ) {
				CheckType( pi.ParameterType );
			}
		}

		foreach( MethodInfo method in type.GetMethods( AllMembers ) ) {
			CheckType( method.ReturnType );
			foreach( ParameterInfo pi in method.GetParameters() ) {
				CheckType( pi.ParameterType );
			}

			if( method.GetMethodBody() is { } body ) {
				foreach( LocalVariableInfo loc in body.LocalVariables ) {
					CheckType( loc.LocalType );
				}
			}
		}
	}

	private static string? TryLocateRepoRoot()
	{
		for( DirectoryInfo? dir = new( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent ) {
			if( File.Exists( Path.Combine( dir.FullName, "HackPDM.Full.sln" ) ) ) {
				return dir.FullName;
			}
		}

		return null;
	}

	private static string? TryLocateAdaptersRoot()
	{
		if( TryLocateRepoRoot() is not { } root ) {
			return null;
		}

		string candidate = Path.Combine( root, "Src", "Adapters" );
		return Directory.Exists( candidate ) ? candidate : null;
	}
}