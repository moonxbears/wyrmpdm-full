using HackPDM.Infrastructure;
using HackPDM.UI.Kernel.Hosting;

using Microsoft.UI.Xaml.Controls;

namespace HackPDM.Settings;

/// <summary>Full edition About &amp; Updates view backed by Kernel <see cref="AboutUpdatesViewModel"/>.</summary>
public sealed partial class FullAboutUpdatesView : Page
{
	public AboutUpdatesViewModel ViewModel { get; } = KernelModule.CreateAboutUpdates( HackAppHost.Services );

	public FullAboutUpdatesView()
	{
		InitializeComponent();
		OperationLockedViewModelBase.BindLifecycle( this, ViewModel );
	}
}
