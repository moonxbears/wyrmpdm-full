using System;
using System.Threading;
using System.Threading.Tasks;

using HackPDM.Full.Presentation.Configuration;
using HackPDM.Login;
using HackPDM.Presentation.Commands;
using HackPDM.Presentation.Contracts;
using HackPDM.Settings;
using HackPDM.UI.Contracts;
using HackPDM.UI.Kernel.Hosting;

using Microsoft.UI.Xaml;

namespace HackPDM.Modules;

/// <summary>
/// Full edition feature module registering the server File Types &amp; Filters viewer window,
/// transient ViewModel, page activator, command, and toolbar tool entry.
/// </summary>
public sealed class FileTypeManagerModule : IFeatureModule
{
	public const string ModuleId = "full.filetypes";
	public const string CmdOpenFileTypes = "full.cmd.fileTypes.open";

	private static readonly PluginManifest s_manifest = new(
		Id: ModuleId,
		DisplayName: "File Types & Filters",
		Version: new Version( 1, 0, 0 ),
		TargetApiVersion: new Version( 1, 0, 0 ),
		Capabilities: PluginCapability.UiSlots
			| PluginCapability.UiCustomComponents
			| PluginCapability.CommandsAndShortcuts
			| PluginCapability.ReadOnlyQueries,
		Dependencies: [ new PluginDependency( KernelModule.ModuleId ) ],
		FallbackOrder: 200,
		IsBuiltIn: true );

	private IEditionServiceProvider? _runtimeServices;

	public PluginManifest Manifest => s_manifest;

	public void RegisterSchema( ISchemaRegistry schema )
	{
		ArgumentNullException.ThrowIfNull( schema );
		schema.WindowPresets.Register( new WindowPresetRegistration(
			FullWindowPresetKeys.OdooFileTypeManagerView,
			"File Types & Filters",
			960,
			660,
			640,
			440,
			AssociatedPageType: typeof( OdooFileTypeManagerView ) ) );
	}

	public void Configure( IEditionServices services )
	{
		ArgumentNullException.ThrowIfNull( services );

		services.Ui.AddTransient( static sp => new OdooFileTypeManagerViewModel(
			sp.Pdm.Reads,
			sp.GetOptional<LoginSession>(),
			sp.Pdm.OperationLock ) );

		services.Commands.Add( new CommandDescriptor(
			CommandId: CmdOpenFileTypes,
			Title: "File Types & Filters",
			CanExecute: param => this.ResolveServices( param ) is not null,
			ExecuteAsync: this.OpenWindowAsync,
			Description: "Open the Odoo File Types & Filters inspection window." ) );

		services.Slots.Add( UiSlotKeys.FileManagerToolbarTools, new MenuContribution<FileManagerToolbarContext>(
			ContributionId: "full.tools.fileTypes",
			Kind: MenuItemKind.Action,
			Label: "File Types & Filters",
			Anchor: SlotAnchor.InGroup( "tools", 20 ),
			IconKey: "\uE8A5",
			CommandId: CmdOpenFileTypes ) );
	}

	public Task StartAsync( IEditionServiceProvider services, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( services );
		this._runtimeServices = services;

		services.GetRequired<IPageActivator>().RegisterPage(
			static sp => new OdooFileTypeManagerView( sp.GetRequired<OdooFileTypeManagerViewModel>() ),
			allowReplace: true );

		return Task.CompletedTask;
	}

	public Task StopAsync( CancellationToken ct = default )
	{
		this._runtimeServices = null;
		return Task.CompletedTask;
	}

	public ValueTask DisposeAsync()
	{
		this._runtimeServices = null;
		return ValueTask.CompletedTask;
	}

	private async Task OpenWindowAsync( object? parameter, CancellationToken ct )
	{
		IEditionServiceProvider? sp = this.ResolveServices( parameter );
		if( sp is null ) {
			return;
		}

		CancellationToken lifetimeToken = parameter is FileManagerToolbarContext toolbar
			? toolbar.LifetimeToken
			: CancellationToken.None;

		try {
			using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource( ct, lifetimeToken );
			IWindowFactory windows = sp.GetRequired<IWindowFactory>();
			WindowCreationOptions options = new(
				PresetKey: FullWindowPresetKeys.OdooFileTypeManagerView,
				TitleOverride: "File Types & Filters" );
			(OdooFileTypeManagerView Page, Window Window)? created =
				await windows.TryCreateWindowAndPageAsync<OdooFileTypeManagerView>( options, linked.Token );
			if( created is not (OdooFileTypeManagerView page, Window window ) ) {
				return;
			}
			page.StoreWindowInstance( window );
		} catch( OperationCanceledException ) {
		}
	}

	private IEditionServiceProvider? ResolveServices( object? parameter )
	{
		return parameter switch {
			FileManagerToolbarContext toolbar => toolbar.Services,
			IEditionServiceProvider provider => provider,
			_ => this._runtimeServices,
		};
	}
}