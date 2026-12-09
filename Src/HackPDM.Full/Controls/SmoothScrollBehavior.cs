using System;

using HackPDM.Presentation.Contracts;
using HackPDM.UI.Kernel.Contracts;

using Microsoft.UI.Xaml;

namespace HackPDM.Controls;

/// <summary>Full edition scroll behavior delegating to <see cref="SmoothScroll"/>.</summary>
public sealed class SmoothScrollBehavior : IScrollBehavior
{
	public IDisposable Attach( FrameworkElement host, ScrollProfile profile )
	{
		SmoothScroll.SetIsEnabled( host, true );
		if( profile is ScrollProfile.EntryList or ScrollProfile.FolderTree )
			SmoothScroll.SetDisableContainerTransitions( host, true );
		return new DetachHandle( host );
	}

	private sealed class DetachHandle( FrameworkElement host ) : IDisposable
	{
		public void Dispose() => SmoothScroll.SetIsEnabled( host, false );
	}
}
