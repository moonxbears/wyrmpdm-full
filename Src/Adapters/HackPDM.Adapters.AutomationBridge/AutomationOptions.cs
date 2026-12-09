using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;

using HackPDM.Core.Configuration;

namespace HackPDM.Adapters.AutomationBridge;

public sealed record AutomationOptions
{
	public const string EnabledVariable = "HACKPDM_AUTOMATION";
	public const string PipeVariable = "HACKPDM_AUTOMATION_PIPE";
	public const string TokenVariable = "HACKPDM_AUTOMATION_TOKEN";
	public const string ReadOnlyVariable = "HACKPDM_AUTOMATION_READONLY";
	public const string NoDestructiveVariable = "HACKPDM_AUTOMATION_NO_DESTRUCTIVE";
	public const string DenyVariable = "HACKPDM_AUTOMATION_DENY";

	public const string EnabledSetting = "AutomationBridgeEnabled";
	public const string ReadOnlySetting = "AutomationReadOnly";
	public const string NoDestructiveSetting = "AutomationNoDestructive";

	private const int MaxPipeNameLength = 128;

	public bool BridgeEnabled { get; init; }
	public string PipeName { get; init; } = DefaultPipeName();
	public string Token { get; init; } = NewToken();
	public AutomationPolicy Policy { get; init; } = AutomationPolicy.Default;

	public static string DiscoveryDirectory => Path.Combine( HackPDM.Core.Configuration.AppDataPaths.Data, "automation" );
	public static string DefaultPipeName() => $"hackpdm-automation-{Environment.ProcessId}";
	public static string NewToken() => Convert.ToHexString( RandomNumberGenerator.GetBytes( 32 ) ).ToLowerInvariant();

	public static AutomationOptions FromEnvironment( ISettingsProvider? settings = null )
	{
		static string? Env( string name )
		{
			string? raw = Environment.GetEnvironmentVariable( name );
			if( string.IsNullOrWhiteSpace( raw ) )
				return null;
			return raw.Trim();
		}

		bool Flag( string variable, string? settingKey )
		{
			if( Env( variable ) is { } v )
			{
				if( TryParseBoolFlag( v, out bool parsed ) )
					return parsed;
				HackLogger.Warn( "Automation", $"Ignoring unrecognized boolean value '{v}' in {variable}; expected true/false/1/0." );
				return false;
			}
			return settingKey is not null && ReadSettingFlag( settings, settingKey );
		}

		string pipeName = DefaultPipeName();
		if( Env( PipeVariable ) is { } rawPipe )
		{
			if( IsValidPipeName( rawPipe ) )
				pipeName = rawPipe;
			else
				HackLogger.Warn( "Automation", $"Ignoring invalid pipe name in {PipeVariable}; using default '{pipeName}'." );
		}

		string token;
		if( Env( TokenVariable ) is { } rawToken )
		{
			if( rawToken.Length >= 16 )
			{
				token = rawToken;
			}
			else
			{
				HackLogger.Warn( "Automation", $"{TokenVariable} is shorter than 16 characters; generating an ephemeral token instead." );
				token = NewToken();
			}
		}
		else
		{
			token = NewToken();
		}

		string[] deniedItems = Env( DenyVariable ) is { } deny
			? deny.Split( [ ',', ';' ], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries )
			: [];

		return new AutomationOptions
		{
			BridgeEnabled = Flag( EnabledVariable, EnabledSetting ),
			PipeName = pipeName,
			Token = token,
			Policy = new AutomationPolicy
			{
				ReadOnly = Flag( ReadOnlyVariable, ReadOnlySetting ),
				AllowDestructive = !Flag( NoDestructiveVariable, NoDestructiveSetting ),
				Denied = new HashSet<string>( deniedItems, StringComparer.OrdinalIgnoreCase ),
			},
		};
	}

