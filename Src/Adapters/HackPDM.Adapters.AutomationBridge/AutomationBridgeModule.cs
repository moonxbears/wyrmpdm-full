using HackPDM.Presentation.Contracts;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>
/// Opt-in feature module registering the desktop Automation Bridge services:
/// <see cref="IWindowTracker"/>, <see cref="IUiAutomationBootstrap"/>, and the
/// <see cref="AutomationAwareDialogService"/> <see cref="IDialogService"/> decorator.
/// </summary>
public sealed class AutomationBridgeModule : IFeatureModule
{
	private readonly AutomationEventHub _events = AutomationRegistry.Shared.Events;
	private readonly AutomationWindows _windows = AutomationWindows.Shared;
	private AutomationAwareDialogService? _dialogService;

	public string Id => "adapters.automation-bridge";
	public int Order => 500;

	public void Configure( IEditionServices services )
	{
		ArgumentNullException.ThrowIfNull( services );

		services.Ui.Set<IWindowTracker>( _ => _windows );
		services.Ui.Decorate<IDialogService>( ( inner, _ ) =>
			_dialogService ??= new AutomationAwareDialogService( inner, _events, _windows ) );
		services.Ui.Set<IUiAutomationBootstrap>( sp =>
		{
			_ = sp.GetRequired<IDialogService>(); // ensure decorator is instantiated if not yet resolved
			return new AutomationHost( sp, _dialogService, _windows );
		} );
	}
}
