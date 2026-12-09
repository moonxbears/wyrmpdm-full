using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

using HackPDM.Core.Pdm;
using HackPDM.Full.Presentation.Graph;

namespace HackPDM.Full.Tests.Architecture;

public sealed class FullParityArchitectureTests
{
	private static readonly Assembly FullGraphAssembly = typeof( DependencyGraphService ).Assembly;
	private static readonly Assembly FullThemingAssembly = typeof( ThemePresets ).Assembly;
	private static readonly Assembly FullPresentationAssembly = typeof( GraphViewRules ).Assembly;

	private static readonly Assembly[] FullEngineAssemblies =
	[
		FullGraphAssembly,
		FullThemingAssembly,
		FullPresentationAssembly,
	];

	private static readonly string[] ForbiddenInterfaces =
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
	];

	[Fact]
	public void FullEngineAssemblies_NeverImplement_CoreWorkflowOrGatewayInterfaces()
	{
		foreach( Assembly asm in FullEngineAssemblies )
		{
			foreach( Type type in asm.GetTypes() )
			{
				foreach( Type iface in type.GetInterfaces() )
				{
					Assert.False(
						ForbiddenInterfaces.Contains( iface.FullName, StringComparer.Ordinal ),
						$"{asm.GetName().Name}: type '{type.FullName}' must not implement '{iface.FullName}'." );
				}
			}
			AssertMetadataParityRules( asm.Location, disallowUiFrameworks: true );
		}
	}

	[Fact]
	public void FullEngineAssemblies_HaveZeroReferencesTo_Ops_OdooRpc_OdooTransport_OrHttpClient()
	{
		foreach( Assembly asm in FullEngineAssemblies )
		{
			AssertNoForbiddenAssemblyOrMemberRefs( asm, disallowUiFrameworks: true );
			AssertMetadataParityRules( asm.Location, disallowUiFrameworks: true );
		}
	}

	[Fact]
	public void FullTheming_DoesNotReference_PdmWorkflow_Graph_OrOdoo()
	{
		string[] disallowedRefs = FullThemingAssembly.GetReferencedAssemblies()
			.Select( static a => a.Name! )
			.Where( static name => name.Contains( "Graph", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "Microsoft.UI", StringComparison.OrdinalIgnoreCase )
				|| name.Contains( "Uno.", StringComparison.OrdinalIgnoreCase ) )
			.ToArray();
		Assert.Empty( disallowedRefs );

		foreach( Type type in FullThemingAssembly.GetTypes() )
		{
			AssertNoForbiddenTypeRefs(
				type,
				FullThemingAssembly,
				[ typeof( IPdmWorkflowService ).FullName!, .. ForbiddenDependencyTokens ] );
		}
	}

	[Fact]
	public void FullGraph_ConsumesReadClientGatewayOnly_AndHasNoOdooOrUiDependencies()
	{
		string[] disallowedRefs = FullGraphAssembly.GetReferencedAssemblies()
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

		Assert.NotNull( FullGraphAssembly.GetType( typeof( IDependencyGraphService ).FullName!, throwOnError: false ) );
		Assert.NotNull( FullGraphAssembly.GetType( typeof( DependencyGraphService ).FullName!, throwOnError: false ) );
	}

	[Fact]
	public void BuiltAdapterAssemblies_WhenPresent_EnforceSameParityAndUiIsolationRules()
	{
		string? adaptersRoot = TryLocateAdaptersRoot();
		if( adaptersRoot is null )
			return;

		string[] adapterDlls = Directory.GetFiles( adaptersRoot, "HackPDM.Adapters.*.dll", SearchOption.AllDirectories )
			.Where( static path => path.Contains( $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase ) )
			.GroupBy( static path => Path.GetFileName( path ), StringComparer.OrdinalIgnoreCase )
			.Select( static g => g.OrderByDescending( File.GetLastWriteTimeUtc ).First() )
			.ToArray();

		if( adapterDlls.Length == 0 )
			return;

		foreach( string dll in adapterDlls )
		{
			string fileName = Path.GetFileNameWithoutExtension( dll );
			bool isAutomationBridge = fileName.Contains( "AutomationBridge", StringComparison.OrdinalIgnoreCase );
			AssertMetadataParityRules( dll, disallowUiFrameworks: !isAutomationBridge );
		}
	}

	private static void AssertMetadataParityRules( string assemblyPath, bool disallowUiFrameworks )
	{
		using FileStream stream = File.OpenRead( assemblyPath );
		using PEReader peReader = new( stream );
		MetadataReader reader = peReader.GetMetadataReader();
		string assemblyName = reader.GetString( reader.GetAssemblyDefinition().Name );

		foreach( AssemblyReferenceHandle handle in reader.AssemblyReferences )
		{
			AssemblyReference asmRef = reader.GetAssemblyReference( handle );
			string refName = reader.GetString( asmRef.Name );

			Assert.False(
				string.Equals( refName, "System.Net.Http", StringComparison.OrdinalIgnoreCase ),
				$"{assemblyName} must not reference System.Net.Http." );

			if( disallowUiFrameworks )
			{
				bool isUi = refName.StartsWith( "Microsoft.UI.", StringComparison.OrdinalIgnoreCase )
					|| refName.StartsWith( "Uno.", StringComparison.OrdinalIgnoreCase )
					|| string.Equals( refName, "Uno", StringComparison.OrdinalIgnoreCase )
					|| string.Equals( refName, "Microsoft.WinUI", StringComparison.OrdinalIgnoreCase );
				Assert.False( isUi, $"{assemblyName} references forbidden UI assembly '{refName}'." );
			}
		}

		foreach( TypeDefinitionHandle tdHandle in reader.TypeDefinitions )
		{
			TypeDefinition td = reader.GetTypeDefinition( tdHandle );
			string typeName = GetFullName( reader, td.Namespace, td.Name );
			foreach( InterfaceImplementationHandle iiHandle in td.GetInterfaceImplementations() )
			{
				InterfaceImplementation ii = reader.GetInterfaceImplementation( iiHandle );
				string? ifaceName = ResolveEntityName( reader, ii.Interface );
				if( ifaceName is not null )
				{
					Assert.False(
						ForbiddenInterfaces.Contains( ifaceName, StringComparer.Ordinal ),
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

	private static string? ResolveEntityName( MetadataReader reader, EntityHandle handle )
	{
		switch( handle.Kind )
		{
			case HandleKind.TypeReference:
			{
				TypeReference tr = reader.GetTypeReference( (TypeReferenceHandle)handle );
				return GetFullName( reader, tr.Namespace, tr.Name );
			}
			case HandleKind.TypeDefinition:
			{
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
		if( disallowUiFrameworks )
		{
			string[] uiRefs = asm.GetReferencedAssemblies()
				.Select( static a => a.Name! )
				.Where( static name =>
					name.StartsWith( "Microsoft.UI.", StringComparison.OrdinalIgnoreCase )
					|| name.StartsWith( "Uno.", StringComparison.OrdinalIgnoreCase )
					|| string.Equals( name, "Uno", StringComparison.OrdinalIgnoreCase ) )
				.ToArray();
			Assert.True( uiRefs.Length == 0, $"{asm.GetName().Name} references forbidden UI assemblies: {string.Join( ", ", uiRefs )}" );
		}

		string[] disallowedNetRefs = asm.GetReferencedAssemblies()
			.Select( static a => a.Name! )
			.Where( static name => string.Equals( name, "System.Net.Http", StringComparison.OrdinalIgnoreCase ) )
			.ToArray();
		Assert.True( disallowedNetRefs.Length == 0, $"{asm.GetName().Name} must not reference System.Net.Http." );

		foreach( Type type in asm.GetTypes() )
			AssertNoForbiddenTypeRefs( type, asm, ForbiddenDependencyTokens );
	}

	private static void AssertNoForbiddenTypeRefs( Type type, Assembly ownerAssembly, IReadOnlyList<string> forbiddenTokens )
	{
		const BindingFlags AllMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
		HashSet<Type> visited = [];

		void CheckType( Type? referenced )
		{
			if( referenced is null || !visited.Add( referenced ) )
				return;
			if( referenced.HasElementType )
			{
				CheckType( referenced.GetElementType() );
				return;
			}
			if( referenced.IsGenericParameter )
			{
				foreach( Type c in referenced.GetGenericParameterConstraints() )
					CheckType( c );
				return;
			}
			string? fullName = referenced.FullName ?? referenced.Name;
			if( fullName is not null )
			{
				foreach( string token in forbiddenTokens )
				{
					Assert.False(
						fullName.Contains( token, StringComparison.Ordinal ),
						$"{ownerAssembly.GetName().Name}: type '{type.FullName}' references forbidden '{fullName}' (matched '{token}')." );
				}
			}
			if( referenced.IsGenericType )
			{
				foreach( Type arg in referenced.GetGenericArguments() )
					CheckType( arg );
			}
		}

		CheckType( type.BaseType );
		foreach( Type iface in type.GetInterfaces() )
			CheckType( iface );
		foreach( FieldInfo f in type.GetFields( AllMembers ) )
			CheckType( f.FieldType );
		foreach( PropertyInfo p in type.GetProperties( AllMembers ) )
			CheckType( p.PropertyType );
		foreach( ConstructorInfo c in type.GetConstructors( AllMembers ) )
		{
			foreach( ParameterInfo pi in c.GetParameters() )
				CheckType( pi.ParameterType );
		}
		foreach( MethodInfo m in type.GetMethods( AllMembers ) )
		{
			CheckType( m.ReturnType );
			foreach( ParameterInfo pi in m.GetParameters() )
				CheckType( pi.ParameterType );
			if( m.GetMethodBody() is { } body )
			{
				foreach( LocalVariableInfo loc in body.LocalVariables )
					CheckType( loc.LocalType );
			}
		}
	}

	private static string? TryLocateAdaptersRoot()
	{
		for( DirectoryInfo? dir = new( AppContext.BaseDirectory ); dir is not null; dir = dir.Parent )
		{
			string candidate = Path.Combine( dir.FullName, "Src", "Adapters" );
			if( Directory.Exists( candidate ) )
				return candidate;
		}
		return null;
	}
}
