using Microsoft.AspNetCore.Builder;

namespace HackPDM.Adapters.Rest;

public static class Program
{
	public static async Task Main( string[] args )
	{
		WebApplicationBuilder builder = WebApplication.CreateBuilder( args );
		builder.Services.ConfigureWyrmPdmRestServices();

		await using WebApplication app = builder.Build();
		app.MapWyrmPdmRestEndpoints();
		await app.RunAsync().ConfigureAwait( false );
	}
}
