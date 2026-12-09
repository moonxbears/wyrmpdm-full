using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

using Microsoft.Extensions.DependencyInjection;

namespace HackPDM.Adapters.Grpc;

public static class WyrmPdmGrpcExtensions
{
	public static IServiceCollection AddWyrmPdmGrpc(
		this IServiceCollection services,
		Action<PdmAdapterHostBuilder>? configure = null )
	{
		ArgumentNullException.ThrowIfNull( services );
		PdmAdapterHostBuilder builder = new();
		configure?.Invoke( builder );
		PdmAdapterHost host = builder.Build();
		return services.AddWyrmPdmGrpc( host );
	}

	public static IServiceCollection AddWyrmPdmGrpc(
		this IServiceCollection services,
		PdmAdapterHost host )
	{
		ArgumentNullException.ThrowIfNull( services );
		ArgumentNullException.ThrowIfNull( host );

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
		services.AddSingleton<PdmPolicyInterceptor>();

		services.AddGrpc( options =>
		{
			options.Interceptors.Add<PdmPolicyInterceptor>();
			options.EnableDetailedErrors = false;
		} );

		return services;
	}

	public static IEndpointRouteBuilder MapWyrmPdmGrpc( this IEndpointRouteBuilder endpoints )
	{
		ArgumentNullException.ThrowIfNull( endpoints );

		endpoints.MapGrpcService<PdmQueryGrpcService>();
		endpoints.MapGrpcService<PdmWorkflowGrpcService>();
		endpoints.MapGrpcService<PdmEventGrpcService>();
		endpoints.MapGrpcService<PdmGraphGrpcService>();

		return endpoints;
	}
}
