using HackPDM.Presentation.Contracts;
using HackPDM.UI.Contracts;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>
/// Opt-in 4-phase feature module registering the desktop Automation Bridge services:
/// <see cref="IWindowTracker"/>, <see cref="AutomationAwareDialogService"/> decorating
/// <see cref="IDialogService"/>, <see cref="IUiAutomationBootstrap"/>, and Phase 3 shell-ready initialization.
/// </summary>
public sealed class AutomationBridgeModule : IFeatureModule
{
	public const string ModuleId = "adapters.automation-bridge";

	private static readonly PluginManifest s_manifest = new(
		Id: ModuleId,
		DisplayName: "HackPDM Automation Bridge",
		Version: new Version( 1, 0, 0 ),
		TargetApiVersion: new Version( 1, 0, 0 ),
		Capabilities: PluginCapability.AutomationCommands | PluginCapability.UiCustomComponents,
		Dependencies: [ new PluginDependency( "kernel" ) ],
		FallbackOrder: 500,
		IsBuiltIn: true );

	private AutomationHost? _host;

	public PluginManifest Manifest => s_manifest;

	public void Configure( IEditionServices services )
	{
		ArgumentNullException.ThrowIfNull( services );

		services.Ui.Set( static _ => new AutomationEventHub() );
		services.Ui.Set( static sp => new AutomationRegistry( sp.GetRequired<AutomationEventHub>() ) );
		services.Ui.Set( static _ => new AutomationWindows() );
		services.Ui.Set<IWindowTracker>( static sp => sp.GetRequired<AutomationWindows>() );
		services.Ui.Set( static _ => new AutomationDialogTracker() );
		services.Ui.Decorate<IDialogService>( static ( inner, sp ) => new AutomationAwareDialogService(
			inner,
			sp.GetRequired<AutomationEventHub>(),
			sp.GetRequired<AutomationWindows>(),
			sp.GetRequired<AutomationDialogTracker>() ) );
		services.Ui.Set( static sp => new AutomationHost(
			sp,
			sp.GetRequired<AutomationRegistry>(),
			sp.GetRequired<AutomationDialogTracker>(),
			sp.GetRequired<AutomationWindows>() ) );
		services.Ui.Set<IUiAutomationBootstrap>( static sp => sp.GetRequired<AutomationHost>() );
	}

	public Task OnShellReadyAsync( IEditionServiceProvider services, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( services );
		ct.ThrowIfCancellationRequested();

		if( services.GetOptional<IUiShellHost>() is not { } shellHost ) {
			return Task.CompletedTask;
		}

		AutomationHost host = services.GetRequired<AutomationHost>();
		this._host = host;
		host.Initialize( shellHost.MainWindow );
		return Task.CompletedTask;
	}

	public Task StopAsync( CancellationToken ct = default )
	{
		AutomationHost? host = Interlocked.Exchange( ref this._host, null );
		return host is not null ? host.StopAsync( ct ) : Task.CompletedTask;
	}

	public async ValueTask DisposeAsync()
	{
		await this.StopAsync().ConfigureAwait( false );
	}
}