using HackPDM.Modules;
using HackPDM.UI.Kernel.Hosting;

namespace HackPDM;

public sealed partial class HackApp
{
	partial void ConfigureEditionModules( HackAppHostBuilder builder )
	{
		builder.AddModule( new FullEditionModule() );
		builder.AddModule( new GraphFeatureModule() );
		builder.AddModule( new FileTypeManagerModule() );
#if SMOKE_TESTS
		builder.AddModule( new HackPDM.Full.SmokeTests.FullSmokeTestModule() );
#endif
#if AUTOMATION_ADAPTER
		builder.AddModule( new HackPDM.Adapters.AutomationBridge.AutomationBridgeModule() );
#endif
	}
}
