using System;

using HackPDM.Presentation.Contracts;
using HackPDM.UI.Contracts;

using Microsoft.UI.Xaml;

namespace HackPDM.Controls;

/// <summary>Full edition scroll behavior delegating to <see cref="SmoothScroll"/> with injected typography sizing.</summary>
public sealed class SmoothScrollBehavior : IScrollBehavior, IDisposable
{
	public SmoothScrollBehavior( Func<ITypographyController?>? typographyResolver = null )
	{
		SmoothScroll.ConfigureTypography( typographyResolver );
	}

	public IDisposable Attach( FrameworkElement host, ScrollProfile profile )
	{
		ArgumentNullException.ThrowIfNull( host );
		SmoothScroll.SetIsEnabled( host, true );
		if( profile is ScrollProfile.EntryList or ScrollProfile.FolderTree ) {
			SmoothScroll.SetDisableContainerTransitions( host, true );
		}
		return DisposeAction.Create( () => SmoothScroll.SetIsEnabled( host, false ) );
	}

	public void Dispose()
	{
		SmoothScroll.ConfigureTypography( null );
	}
}