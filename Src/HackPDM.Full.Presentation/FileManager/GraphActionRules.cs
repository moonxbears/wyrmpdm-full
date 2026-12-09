using HackPDM.Core.Services;

namespace HackPDM.Full.Presentation.FileManager;

/// <summary>Full-only action rules extending Kernel File Manager capabilities.</summary>
public static class GraphActionRules
{
	public static bool CanShowInGraph( IReadOnlyList<EntryRow> selected )
	{
		for( int i = 0; i < selected.Count; i++ )
		{
			if( selected[ i ].Id is > 0 )
				return true;
		}
		return false;
	}
}
