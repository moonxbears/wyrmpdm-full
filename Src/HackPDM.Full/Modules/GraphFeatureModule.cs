using System.Linq;
using System.Threading.Tasks;

using HackPDM.Core.Primitives;
using HackPDM.Full.Graph;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Full.Presentation.FileManager;
using HackPDM.Full.Presentation.Graph;
using HackPDM.Full.Presentation.Navigation;
using HackPDM.Graph;
using HackPDM.Presentation.Contracts;

namespace HackPDM.Modules;

/// <summary>Full edition feature module registering Dependency Graph service, nav rail page, toolbar tool, and context menu action.</summary>
public sealed class GraphFeatureModule : IFeatureModule
{
	public string Id => "full.graph";
	public int Order => 200;

	public void Configure( IEditionServices services )
	{
		services.Ui.TryAdd<IDependencyGraphService>( sp => new DependencyGraphService( sp.Pdm.Reads ) );

		services.WindowPresets.Register( new WindowPresetRegistration(
			FullWindowPresetKeys.DependencyGraph,
			"Dependency Graph",
			1480,
			880,
			760,
			520,
			DefaultMaximized: true,
			AssociatedPageType: typeof( DependencyGraphView ) ) );

		services.Slots.Add( UiSlotKeys.NavRailPages, new NavPageContribution(
			"nav.graph",
			FullNavPageIds.DependencyGraph,
			typeof( DependencyGraphView ),
			FullWindowPresetKeys.DependencyGraph,
			Order: 20,
			"GraphRailItem",
			"\uE9D2",
			"Graph",
			"Dependency Graph (Ctrl+2)",
			new NavIconColors(
				ArgbColor.FromPacked( 0xFF_79B8FF ),
				ArgbColor.FromPacked( 0xFF_99CAFF ),
				ArgbColor.FromPacked( 0xFF_1D6CC4 ),
				ArgbColor.FromPacked( 0xFF_13529E ) ),
			RequiresActiveSession: true ) );

		services.Slots.Add( UiSlotKeys.FileManagerToolbarTools, new MenuActionContribution<FileManagerToolbarContext>(
			"tool.graph",
			"Dependency Graph",
			"\uE9D2",
			Order: 10,
			CanExecute: static ctx => ctx.Services.Pdm.Session.Current.IsAuthenticated,
			ExecuteAsync: static ( ctx, _ ) =>
			{
				ctx.Navigation.NavigateTo( FullNavPageIds.DependencyGraph );
				return Task.CompletedTask;
			} ) );

		services.Slots.Add( UiSlotKeys.FileManagerEntryContextMenu, new MenuActionContribution<FileManagerSelectionContext>(
			"entry.graph",
			"Show in Dependency Graph",
			"\uE9D2",
			Order: 50,
			SeparatorBefore: true,
			CanExecute: static ctx => GraphActionRules.CanShowInGraph( ctx.SelectedEntries ),
			ExecuteAsync: static ( ctx, _ ) =>
			{
				int[] ids = [ .. ctx.SelectedEntries.Where( static r => r.Id is > 0 ).Select( static r => r.Id!.Value ).Distinct() ];
				if( ids.Length > 0 )
				{
					ctx.FileManagerState.GetGraphState().PendingGraphRoots = ids;
					ctx.Navigation.NavigateTo( FullNavPageIds.DependencyGraph );
				}
				return Task.CompletedTask;
			} ) );
	}
}
