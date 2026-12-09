using HackPDM.Adapters.GraphQl;

WebApplicationBuilder builder = WebApplication.CreateBuilder( args );
builder.Services.AddWyrmPdmGraphQl();

WebApplication app = builder.Build();
app.UseWyrmPdmGraphQlWebSockets();
app.MapWyrmPdmGraphQl();
app.Run();
