using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HackPDM.Core.Primitives;
using HackPDM.Core.Queries;
using HackPDM.Full.Graph;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Full.Presentation.FileManager;
using HackPDM.Full.Presentation.Graph;
using HackPDM.Full.Presentation.Navigation;
using HackPDM.Graph;
using HackPDM.Infrastructure;
using HackPDM.Presentation.Commands;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.Events;
using HackPDM.Presentation.Navigation;
using HackPDM.Presentation.State;
using HackPDM.UI.Contracts;
using HackPDM.UI.Kernel.Hosting;

namespace HackPDM.Modules;

/// <summary>
/// Full edition feature module registering the Dependency Graph service, page activator,
/// navigation rail page, toolbar tool, context menu action, and graph commands.
/// </summary>
public sealed class GraphFeatureModule : IFeatureModule
{
	public const string ModuleId = "full.graph";
	public const string CmdOpenGraph = "full.cmd.graph.open";
	public const string CmdShowInGraph = "full.cmd.graph.showSelected";

	private static readonly PluginManifest s_manifest = new(
		Id: ModuleId,
		DisplayName: "Dependency Graph",
		Version: new Version( 1, 0, 0 ),
		TargetApiVersion: new Version( 1, 0, 0 ),
		Capabilities: PluginCapability.UiSlots
			| PluginCapability.UiCustomComponents
			| PluginCapability.CommandsAndShortcuts
			| PluginCapability.ReadOnlyQueries,
		Dependencies:
		[
			new PluginDependency( KernelModule.ModuleId ),
			new PluginDependency( FullEditionModule.ModuleId ),
		],
		FallbackOrder: 200,
		IsBuiltIn: true );

	private IEditionServiceProvider? _runtimeServices;

	public PluginManifest Manifest => s_manifest;

	public void RegisterSchema( ISchemaRegistry schema )
	{
		ArgumentNullException.ThrowIfNull( schema );
		schema.WindowPresets.Register( new WindowPresetRegistration(
			FullWindowPresetKeys.DependencyGraph,
			"Dependency Graph",
			1480,
			880,
			760,
			520,
			DefaultMaximized: true,
			AssociatedPageType: typeof( DependencyGraphView ) ) );
	}

	public void Configure( IEditionServices services )
	{
		ArgumentNullException.ThrowIfNull( services );

		services.Ui.TryAdd<IDependencyGraphService>( static sp => new DependencyGraphService( sp.Pdm.Reads ) );
		services.Ui.AddTransient( CreateViewModel );

		services.Commands.Add( new CommandDescriptor(
			CommandId: CmdOpenGraph,
			Title: "Dependency Graph",
			CanExecute: param => this.ResolveServices( param )?.Pdm.Session.Current.IsAuthenticated == true,
			ExecuteAsync: ( param, _ ) => {
				INavigationService? navigation = param switch
				{
					FileManagerToolbarContext toolbar => toolbar.Navigation,
					FileManagerSelectionContext selection => selection.Navigation,
					_ => this.ResolveServices( param )?.GetOptional<INavigationService>(),
				};
				navigation?.NavigateTo( FullNavPageIds.DependencyGraph );
				return Task.CompletedTask;
			},
			Description: "Open the Dependency Graph workspace." ) );

		services.Commands.Add( new CommandDescriptor(
			CommandId: CmdShowInGraph,
			Title: "Show in Dependency Graph",
			CanExecute: static param => param is FileManagerSelectionContext ctx
				&& GraphActionRules.CanShowInGraph( ctx.SelectedEntries ),
			ExecuteAsync: static ( param, _ ) => {
				if( param is not FileManagerSelectionContext ctx ) {
					return Task.CompletedTask;
				}
				int[] ids = [ .. ctx.SelectedEntries.Where( static r => r.Id is > 0 ).Select( static r => r.Id!.Value ).Distinct() ];
				if( ids.Length > 0 ) {
					ctx.FileManagerState.GetGraphState().PendingGraphRoots = ids;
					ctx.Navigation.NavigateTo( FullNavPageIds.DependencyGraph );
				}
				return Task.CompletedTask;
			},
			Description: "Open the selected files as roots in the Dependency Graph." ) );

		services.Slots.Add( UiSlotKeys.NavRailPages, new NavPageContribution(
			ContributionId: "full.nav.graph",
			PageId: FullNavPageIds.DependencyGraph,
			PageType: typeof( DependencyGraphView ),
			WindowPresetKey: FullWindowPresetKeys.DependencyGraph,
			Anchor: new SlotAnchor( Order: 20 ),
			RailAutomationName: "GraphRailItem",
			Glyph: "\uE9D2",
			Label: "Graph",
			Tooltip: "Dependency Graph (Ctrl+2)",
			Colors: new NavIconColors(
				ArgbColor.FromPacked( 0xFF_79B8FF ),
				ArgbColor.FromPacked( 0xFF_99CAFF ),
				ArgbColor.FromPacked( 0xFF_1D6CC4 ),
				ArgbColor.FromPacked( 0xFF_13529E ) ),
			RequiresActiveSession: true ) );

		services.Slots.Add( UiSlotKeys.FileManagerToolbarTools, new MenuContribution<FileManagerToolbarContext>(
			ContributionId: "full.tools.graph",
			Kind: MenuItemKind.Action,
			Label: "Dependency Graph",
			Anchor: SlotAnchor.InGroup( "tools", 10 ),
			IconKey: "\uE9D2",
			CommandId: CmdOpenGraph ) );

		services.Slots.Add( UiSlotKeys.FileManagerEntryContextMenu, new MenuContribution<FileManagerSelectionContext>(
			ContributionId: "full.entry.showInGraph",
			Kind: MenuItemKind.Action,
			Label: "Show in Dependency Graph",
			Anchor: SlotAnchor.InGroup( "extensions", 10 ),
			IconKey: "\uE9D2",
			CommandId: CmdShowInGraph ) );
	}

