using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HackPDM.Controls;
using HackPDM.Core.Configuration;
using HackPDM.FileManager;
using HackPDM.Full.Graph;
using HackPDM.Full.Presentation.Configuration;
using HackPDM.Full.Presentation.Navigation;
using HackPDM.Full.Theming;
using HackPDM.Graph;
using HackPDM.Login;
using HackPDM.Modules;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.Navigation;
using HackPDM.Settings;
using HackPDM.SmokeTests.Core;
using HackPDM.Themes;
using HackPDM.UI.Contracts;
using HackPDM.Windowing;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

using Windows.UI;

namespace HackPDM.Full.SmokeTests;

/// <summary>Full edition smoke-test extension adding Dependency Graph, Theme Editor, Typography, PiP, SmoothScroll, BranchGuides, and File Types checks.</summary>
public sealed class FullSmokeExtension : ICoreSmokeExtension
{
	public bool ShouldSkipVisualCapture( out string reason )
	{
		if( CoreSmokeContext.Env( FullThemeService.SmokeThemeVariable ) is { Length: > 0 } theme ) {
			reason = $"skipped in {theme} theme capture";
			return true;
		}

		reason = string.Empty;
		return false;
	}

	public IReadOnlyList<(string Name, Func<CoreSmokeContext, Task<string>> Run)> GetExtraSteps()
	{
		return
		[
			("dependency graph & themes", DependencyGraphAndThemesStepAsync),
			("full behaviors & file types", FullBehaviorsAndFileTypesStepAsync),
		];
	}

	public async Task<string> CaptureAccessibilityShotsAsync( CoreSmokeContext ctx, HackFileManagerView page )
	{
		FullTypographyService typography = FullEditionModule.RequireFullTypography( ctx.Services );
		TextSize size = Enum.TryParse( CoreSmokeContext.Env( "HACKPDM_SMOKE_TEXT_SIZE" ), out TextSize parsed )
			? parsed
			: TextSize.ExtraLarge;
		bool extras = CoreSmokeContext.Env( "HACKPDM_SMOKE_A11Y_EXTRAS" ) != "0";

		void ApplyA11y( TextSize s, bool e )
		{
			typography.SetTextSize( s );
			typography.SetHighContrastText( e );
			typography.SetComfortableRowSpacing( e );
		}

		Task<string> SnapNav<T>( NavPageId menu, string tag, Action<T>? prep = null ) where T : FrameworkElement
			=> ctx.NavigateAndSnapAsync( menu, $"{size}-{tag}", 600, prep );

		ApplyA11y( size, extras );
		string[] shots =
		[
			await ctx.SaveScreenshotAsync( page, $"{size}-entries", delayMs: 600 ),
			await SnapNav<ApplicationSettingsView>( NavPageId.Settings, "accessibility-settings",
				p => p.SelectSection( FullEditionModule.AccessibilitySectionKey ) ),
			await SnapNav<ApplicationSettingsView>( NavPageId.Settings, "theme-settings",
				p => p.SelectSection( FullEditionModule.ThemeSectionKey ) ),
			await SnapNav<DependencyGraphView>( FullNavPageIds.DependencyGraph, "graph" ),
			await SnapNav<ProfileManagerView>( NavPageId.ProfileManager, "profile-manager" ),
			await SnapNav<HackFileManagerView>( NavPageId.FileManager, "entries-again" ),
		];
		ApplyA11y( TextSize.Medium, false );
		return string.Concat( shots );
	}

	public async Task CaptureExtraVisualsAsync( CoreSmokeContext ctx, List<string> saved )
	{
		ApplicationSettingsView settings = await ctx.NavigateToAsync<ApplicationSettingsView>(
			NavPageId.Settings, "Settings loaded for Full visual checks" );

		settings.SelectSection( FullEditionModule.ThemeSectionKey );
		await ctx.WaitUntil( () => settings.FindName( "SectionFrame" ) is Microsoft.UI.Xaml.Controls.Frame,
			"Settings section frame present" );
		await ctx.SnapToAsync( saved, ctx.WindowRoot, "theme-editor", delayMs: 700 );

		settings.SelectSection( FullEditionModule.AccessibilitySectionKey );
		await ctx.SnapToAsync( saved, ctx.WindowRoot, "accessibility", delayMs: 400 );

		settings.SelectSection( ApplicationSettingsView.AboutSectionKey );
		await ctx.SnapToAsync( saved, ctx.WindowRoot, "about-updates-full", delayMs: 400 );
	}

