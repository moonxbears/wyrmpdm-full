using HackPDM.Adapters.Grpc;

WebApplicationBuilder builder = WebApplication.CreateBuilder( args );
builder.Services.AddWyrmPdmGrpc();

WebApplication app = builder.Build();
app.MapWyrmPdmGrpc();
app.Run();
