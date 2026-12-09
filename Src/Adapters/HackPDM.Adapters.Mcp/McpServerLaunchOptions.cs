using System.Collections.Frozen;
using System.Security.Cryptography;

using HackPDM.Core.Application;

namespace HackPDM.Adapters.Mcp;

public enum McpTransportMode
{
	Stdio,
	Http,
}

public sealed record McpServerLaunchOptions(
	McpTransportMode Transport = McpTransportMode.Stdio,
	string BindAddress = "127.0.0.1:5190",
	string EndpointPath = "/mcp",
	bool ReadOnly = false,
	bool AllowDestructive = false,
	bool RequirePlanConfirmationToken = true,
	IReadOnlySet<string>? DeniedOperations = null,
	string? BearerToken = null,
	IReadOnlyList<string>? AllowedOrigins = null,
	bool AllowLoopbackOrigins = true,
	string? VaultRootPath = null,
	string? TempRootPath = null,
	string? SettingsFilePath = null,
	string? OdooUrl = null,
	string? Database = null,
	string? Username = null,
	string? Password = null,
	bool UseHttps = true,
	bool IncludeGraphExtensions = true )
{
	public const string DefaultBindAddress = "127.0.0.1:5190";
	public const string TokenEnvironmentVariable = "WYRMPDM_MCP_TOKEN";

	public PdmExecutionPolicy BuildEffectivePolicy()
	{
		bool effectiveAllowDestructive = !ReadOnly && AllowDestructive;
		return new PdmExecutionPolicy(
			ReadOnly: ReadOnly,
			AllowDestructive: effectiveAllowDestructive,
			RequirePlanConfirmationToken: RequirePlanConfirmationToken,
			DeniedOperations: DeniedOperations,
			MaxConcurrentReads: PdmExecutionPolicy.HeadlessSafeDefault.MaxConcurrentReads );
	}

	public static McpServerLaunchOptions Parse( string[] args )
	{
		ArgumentNullException.ThrowIfNull( args );

		McpTransportMode transport = McpTransportMode.Stdio;
		string bind = DefaultBindAddress;
		string endpoint = "/mcp";
		bool readOnly = false;
		bool allowDestructive = PdmExecutionPolicy.HeadlessSafeDefault.AllowDestructive;
		bool requirePlanDigest = PdmExecutionPolicy.HeadlessSafeDefault.RequirePlanConfirmationToken;
		HashSet<string>? denied = null;
		string? token = Environment.GetEnvironmentVariable( TokenEnvironmentVariable );
		List<string>? allowedOrigins = null;
		string? vaultRoot = null;
		string? tempRoot = null;
		string? settingsFile = null;
		string? odooUrl = null;
		string? database = null;
		string? username = null;
		string? password = null;
		bool useHttps = true;
		bool includeGraph = true;

		for( int i = 0; i < args.Length; i++ )
		{
			string arg = args[ i ];
			switch( arg )
			{
				case "--stdio":
					transport = McpTransportMode.Stdio;
					break;
				case "--http":
					transport = McpTransportMode.Http;
					break;
				case "--bind":
					bind = RequireValue( args, ref i, "--bind" );
					break;
				case "--endpoint":
					endpoint = RequireValue( args, ref i, "--endpoint" );
					break;
				case "--read-only":
					readOnly = true;
					allowDestructive = false;
					break;
				case "--no-destructive":
					allowDestructive = false;
					break;
				case "--allow-destructive":
					if( !readOnly )
						allowDestructive = true;
					break;
				case "--require-plan-digest":
					requirePlanDigest = true;
					break;
				case "--no-require-plan-digest":
					requirePlanDigest = false;
					break;
				case "--deny":
					denied ??= new HashSet<string>( StringComparer.OrdinalIgnoreCase );
					denied.Add( RequireValue( args, ref i, "--deny" ) );
					break;
				case "--token":
					token = RequireValue( args, ref i, "--token" );
					break;
				case "--allow-origin":
					allowedOrigins ??= [];
					allowedOrigins.Add( RequireValue( args, ref i, "--allow-origin" ) );
					break;
				case "--vault-root":
					vaultRoot = RequireValue( args, ref i, "--vault-root" );
					break;
				case "--temp-root":
					tempRoot = RequireValue( args, ref i, "--temp-root" );
					break;
				case "--settings-file":
					settingsFile = RequireValue( args, ref i, "--settings-file" );
					break;
				case "--odoo-url":
					odooUrl = RequireValue( args, ref i, "--odoo-url" );
					break;
				case "--db":
					database = RequireValue( args, ref i, "--db" );
					break;
				case "--user":
					username = RequireValue( args, ref i, "--user" );
					break;
				case "--password":
					password = RequireValue( args, ref i, "--password" );
					break;
				case "--allow-plain-http":
					useHttps = false;
					break;
				case "--no-graph":
					includeGraph = false;
					break;
			}
		}

		if( transport == McpTransportMode.Http && string.IsNullOrWhiteSpace( token ) )
			token = Convert.ToHexStringLower( RandomNumberGenerator.GetBytes( 32 ) );

		return new McpServerLaunchOptions(
			Transport: transport,
			BindAddress: bind,
			EndpointPath: endpoint.StartsWith( '/' ) ? endpoint : "/" + endpoint,
			ReadOnly: readOnly,
			AllowDestructive: allowDestructive,
			RequirePlanConfirmationToken: requirePlanDigest,
			DeniedOperations: denied is { Count: > 0 } ? denied.ToFrozenSet( StringComparer.OrdinalIgnoreCase ) : null,
			BearerToken: token,
			AllowedOrigins: allowedOrigins,
			VaultRootPath: vaultRoot,
			TempRootPath: tempRoot,
			SettingsFilePath: settingsFile,
			OdooUrl: odooUrl,
			Database: database,
			Username: username,
			Password: password,
			UseHttps: useHttps,
			IncludeGraphExtensions: includeGraph );
	}

	public string ToBindUrl()
	{
		if( BindAddress.StartsWith( "http://", StringComparison.OrdinalIgnoreCase )
			|| BindAddress.StartsWith( "https://", StringComparison.OrdinalIgnoreCase ) )
		{
			return BindAddress;
		}
		return $"http://{BindAddress}";
	}

	private static string RequireValue( string[] args, ref int index, string flag )
	{
		if( index + 1 >= args.Length )
			throw new ArgumentException( $"Missing value for CLI flag '{flag}'." );
		return args[ ++index ];
	}
}