	private static async Task<string> DependencyGraphAndThemesStepAsync( CoreSmokeContext ctx )
	{
		DependencyGraphView page = await ctx.NavigateToAsync<DependencyGraphView>(
			FullNavPageIds.DependencyGraph, "dependency graph page loaded" );
		NodeGraphView graph = page.GraphView;

		TreeData? folder = null;
		await ctx.WaitUntil(
			() => ( folder = ctx.AllTreeNodes( page.Folders ).FirstOrDefault( d => d.Name == "Assembly" ) ) is not null,
			"Assembly folder in the tree" );
		await page.OpenFolderAsync( folder!.Node! );
		await ctx.WaitUntil( () => page.Entries.Count == 5, "5 files listed in Assembly",
			() => string.Join( ", ", page.Entries.Select( e => e.Name ) ) );

		HashSet<string> Shown() => [ .. graph.Layout.Nodes.Select( n => n.Node.Name ) ];
		string Dump() => $"[{string.Join( ", ", graph.Layout.Nodes.Select( n => $"{n.Node.Name}@{n.Layer}" ) )}]";
		double X( string name ) => graph.Layout.Nodes.First( n => n.Node.Name == name ).X;
		async Task VerifyViewAsync( GraphDirection? dir, string select, string what, params string[] names )
		{
			if( dir is GraphDirection d ) {
				page.SetDirection( d );
			}

			page.SelectEntries( select );
			await ctx.WaitUntil( () => Shown().SetEquals( names ) && page.PendingLoad is { IsCompleted: true }, what, Dump );
			await ctx.WaitStable( () => graph.Layout.Nodes.Count + page.Roots.Count * 1000 );
			CoreSmokeContext.Require( Shown().SetEquals( names ), $"{what}: shows {Dump()}" );
		}

		await VerifyViewAsync( null, "frame.sldasm", "children of frame.sldasm",
			"frame.sldasm", "arm.sldasm", "bolt.sldprt", "plate.sldprt" );
		CoreSmokeContext.Require( graph.Layout.Nodes.All( n => n.Node.Name == "frame.sldasm" || n.X > X( "frame.sldasm" ) ),
			$"frame.sldasm is not leftmost: {Dump()}" );
		CoreSmokeContext.Require( X( "bolt.sldprt" ) > X( "arm.sldasm" ), $"bolt is not right of arm (it is used through arm): {Dump()}" );
		CoreSmokeContext.Require( graph.Layout.Edges.Count == 4, $"expected 4 links, got {graph.Layout.Edges.Count}" );

		await VerifyViewAsync( GraphDirection.Parents, "bolt.sldprt", "parents of bolt.sldprt",
			"bolt.sldprt", "arm.sldasm", "frame.sldasm", "frame.slddrw" );
		CoreSmokeContext.Require( graph.Layout.Nodes.All( n => n.Node.Name == "bolt.sldprt" || n.X < X( "bolt.sldprt" ) ),
			$"bolt.sldprt is not rightmost: {Dump()}" );

		await VerifyViewAsync( GraphDirection.Both, "arm.sldasm", "both around arm.sldasm",
			"arm.sldasm", "frame.sldasm", "frame.slddrw", "bolt.sldprt", "plate.sldprt" );
		CoreSmokeContext.Require( X( "frame.sldasm" ) < X( "arm.sldasm" ) && X( "arm.sldasm" ) < X( "plate.sldprt" ),
			$"arm.sldasm is not in the middle: {Dump()}" );

		page.SetDirection( GraphDirection.Children );
		page.SetSelectAll( true );
		await ctx.WaitUntil( () => page.Roots.Count == 5 && page.PendingLoad is { IsCompleted: true },
			"all 5 files as roots", () => $"{page.Roots.Count} roots" );

		await VerifyViewAsync( null, "frame.slddrw", "children of frame.slddrw",
			"frame.slddrw", "frame.sldasm", "arm.sldasm", "bolt.sldprt", "plate.sldprt" );
		(double Zoom, double X, double Y) before = graph.View;
		graph.ZoomBy( 2 );
		graph.PanBy( 30, -20 );
		(double Zoom, double X, double Y) after = graph.View;
		CoreSmokeContext.Require( Math.Abs( after.Zoom - Math.Min( before.Zoom * 2, NodeGraphView.MaxZoom ) ) <= 1e-6,
			$"zoom {before.Zoom} -> {after.Zoom}" );
		graph.Fit();
		CoreSmokeContext.Require( Math.Abs( graph.View.Zoom - before.Zoom ) <= 1e-6,
			$"fit gave {graph.View.Zoom}, first fit was {before.Zoom}" );

		List<double> sizes = [ .. graph.Layout.Nodes.OrderBy( n => n.Node.Size ).Select( n => n.Width ) ];
		CoreSmokeContext.Require( sizes.SequenceEqual( sizes.Order() ) && sizes[ 0 ] < sizes[ ^1 ], "boxes do not grow with the file size" );

		int frameAsm = graph.Layout.Nodes.First( n => n.Node.Name == "frame.sldasm" ).Node.Id;
		page.ShowDetailTab( "History" );
		graph.SelectNode( frameAsm );
		await ctx.WaitUntil( () => page.DetailsOpen && page.HistoryRows.Count == 1,
			"details of frame.sldasm with 1 history row", () => $"open={page.DetailsOpen} history={page.HistoryRows.Count}" );
		string card = page.DetailsText;
		foreach( string expected in (string[])[
			"frame.sldasm", "SolidWorks assembly", "1 version", "Not checked out",
			@"root\Projects\Assembly", "2 files: arm.sldasm, bolt.sldprt", "frame.slddrw",
		] ) {
			CoreSmokeContext.Require( card.Contains( expected ), $"info card lacks '{expected}': {card}" );
		}

		foreach( (string tab, Func<int> count, int expected, string what) in ((string, Func<int>, int, string)[])[
			("Dependents", () => page.ChildRows.Count, 2, "Dependents table: arm and bolt"),
			("Where Used", () => page.ParentRows.Count, 1, "Where Used table: frame.slddrw"),
			("History", () => page.HistoryRows.Count, 1, "History table again"),
		] ) {
			page.ShowDetailTab( tab );
			await ctx.WaitUntil( () => count() == expected, what, () => $"{count()} rows" );
		}

		await ctx.WaitUntil( () => page.DetailsText.StartsWith( "no preview" ), "preview looked up", () => page.DetailsText );

		string shot = await ctx.SaveScreenshotAsync( page ) + await ThemeChecksAsync( ctx, page, frameAsm );
		graph.SelectNode( frameAsm );
		page.CloseDetailsForTest();
		CoreSmokeContext.Require( !page.DetailsOpen, "details did not close" );
		return $"children/parents/both laid out, 5 roots with select all, zoom {before.Zoom:0.00}->{after.Zoom:0.00}, details card + tables{shot}";
	}

