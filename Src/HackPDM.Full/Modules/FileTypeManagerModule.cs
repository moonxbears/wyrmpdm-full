using System;
using System.Threading;

using HackPDM.Full.Presentation.Configuration;
using HackPDM.Presentation.Contracts;
using HackPDM.Settings;
using HackPDM.Windowing;

using Microsoft.UI.Xaml;

namespace HackPDM.Modules;

/// <summary>Full edition feature module registering the server File Types &amp; Filters viewer window.</summary>
public sealed class FileTypeManagerModule : IFeatureModule
{
	public string Id => "full.filetypes";
	public int Order => 200;

	public void Configure( IEditionServices services )
	{
		services.WindowPresets.Register( new WindowPresetRegistration(
			FullWindowPresetKeys.OdooFileTypeManagerView,
			"File Types & Filters",
			960,
			660,
			640,
			440,
			AssociatedPageType: typeof( OdooFileTypeManagerView ) ) );

		services.Slots.Add( UiSlotKeys.FileManagerToolbarTools, new MenuActionContribution<FileManagerToolbarContext>(
			"tool.filetypes",
			"File Types & Filters",
			"\uE8A5",
			Order: 20,
			CanExecute: static _ => true,
			ExecuteAsync: static async ( ctx, ct ) => {
				try {
					using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource( ct, ctx.LifetimeToken );
					(OdooFileTypeManagerView Page, Window Window)? created = await WindowHelper.TryCreateWindowAndPageAsync<OdooFileTypeManagerView>(
						presetName: FullWindowPresetKeys.OdooFileTypeManagerView,
						ct: linked.Token );
					if( created is not (OdooFileTypeManagerView page, Window window ) ) {
						return;
					}

					window.Title = "File Types & Filters";
					page.StoreWindowInstance( window );
				} catch( OperationCanceledException ) {
				}
			} ) );
	}
}