	public static void EnsureDiscoveryDirectory( string discoveryDirectory )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( discoveryDirectory );
		Directory.CreateDirectory( discoveryDirectory );
		if( !OperatingSystem.IsWindows() )
		{
			try
			{
				File.SetUnixFileMode(
					discoveryDirectory,
					UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute );
			}
			catch( Exception ex )
			{
				HackLogger.Warn( "Automation", $"Could not set restrictive permissions on '{discoveryDirectory}': {ex.Message}", ex );
			}
		}
	}

	public static void CleanStaleDiscoveryFiles( string discoveryDirectory )
	{
		if( string.IsNullOrWhiteSpace( discoveryDirectory ) || !Directory.Exists( discoveryDirectory ) )
			return;
		try
		{
			foreach( string file in Directory.EnumerateFiles( discoveryDirectory, "bridge-*" ) )
			{
				string fileName = Path.GetFileName( file );
				if( !TryParseDiscoveryPid( fileName, out int pid ) )
					continue;
				if( pid != Environment.ProcessId && !IsProcessAlive( pid ) )
					AtomicFileStore.TryDelete( file );
			}
		}
		catch( Exception ex )
		{
			HackLogger.Warn( "Automation", $"Could not clean stale discovery files in '{discoveryDirectory}': {ex.Message}", ex );
		}
	}

	private static bool TryParseDiscoveryPid( string fileName, out int pid )
	{
		pid = 0;
		if( !fileName.StartsWith( "bridge-", StringComparison.OrdinalIgnoreCase ) )
			return false;

		string rest = fileName[ "bridge-".Length.. ];
		int dot = rest.IndexOf( '.' );
		if( dot <= 0 )
			return false;

		string suffix = rest[ dot.. ];
		if( !suffix.Equals( ".json", StringComparison.OrdinalIgnoreCase )
			&& !suffix.StartsWith( ".json.", StringComparison.OrdinalIgnoreCase )
			&& !suffix.Equals( ".tmp", StringComparison.OrdinalIgnoreCase ) )
		{
			return false;
		}

		return int.TryParse( rest[ ..dot ], out pid ) && pid > 0;
	}

	private static bool IsProcessAlive( int pid )
	{
		try
		{
			using Process p = Process.GetProcessById( pid );
			return !p.HasExited;
		}
		catch
		{
			return false;
		}
	}

	private static bool TryParseBoolFlag( string value, out bool parsed )
	{
		if( value is "1"
			|| value.Equals( "true", StringComparison.OrdinalIgnoreCase )
			|| value.Equals( "yes", StringComparison.OrdinalIgnoreCase ) )
		{
			parsed = true;
			return true;
		}
		if( value is "0"
			|| value.Equals( "false", StringComparison.OrdinalIgnoreCase )
			|| value.Equals( "no", StringComparison.OrdinalIgnoreCase ) )
		{
			parsed = false;
			return true;
		}
		parsed = false;
		return false;
	}

	private static bool ReadSettingFlag( ISettingsProvider? settings, string settingKey )
	{
		if( settings is null )
			return false;
		try
		{
			if( settings.Get( settingKey, false ) )
				return true;
		}
		catch( Exception ex )
		{
			HackLogger.Warn( "Automation", $"Failed reading automation setting '{settingKey}': {ex.Message}" );
		}

		try
		{
			if( settings.Get<string?>( settingKey, null ) is { Length: > 0 } str
				&& TryParseBoolFlag( str.Trim(), out bool parsed ) )
			{
				return parsed;
			}
		}
		catch( Exception ex )
		{
			HackLogger.Warn( "Automation", $"Failed parsing automation setting '{settingKey}' as string: {ex.Message}" );
		}

		return false;
	}

	private static bool IsValidPipeName( string name )
		=> name.Length is > 0 and <= MaxPipeNameLength
			&& !name.Contains( '/' )
			&& !name.Contains( '\\' )
			&& !name.Contains( '\0' );
}

public interface IAutomationPlugin
{
	string Name { get; }
	void Initialize( AutomationPluginContext context );
}

public sealed class AutomationPluginContext
{
	public required AutomationRegistry Registry { get; init; }
	public required AutomationOptions Options { get; init; }
	public required CancellationToken Shutdown { get; init; }
}

public static class AutomationPluginLoader
{
	public const string PluginsVariable = "HACKPDM_AUTOMATION_PLUGINS";

	public static IReadOnlyList<IAutomationPlugin> LoadFromEnvironment( AutomationPluginContext context )
	{
		string? spec = Environment.GetEnvironmentVariable( PluginsVariable );
		if( string.IsNullOrWhiteSpace( spec ) )
			return [];

		List<IAutomationPlugin> loaded = [];
		foreach( string path in ResolveAssemblyPaths( spec ) )
			LoadAssemblyPlugins( path, context, loaded );
		return loaded;
	}

	private static IEnumerable<string> ResolveAssemblyPaths( string spec )
	{
		HashSet<string> seen = new( StringComparer.OrdinalIgnoreCase );
		foreach( string part in spec.Split( Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
		{
			if( Directory.Exists( part ) )
			{
				IEnumerable<string> files;
				try
				{
					files = Directory.EnumerateFiles( part, "*.dll" ).ToArray();
				}
				catch( Exception ex )
				{
					HackLogger.Warn( "Automation", $"Could not enumerate automation plugins in '{part}': {ex.Message}", ex );
					continue;
				}
				foreach( string dll in files )
				{
					string full = Path.GetFullPath( dll );
					if( seen.Add( full ) )
						yield return full;
				}
			}
			else if( File.Exists( part ) )
			{
				string full = Path.GetFullPath( part );
				if( seen.Add( full ) )
					yield return full;
			}
			else
			{
				HackLogger.Warn( "Automation", $"Automation plugin path '{part}' does not exist" );
			}
		}
	}

	private static void LoadAssemblyPlugins( string path, AutomationPluginContext context, List<IAutomationPlugin> loaded )
	{
		try
		{
			Assembly assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath( Path.GetFullPath( path ) );
			Type[] exportedTypes;
			try
			{
				exportedTypes = assembly.GetExportedTypes();
			}
			catch( ReflectionTypeLoadException rtle )
			{
				foreach( Exception? loaderEx in rtle.LoaderExceptions )
				{
					if( loaderEx is not null )
						HackLogger.Warn( "Automation", $"Plugin type load warning in '{path}': {loaderEx.Message}", loaderEx );
				}
				exportedTypes = rtle.Types.OfType<Type>().Where( static t => t.IsPublic ).ToArray();
			}

			IEnumerable<Type> pluginTypes = exportedTypes.Where(
				static t => typeof( IAutomationPlugin ).IsAssignableFrom( t )
					&& t is { IsAbstract: false, IsInterface: false } );
			foreach( Type type in pluginTypes )
			{
				if( Activator.CreateInstance( type ) is not IAutomationPlugin plugin )
					continue;
				plugin.Initialize( context );
				loaded.Add( plugin );
				HackLogger.Info( "Automation", $"Loaded automation plugin '{plugin.Name}' from {path}" );
				context.Registry.Events.Publish( "plugin.loaded", new { plugin.Name, path } );
			}
		}
		catch( Exception e ) when( e is BadImageFormatException or FileLoadException )
		{
			HackLogger.Warn( "Automation", $"Skipping automation plugin assembly '{path}': {e.Message}", e );
		}
		catch( Exception e )
		{
			HackLogger.Error( "Automation", $"Could not load automation plugin from '{path}': {e.Message}", e );
		}
	}
}