	private static async Task<string> ThemeChecksAsync( CoreSmokeContext ctx, DependencyGraphView page, int fileId )
	{
		FullThemeService theme = FullEditionModule.RequireFullTheme( ctx.Services );
		NodeGraphView graph = page.GraphView;
		ResourceDictionary resources = Application.Current.Resources;
		FrameworkElement root = ctx.WindowRoot;

		uint Argb( string key )
		{
			Color c = ( (SolidColorBrush)resources[ key ] ).Color;
			return (uint)c.A << 24 | (uint)c.R << 16 | (uint)c.G << 8 | c.B;
		}

		double Corner( string key ) => ( (CornerRadius)resources[ key ] ).TopLeft;
		void Check( bool ok, string what ) => CoreSmokeContext.Require( ok, $"{theme.Palette} + {theme.Form}: {what}" );
		void CheckNoRestart( string why ) => Check( !theme.NeedsRestart && !theme.StyleNeedsRestart, why );
		void CheckColors( AppPalette p, AppForm f, bool checkBrushes = true )
		{
			if( checkBrushes ) {
				foreach( (string key, uint argb) in p.Brushes ) {
					Check( Argb( key ) == argb, $"{key} is {Argb( key ):X8}, the preset says {argb:X8}" );
				}
			}

			Check( Argb( FullThemeService.PanelStrokeKey ) == ThemePresets.PanelStroke( p, f ), "panel border color" );
		}

		if( CoreSmokeContext.Env( FullThemeService.SmokeThemeVariable ) is { Length: > 0 } startup ) {
			AppPalette p = ThemePresets.Palette( theme.Palette );
			AppForm f = ThemePresets.Form( theme.Form );
			Check( $"{theme.Palette}:{theme.Form}" == startup, $"started as {theme.Palette}:{theme.Form}, asked for {startup}" );
			Check( Application.Current.RequestedTheme == ( p.IsDark ? ApplicationTheme.Dark : ApplicationTheme.Light ), "base theme" );
			Check( Corner( FullThemeService.PanelCornerKey ) == f.PanelCornerRadius, "panel corners" );
			Check( Corner( "ControlCornerRadius" ) == f.ControlCornerRadius, "control corners" );
			CheckNoRestart( "a restart asked for right after starting" );
			CheckColors( p, f );
			Check( graph.Theme == theme.GraphTheme, "graph colors" );

			string tag = startup.Replace( ':', '-' ).ToLowerInvariant();
			string shots = await ctx.SaveScreenshotAsync( root, $"{tag}-graph" )
				+ await ctx.NavigateAndSnapAsync<HackFileManagerView>(
					NavPageId.FileManager, $"{tag}-files", ready: fm => fm.ViewModel.IsListLoaded, wholeWindow: true )
				+ await ctx.NavigateAndSnapAsync<ApplicationSettingsView>(
					NavPageId.Settings, $"{tag}-settings", delayMs: 1000, wholeWindow: true );
			return $"; started as {startup}: density, corners, colors as the preset{shots}";
		}

		PaletteName startPalette = theme.Palette;
		FormName startForm = theme.Form;
		GraphTheme startGraphTheme = theme.GraphTheme;
		uint startPage = Argb( "ApplicationPageBackgroundThemeBrush" );
		bool startupDark = Application.Current.RequestedTheme == ApplicationTheme.Dark;
		List<string> seen = [];

		foreach( (PaletteName palette, FormName form) in ((PaletteName, FormName)[])[
			(PaletteName.NavyBlue, FormName.Fancy),
			(PaletteName.Light, FormName.Modern),
			(PaletteName.Dark, FormName.Compact),
		] ) {
			theme.SetPalette( palette );
			theme.SetForm( form );
			AppPalette p = ThemePresets.Palette( palette );
			AppForm f = ThemePresets.Form( form );
			await ctx.WaitUntil( () => graph.Theme == theme.GraphTheme && graph.Layout.Nodes.Count == 5,
				$"{palette} + {form} graph drawn",
				() => $"{graph.Theme.Palette.Name} + {graph.Theme.Form.Name}, {graph.Layout.Nodes.Count} boxes" );
			Check( graph.SelectedNode?.Id == fileId && page.DetailsOpen, "the clicked file's details were lost" );
			NodeBox box = graph.Layout.Find( fileId )!;
			Check( Math.Abs( box.Width - GraphLayout.BoxSize( box.Node.Size, graph.Theme.Form.Layout ).Width ) < 0.01,
				"graph box size" );
			bool live = p.IsDark == startupDark;
			Check( theme.NeedsRestart != live, live ? "asks for a restart" : "should ask for a restart (other base theme)" );
			CheckColors( p, f, live );
			Check( root.RequestedTheme == ( p.IsDark ? ElementTheme.Dark : ElementTheme.Light ), "window preview theme" );
			Check( theme.StyleNeedsRestart, "a style switch should ask for a restart (controls)" );
			seen.Add( $"{palette}+{form}{( live ? " live" : " preview" )}"
				+ await ctx.SaveScreenshotAsync( root, $"live-{palette}-{form}".ToLowerInvariant() ) );
		}

		theme.SetPalette( startPalette );
		theme.SetForm( startForm );
		await ctx.WaitUntil( () => graph.Theme == startGraphTheme, $"back to {startPalette} + {startForm}" );
		Check( Argb( "ApplicationPageBackgroundThemeBrush" ) == startPage, "startup colors not restored" );
		CheckNoRestart( "still asks for a restart after switching back" );
		return "; themes: " + string.Join( ", ", seen );
	}

