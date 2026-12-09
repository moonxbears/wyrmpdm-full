using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace HackPDM.Adapters.Mcp;

public static class McpServerRegistrationExtensions
{
	public static IMcpServerBuilder ConfigureWyrmPdmMcpServer(
		this IMcpServerBuilder builder,
		PdmAdapterHost host,
		PdmExecutionPolicy? serverPolicy = null,
		string transportName = "mcp" )
	{
		ArgumentNullException.ThrowIfNull( builder );
		ArgumentNullException.ThrowIfNull( host );

		PdmExecutionPolicy effectiveServerPolicy = serverPolicy ?? host.Session.Policy;
		McpToolCatalogAdapter toolCatalog = new( host.Catalog );
		McpToolExecutor executor = new( host, toolCatalog, effectiveServerPolicy, transportName );
		McpResourceHandler resources = new( host, effectiveServerPolicy, transportName );

		builder.Services.Configure<ModelContextProtocol.Server.McpServerOptions>( opts =>
		{
			opts.ServerInfo = new Implementation
			{
				Name = "wyrmpdm-mcp",
				Version = typeof( McpServerRegistrationExtensions ).Assembly.GetName().Version?.ToString() ?? "1.2.0",
			};
			opts.Capabilities ??= new ServerCapabilities();
			opts.Capabilities.Tools ??= new ToolsCapability();
			opts.Capabilities.Resources ??= new ResourcesCapability();
		} );

		return builder
			.WithListToolsHandler( ( ctx, ct ) =>
			{
				PdmExecutionPolicy combined = AdapterCallContextFactory.NarrowPolicy( host.Session.Policy, effectiveServerPolicy );
				return ValueTask.FromResult( new ListToolsResult
				{
					Tools = [ .. toolCatalog.ListVisibleTools( combined ) ],
				} );
			} )
			.WithCallToolHandler( executor.ExecuteAsync )
			.WithListResourcesHandler( resources.ListResourcesAsync )
			.WithListResourceTemplatesHandler( resources.ListResourceTemplatesAsync )
			.WithReadResourceHandler( resources.ReadResourceAsync );
	}
}
