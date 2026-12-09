using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

using HotChocolate.Execution.Configuration;

using Microsoft.Extensions.DependencyInjection;

namespace HackPDM.Adapters.GraphQl;

public static class WyrmPdmGraphQlExtensions
{
	public static IRequestExecutorBuilder AddWyrmPdmGraphQl(
		this IServiceCollection services,
		Action<PdmAdapterHostBuilder>? configure = null )
	{
		ArgumentNullException.ThrowIfNull( services );
		PdmAdapterHostBuilder builder = new();
		configure?.Invoke( builder );
		PdmAdapterHost host = builder.Build();
		return services.AddWyrmPdmGraphQl( host );
	}

	public static IRequestExecutorBuilder AddWyrmPdmGraphQl(
		this IServiceCollection services,
		PdmAdapterHost host )
	{
		ArgumentNullException.ThrowIfNull( services );
		ArgumentNullException.ThrowIfNull( host );

		services.AddHttpContextAccessor();
		services.AddSingleton( host );
		services.AddSingleton<IPdmSessionContext>( host.Session );
		services.AddSingleton<IPdmOperationLock>( host.OperationLock );
		services.AddSingleton<IPdmReadClient>( host.Reads );
		services.AddSingleton<IPdmWorkflowService>( host.Workflow );
		services.AddSingleton<IDependencyGraphService>( host.Graph );
		services.AddSingleton<IPdmEventStream>( host.Events );
		services.AddSingleton<IPdmPolicyGate>( host.PolicyGate );
		services.AddSingleton<IOperationCatalog>( host.Catalog );
		services.AddSingleton( host.Catalog );
		services.AddSingleton( host.Jobs );
		services.AddSingleton<GraphQlPolicyAuthorizer>();

		return services
			.AddGraphQLServer()
			.AddQueryType<Query>()
			.AddMutationType<Mutation>()
			.AddSubscriptionType<Subscription>()
			.AddType<PdmErrorType>()
			.AddTypeExtension<EntryTypeExtensions>()
			.AddDataLoader<EntryDetailsBatchDataLoader>()
			.AddDataLoader<VersionBatchDataLoader>()
			.AddDataLoader<DependencyGraphDataLoader>()
			.AddErrorFilter<PdmGraphQlErrorFilter>()
			.AddInMemorySubscriptions();
	}

	public static IEndpointRouteBuilder MapWyrmPdmGraphQl(
		this IEndpointRouteBuilder endpoints,
		string path = "/graphql" )
	{
		ArgumentNullException.ThrowIfNull( endpoints );
		ArgumentException.ThrowIfNullOrWhiteSpace( path );

		endpoints.MapGraphQL( path );
		return endpoints;
	}

	public static WebApplication UseWyrmPdmGraphQlWebSockets( this WebApplication app )
	{
		ArgumentNullException.ThrowIfNull( app );
		app.UseWebSockets();
		return app;
	}
}
