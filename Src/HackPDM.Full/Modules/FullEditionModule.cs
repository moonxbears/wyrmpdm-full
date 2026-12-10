using System;
using System.Threading;
using System.Threading.Tasks;

using HackPDM.Controls;
using HackPDM.Core.Primitives;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Login;
using HackPDM.Presentation.Commands;
using HackPDM.Presentation.Contracts;
using HackPDM.Settings;
using HackPDM.Themes;
using HackPDM.UI.Contracts;
using HackPDM.UI.Kernel.Hosting;
using HackPDM.Windowing;

namespace HackPDM.Modules;

/// <summary>
/// Full edition core module: schema/preset registration, Material theming, typography/fonts,
/// smooth scrolling, branch-guide adorners, PiP preview actions, edition branding, and Full settings sections.
/// </summary>
public sealed class FullEditionModule : IFeatureModule
{
	public const string ModuleId = "full.edition";
	public const string ThemeSectionKey = "Theme";
	public const string AccessibilitySectionKey = "Accessibility";
	public const string CmdTogglePreviewPopOut = "full.cmd.preview.togglePopOut";

	private static readonly PluginManifest s_manifest = new(
		Id: ModuleId,
		DisplayName: "HackPDM Full Edition",
		Version: new Version( 1, 0, 0 ),
		TargetApiVersion: new Version( 1, 0, 0 ),
		Capabilities: PluginCapability.UiSlots
			| PluginCapability.UiCustomComponents
			| PluginCapability.CommandsAndShortcuts
			| PluginCapability.ThemeAndResources,
		Dependencies: [ new PluginDependency( KernelModule.ModuleId ) ],
		FallbackOrder: 100,
		IsBuiltIn: true );

	private IEditionServiceProvider? _runtimeServices;

	public PluginManifest Manifest => s_manifest;

	public void RegisterSchema( ISchemaRegistry schema )
	{
		ArgumentNullException.ThrowIfNull( schema );
		FullUiConfigExtensions.RegisterSchema( schema );
		schema.WindowPresets.Register( new WindowPresetRegistration(
			FullWindowPresetKeys.PipWindow,
			"Preview",
			420,
			320,
			260,
			200,
			AssociatedPageType: typeof( PipWindow ) ) );
	}

	public void Configure( IEditionServices services )
	{
		ArgumentNullException.ThrowIfNull( services );

		services.Ui.Set<IThemeController>( static sp => new FullThemeService(
			sp.GetRequired<IUiConfigStore>(),
			sp.GetOptional<ISmokeTestBootstrap>(),
			sp.GetOptional<IResourceRegistry>() ) );

		services.Ui.Set<ITypographyController>( static sp => new FullTypographyService(
			sp.GetRequired<IUiConfigStore>(),
			sp.GetRequired<IThemeController>(),
			sp.GetOptional<IFontRegistry>(),
			sp.GetOptional<IResourceRegistry>() ) );

		services.Ui.Set<IScrollBehavior>( static sp => new SmoothScrollBehavior(
			() => sp.GetOptional<ITypographyController>() ) );

		services.Ui.Add<IFolderTreeNodeAdorner>( static sp => new BranchGuidesFolderTreeDecorator(
			RequireFullTheme( sp ) ) );

		services.Ui.Set<IPreviewHost>( static sp => new PipPreviewHost(
			sp.GetOptional<IThemeController>(),
			sp.GetOptional<ITypographyController>() ) );

		services.Ui.Add<IPreviewActionProvider>( static sp => ( PipPreviewHost )sp.GetRequired<IPreviewHost>() );

		services.Ui.Set<IEditionBranding>( static _ => new EditionBranding(
			EditionName: "HackPDM Full",
			ProductDisplayName: "HackPDM Full",
			Description: "Full-featured, local-first product data management (PDM) desktop client for CAD & Odoo, including Dependency Graph, Material Theme Editor, Typography, and Picture-in-Picture preview.",
			RepositoryUrl: "https://github.com/moonxbears/wyrmpdm-full",
			ReleasesUrl: "https://github.com/moonxbears/wyrmpdm-full/releases",
			SupportUrl: "https://github.com/moonxbears/wyrmpdm-full/issues",
			Tagline: "Version details, software updates, and diagnostics." ) );

		services.Ui.AddTransient( static sp => new ThemeEditorViewModel(
			RequireFullTheme( sp ),
			sp.GetOptional<LoginSession>() ) );

		services.Commands.Add( new CommandDescriptor(
			CommandId: CmdTogglePreviewPopOut,
			Title: "Pop Out Preview",
			CanExecute: param => this.ResolvePreviewHost( param ) is { SupportsPopOut: true },
			ExecuteAsync: ( param, _ ) => {
				if( this.ResolvePreviewHost( param ) is PipPreviewHost pip ) {
					pip.TogglePopOut();
				}
				return Task.CompletedTask;
			},
			Description: "Pop the File Manager preview into a floating Picture-in-Picture window.",
			AllowWhileUiLocked: true ) );

		services.Slots.Add( UiSlotKeys.FolderTreeHeaderActions, new ToolbarItemContribution<FolderSelectionContext>(
			ContributionId: BranchLinesToggleComponentFactory.ComponentFactoryKey,
			Kind: ToolbarItemKind.CustomElement,
			Label: string.Empty,
			Anchor: SlotAnchor.Before( "kernel.tree.expandAll" ),
			Tooltip: "Show or hide branching guide lines",
			CustomComponentFactoryKey: BranchLinesToggleComponentFactory.ComponentFactoryKey ) );

		services.Slots.Add( UiSlotKeys.FileManagerPreviewActions, new ToolbarItemContribution<FileManagerSelectionContext>(
			ContributionId: PipPreviewHost.ActionProviderId,
			Kind: ToolbarItemKind.Button,
			Label: string.Empty,
			Anchor: new SlotAnchor( Order: 20 ),
			IconKey: "\uE8A7",
			Tooltip: "Pop preview into Picture-in-Picture window",
			CommandId: CmdTogglePreviewPopOut ) );

		services.Slots.Add( UiSlotKeys.SettingsSections, new SettingsSectionContribution(
			ContributionId: "full.settings.theme",
			SectionKey: ThemeSectionKey,
			Header: "Theme",
			Glyph: "\uE790",
			DarkTint: ArgbColor.FromPacked( 0xFF_E09775 ),
			LightTint: ArgbColor.FromPacked( 0xFF_A65632 ),
			PageType: typeof( ThemeEditorView ),
			Anchor: SlotAnchor.InGroup( "general", 10 ) ) );

		services.Slots.Add( UiSlotKeys.SettingsSections, new SettingsSectionContribution(
			ContributionId: "full.settings.accessibility",
			SectionKey: AccessibilitySectionKey,
			Header: "Accessibility",
			Glyph: "\uE776",
			DarkTint: ArgbColor.FromPacked( 0xFF_B59EE8 ),
			LightTint: ArgbColor.FromPacked( 0xFF_674DA6 ),
			PageType: typeof( AccessibilitySettingsView ),
			Anchor: SlotAnchor.InGroup( "general", 30 ) ) );

		services.Slots.Add( UiSlotKeys.SettingsAboutSections, new SettingsCardContribution(
			ContributionId: "full.about.edition",
			CardKey: "fullEditionFeatures",
			Title: "HackPDM Full Edition",
			Anchor: new SlotAnchor( Order: 10 ),
			Description: "Includes interactive Dependency Graph visualization, Material 3 Theme Editor with live color overrides, bundled typography & accessibility scaling, smooth scroll & tree branch guides, Picture-in-Picture preview, and File Types & Filters inspection.",
			IconKey: "\uE734" ) );
	}