	private static async Task<string> FullBehaviorsAndFileTypesStepAsync( CoreSmokeContext ctx )
	{
		IScrollBehavior scroll = ctx.Services.GetRequired<IScrollBehavior>();
		IReadOnlyList<IFolderTreeNodeAdorner> adorners = ctx.Services.GetAll<IFolderTreeNodeAdorner>();
		IPreviewHost previewHost = ctx.Services.GetRequired<IPreviewHost>();
		CoreSmokeContext.Require( scroll is SmoothScrollBehavior, $"expected SmoothScrollBehavior, got {scroll.GetType().Name}" );
		CoreSmokeContext.Require( adorners.Any( static a => a is BranchGuidesFolderTreeDecorator ), "expected BranchGuidesFolderTreeDecorator in IFolderTreeNodeAdorner collection" );
		CoreSmokeContext.Require( previewHost is PipPreviewHost && previewHost.SupportsPopOut, "expected PipPreviewHost with SupportsPopOut" );

		FullThemeService theme = FullEditionModule.RequireFullTheme( ctx.Services );
		bool initialLines = theme.ShowTreeBranchLines;
		theme.SetShowTreeBranchLines( !initialLines, persistImmediately: false );
		CoreSmokeContext.Require( theme.ShowTreeBranchLines == !initialLines, "branch lines did not toggle" );
		theme.SetShowTreeBranchLines( initialLines, persistImmediately: false );

		using CancellationTokenSource windowCts = new( TimeSpan.FromSeconds( 15 ) );
		IWindowFactory windowFactory = ctx.Services.GetRequired<IWindowFactory>();
		(OdooFileTypeManagerView Page, Window Window)? created = await windowFactory.TryCreateWindowAndPageAsync<OdooFileTypeManagerView>(
			new WindowCreationOptions( PresetKey: FullWindowPresetKeys.OdooFileTypeManagerView ),
			windowCts.Token );
		CoreSmokeContext.Require( created is not null, "OdooFileTypeManagerView window failed to open" );
		(OdooFileTypeManagerView fileTypesPage, Window fileTypesWindow) = created!.Value;
		fileTypesPage.StoreWindowInstance( fileTypesWindow );
		await ctx.WaitUntil(
			() => fileTypesPage.IsLoaded && fileTypesPage.ViewModel.CountSummaryText.Length > 0,
			"OdooFileTypeManagerView loaded" );
		string initialScanStatus = fileTypesPage.ViewModel.UnknownScanStatusText;
		await fileTypesPage.ViewModel.RefreshCommand.ExecuteAsync( null );
		await fileTypesPage.ViewModel.ScanVaultCommand.ExecuteAsync( null );
		CoreSmokeContext.Require(
			!string.Equals( fileTypesPage.ViewModel.UnknownScanStatusText, initialScanStatus, StringComparison.Ordinal ),
			$"OdooFileTypeManagerView UnknownScanStatusText did not transition after scan: '{fileTypesPage.ViewModel.UnknownScanStatusText}'" );
		int typeCount = fileTypesPage.ViewModel.FilteredTypes.Count;
		int filterCount = fileTypesPage.ViewModel.FilteredEntryFilters.Count;
		fileTypesWindow.Close();

		return $"SmoothScroll + BranchGuides + PiP verified; OdooFileTypeManager showed {typeCount} types / {filterCount} filters";
	}
}