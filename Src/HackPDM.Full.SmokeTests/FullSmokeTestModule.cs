using HackPDM.Presentation.Contracts;
using HackPDM.SmokeTests.Core;

namespace HackPDM.Full.SmokeTests;

/// <summary>Registers the Full edition smoke-test bootstrap wrapping Kernel steps with Full feature checks.</summary>
public sealed class FullSmokeTestModule : IFeatureModule
{
	public string Id => "full.smoke";
	public int Order => 300;

	public void Configure( IEditionServices services )
		=> services.Ui.Set<ISmokeTestBootstrap>( _ => new CoreSmokeBootstrap( new FullSmokeExtension() ) );
}
