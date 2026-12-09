using HackPDM.Controls;
using HackPDM.Core.Primitives;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Presentation.Contracts;
using HackPDM.Settings;
using HackPDM.Themes;
using HackPDM.UI.Kernel.Contracts;
using HackPDM.Windowing;

namespace HackPDM.Modules;

/// <summary>Full edition core overrides: Material theming, typography/fonts, smooth scrolling, branch guides, PiP preview, and Full settings sections.</summary>
public sealed class FullEditionModule : IFeatureModule
{
	public const string ThemeSectionKey = "Theme";
	public const string AccessibilitySectionKey = "Accessibility";

	public string Id => "full.edition";
	public int Order => 100;

	public void Configure( IEditionServices services )
	{
		services.Ui.Set<FullThemeService>( sp => new FullThemeService(
			sp.GetRequired<IUiConfigStore>(),
			sp.GetOptional<ISmokeTestBootstrap>() ) );
		services.Ui.Set<IThemeController>( sp => sp.GetRequired<FullThemeService>() );

		services.Ui.Set<FullTypographyService>( sp => new FullTypographyService(
			sp.GetRequired<IUiConfigStore>(),
			sp.GetRequired<IThemeController>() ) );
		services.Ui.Set<ITypographyController>( sp => sp.GetRequired<FullTypographyService>() );

		services.Ui.Set<IScrollBehavior>( _ => new SmoothScrollBehavior() );
		services.Ui.Set<IFolderTreeDecorator>( sp => new BranchGuidesFolderTreeDecorator(
			sp.GetRequired<FullThemeService>(),
			sp.GetRequired<IUiConfigStore>() ) );
		services.Ui.Set<IPreviewHost>( _ => new PipPreviewHost() );

		services.WindowPresets.Register( new WindowPresetRegistration(
			FullWindowPresetKeys.PipWindow, "Preview", 420, 320, 260, 200,
			AssociatedPageType: typeof( PipWindow ) ) );

		services.Slots.Replace( UiSlotKeys.SettingsSections, "settings.about", new SettingsSectionContribution(
			"settings.about",
			ApplicationSettingsView.AboutSectionKey,
			"About & Updates",
			"\uE895",
			ArgbColor.FromPacked( 0xFF_66C4C8 ),
			ArgbColor.FromPacked( 0xFF_157880 ),
			typeof( FullAboutUpdatesView ),
			Order: 40 ) );

		services.Slots.Add( UiSlotKeys.SettingsSections, new SettingsSectionContribution(
			"settings.theme",
			ThemeSectionKey,
			"Theme",
			"\uE790",
			ArgbColor.FromPacked( 0xFF_E09775 ),
			ArgbColor.FromPacked( 0xFF_A65632 ),
			typeof( ThemeEditorView ),
			Order: 10 ) );

		services.Slots.Add( UiSlotKeys.SettingsSections, new SettingsSectionContribution(
			"settings.accessibility",
			AccessibilitySectionKey,
			"Accessibility",
			"\uE776",
			ArgbColor.FromPacked( 0xFF_B59EE8 ),
			ArgbColor.FromPacked( 0xFF_674DA6 ),
			typeof( AccessibilitySettingsView ),
			Order: 30 ) );
	}
}