	public Task StartAsync( IEditionServiceProvider services, CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( services );
		this._runtimeServices = services;

		IResourceRegistry resources = services.GetRequired<IResourceRegistry>();
		IFontRegistry fonts = services.GetRequired<IFontRegistry>();
		FullThemeService theme = RequireFullTheme( services );
		FullTypographyService typography = RequireFullTypography( services );

		theme.AttachResourceRegistry( resources );
		typography.AttachRegistries( fonts, resources );

		IPageActivator pages = services.GetRequired<IPageActivator>();
		pages.RegisterPage(
			static sp => new ThemeEditorView( sp.GetRequired<ThemeEditorViewModel>() ),
			allowReplace: true );
		pages.RegisterPage(
			static sp => new AccessibilitySettingsView( RequireFullTypography( sp ) ),
			allowReplace: true );

		IUiComponentRegistry components = services.GetRequired<IUiComponentRegistry>();
		components.RegisterFactory(
			new BranchLinesToggleComponentFactory( theme, services.GetRequired<IUiConfigStore>() ),
			allowReplace: true );

		return Task.CompletedTask;
	}

	public Task StopAsync( CancellationToken ct = default )
	{
		if( this._runtimeServices?.GetOptional<IPreviewHost>() is PipPreviewHost pip ) {
			pip.ClosePopOut();
		}
		this._runtimeServices = null;
		return Task.CompletedTask;
	}

	public ValueTask DisposeAsync()
	{
		this._runtimeServices = null;
		return ValueTask.CompletedTask;
	}

	internal static FullThemeService RequireFullTheme( IEditionServiceProvider services )
	{
		ArgumentNullException.ThrowIfNull( services );
		return services.GetRequired<IThemeController>() as FullThemeService
			?? throw new InvalidOperationException( "FullThemeService is required as the active IThemeController in Full edition." );
	}

	internal static FullTypographyService RequireFullTypography( IEditionServiceProvider services )
	{
		ArgumentNullException.ThrowIfNull( services );
		return services.GetRequired<ITypographyController>() as FullTypographyService
			?? throw new InvalidOperationException( "FullTypographyService is required as the active ITypographyController in Full edition." );
	}

	private IPreviewHost? ResolvePreviewHost( object? parameter )
	{
		IEditionServiceProvider? sp = parameter switch
		{
			FileManagerSelectionContext ctx => ctx.Services,
			IEditionServiceProvider provider => provider,
			_ => this._runtimeServices,
		};
		return sp?.GetOptional<IPreviewHost>();
	}
}