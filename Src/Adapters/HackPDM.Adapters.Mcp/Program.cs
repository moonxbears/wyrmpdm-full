using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HackPDM.Adapters.Mcp;

public static class Program
{
	public static async Task<int> Main( string[] args )
	{
		McpServerLaunchOptions launchOptions = McpServerLaunchOptions.Parse( args );
		PdmExecutionPolicy policy = launchOptions.BuildEffectivePolicy();

		PdmAdapterHostBuilder hostBuilder = new PdmAdapterHostBuilder()
			.WithPolicy( policy )
			.WithGraphExtensions( launchOptions.IncludeGraphExtensions );

		if( !string.IsNullOrWhiteSpace( launchOptions.SettingsFilePath ) )
			hostBuilder.WithSettingsFile( launchOptions.SettingsFilePath );
		if( !string.IsNullOrWhiteSpace( launchOptions.VaultRootPath ) )
			hostBuilder.WithVaultRoot( launchOptions.VaultRootPath );
		if( !string.IsNullOrWhiteSpace( launchOptions.TempRootPath ) )
			hostBuilder.WithTempRoot( launchOptions.TempRootPath );
		if( !string.IsNullOrWhiteSpace( launchOptions.OdooUrl ) )
		{
			hostBuilder.WithEndpoint(
				launchOptions.OdooUrl,
				launchOptions.Database,
				launchOptions.Username,
				launchOptions.Password,
				launchOptions.UseHttps );
		}

		await using PdmAdapterHost pdmHost = hostBuilder.Build();

		if( launchOptions.Transport == McpTransportMode.Stdio )
		{
			HostApplicationBuilder builder = Host.CreateApplicationBuilder( args );
			builder.Logging.ClearProviders();
			builder.Logging.AddConsole( console =>
			{
				console.LogToStandardErrorThreshold = LogLevel.Trace;
			} );

			builder.Services.AddSingleton( pdmHost );
			builder.Services
				.AddMcpServer()
				.WithStdioServerTransport()
				.ConfigureWyrmPdmMcpServer( pdmHost, policy, "mcp-stdio" );

			using IHost app = builder.Build();
			await app.RunAsync().ConfigureAwait( false );
			return 0;
		}
		else
		{
			WebApplicationBuilder builder = WebApplication.CreateBuilder( args );
			builder.WebHost.UseUrls( launchOptions.ToBindUrl() );
			builder.Services.AddSingleton( pdmHost );
			builder.Services
				.AddMcpServer()
				.WithHttpTransport()
				.ConfigureWyrmPdmMcpServer( pdmHost, policy, "mcp-http" );

			await using WebApplication app = builder.Build();
			app.UseMcpHttpSecurity( new McpHttpSecurityOptions(
				ExpectedBearerToken: launchOptions.BearerToken,
				AllowedOrigins: launchOptions.AllowedOrigins,
				AllowLoopbackOrigins: launchOptions.AllowLoopbackOrigins ) );
			app.MapMcp( launchOptions.EndpointPath );

			Console.Error.WriteLine( $"WyrmPDM MCP HTTP server listening on {launchOptions.ToBindUrl()}{launchOptions.EndpointPath}" );
			await app.RunAsync().ConfigureAwait( false );
			return 0;
		}
	}
}