	public Task StartAsync( IEditionServiceProvider services, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( services );
		this._runtimeServices = services;

		services.GetRequired<IPageActivator>().RegisterPage(
			static sp => new DependencyGraphView(
				sp.GetRequired<DependencyGraphViewModel>(),
				FullEditionModule.RequireFullTheme( sp ),
				sp.GetRequired<IUiConfigStore>(),
				sp.GetRequired<FileManagerState>(),
				sp ),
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

	private static DependencyGraphViewModel CreateViewModel( IEditionServiceProvider sp )
	{
		return new DependencyGraphViewModel(
			sp.GetRequired<IDependencyGraphService>(),
			sp.GetRequired<IQueryEntryDetails>(),
			sp.GetRequired<IQueryTree>(),
			sp.Pdm.Reads,
			sp.GetRequired<IPreviewImageLoader>(),
			sp.GetRequired<IUiConfigStore>(),
			sp.GetRequired<FileManagerState>(),
			( segments, fileName ) => LocateInFileManagerAsync( sp, segments, fileName ) );
	}

	private static async Task LocateInFileManagerAsync(
		IEditionServiceProvider services,
		IReadOnlyList<string> segments,
		string? fileName )
	{
		UiEventEnvelope<LocateRequestEventPayload> envelope = await services.Events.PublishAsync(
			new LocateRequestEventPayload( segments, fileName, NotifyOnFailure: true ) );
		if( envelope.IsCancelled ) {
			return;
		}

		LocateRequestEventPayload payload = envelope.Payload;
		await UiDispatcher.RunAsync( async () => {
			if( services.GetOptional<IFileManagerViewController>() is { IsViewActive: true } controller ) {
				await controller.LocateAsync( payload.Segments, payload.FileName, payload.NotifyOnFailure );
				return;
			}
			Task located = services.GetRequired<FileManagerState>().RequestLocateAsync(
				payload.Segments,
				payload.FileName,
				payload.NotifyOnFailure );
			services.GetRequired<INavigationService>().NavigateTo( NavPageId.FileManager );
			await located;
		} );
	}

	private IEditionServiceProvider? ResolveServices( object? parameter )
	{
		return parameter switch {
			FileManagerToolbarContext toolbar => toolbar.Services,
			FileManagerSelectionContext selection => selection.Services,
			IEditionServiceProvider provider => provider,
			_ => this._runtimeServices,
		};
	}
}