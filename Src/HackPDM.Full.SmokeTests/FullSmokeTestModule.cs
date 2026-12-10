using System;
using System.Threading;
using System.Threading.Tasks;

using HackPDM.Modules;
using HackPDM.Presentation.Contracts;
using HackPDM.SmokeTests.Core;
using HackPDM.UI.Kernel.Hosting;

namespace HackPDM.Full.SmokeTests;

/// <summary>Registers the Full edition smoke-test bootstrap and starts it once the shell mounts.</summary>
public sealed class FullSmokeTestModule : IFeatureModule
{
	public const string ModuleId = "full.smoke";

	private static readonly PluginManifest s_manifest = new(
		Id: ModuleId,
		DisplayName: "Full Edition Smoke Tests",
		Version: new Version( 1, 0, 0 ),
		TargetApiVersion: new Version( 1, 0, 0 ),
		Capabilities: PluginCapability.None,
		Dependencies:
		[
			new PluginDependency( KernelModule.ModuleId ),
			new PluginDependency( FullEditionModule.ModuleId ),
			new PluginDependency( GraphFeatureModule.ModuleId ),
			new PluginDependency( FileTypeManagerModule.ModuleId ),
		],
		FallbackOrder: 300,
		IsBuiltIn: true );

	public PluginManifest Manifest => s_manifest;

	public void Configure( IEditionServices services )
	{
		ArgumentNullException.ThrowIfNull( services );
		services.Ui.Set<ISmokeTestBootstrap>( static _ => new CoreSmokeBootstrap( new FullSmokeExtension() ) );
	}

	public Task OnShellReadyAsync( IEditionServiceProvider services, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( services );
		if( services.GetOptional<ISmokeTestBootstrap>() is { IsEnabled: true } smoke ) {
			smoke.Start();
		}
		return Task.CompletedTask;
	}
}