using System.ComponentModel;
using System.Text.RegularExpressions;

using HackPDM.Core.Contracts;
using HackPDM.Core.Odoo;
using HackPDM.Core.Odoo.Models;
using HackPDM.Core.Services;

namespace HackPDM.Full.Presentation.Settings;

[Bindable( true )]
public sealed record UnknownExtensionRow
{
	public UnknownExtensionRow()
	{
	}

	public UnknownExtensionRow(
		string Extension,
		int FileCount,
		string SamplePath,
		string SamplePaths = "" )
	{
		this.Extension = Extension;
		this.FileCount = FileCount;
		this.SamplePath = SamplePath;
		this.SamplePaths = SamplePaths;
	}

	public string Extension { get; set; } = string.Empty;
	public int FileCount { get; set; }
	public string SamplePath { get; set; } = string.Empty;
	public string SamplePaths { get; set; } = string.Empty;
}

public sealed record OdooSessionEpoch(
	object DefaultsInstance,
	int OdooId,
	string? Url,
	string? Db,
	string? User,
	OdooLookupCache LookupsSnapshot,
	bool IsLoggedIn,
	string? Account );

/// <summary>Pure WinUI-free lookup cache validation, session epoch guarding, row building, and filtering rules.</summary>
public static class OdooFileTypeRules
{
	public static OdooSessionEpoch CaptureEpoch( OdooDefaults defaults, LoginSession? session )
		=> new(
			defaults,
			defaults.OdooId,
			defaults.OdooUrl,
			defaults.OdooDb,
			defaults.OdooUser,
			defaults.Lookups,
			session?.IsLoggedIn ?? true,
			session?.Account );

	public static bool IsStillValid( OdooSessionEpoch before, OdooDefaults current, LoginSession? session )
		=> ReferenceEquals( before.DefaultsInstance, current )
			&& before.OdooId != 0
			&& current.OdooId == before.OdooId
			&& string.Equals( current.OdooUrl, before.Url, StringComparison.OrdinalIgnoreCase )
			&& string.Equals( current.OdooDb, before.Db, StringComparison.Ordinal )
			&& string.Equals( current.OdooUser, before.User, StringComparison.Ordinal )
			&& ReferenceEquals( current.Lookups, before.LookupsSnapshot )
			&& ( session is null
				|| ( session.IsLoggedIn && string.Equals( session.Account, before.Account, StringComparison.OrdinalIgnoreCase ) ) );

	public static bool IsCompleteLookupCache( OdooLookupCache? cache )
		=> cache is { HpSettings: not null, HpTypes: not null, HpCategories: not null, HpEntryNameFilters: not null };

	public static (List<FileTypeRow> Types, List<FileTypeEntryFilterRow> Filters, string PolicySummary) BuildRows( OdooLookupCache cache )
	{
		Dictionary<int, string> categoryById = [];
		foreach( HpCategory c in cache.HpCategories ?? [] )
		{
			if( c.id is int cid )
				categoryById[ cid ] = c.name ?? string.Empty;
		}

		List<FileTypeRow> types =
		[
			.. ( cache.HpTypes ?? [] )
				.OrderBy( t => t.file_ext, StringComparer.OrdinalIgnoreCase )
				.Select( t => new FileTypeRow
				{
					Extension = string.IsNullOrWhiteSpace( t.file_ext ) ? "" : $".{t.file_ext.TrimStart( '.' ).ToLowerInvariant()}",
					Category = t.cat_id?.id is int cid && categoryById.TryGetValue( cid, out string? cname ) && cname.Length > 0
						? cname
						: t.cat_id?.name ?? "",
					RegEx = t.type_regex ?? "",
					Description = t.description ?? "",
				} )
		];

		List<FileTypeEntryFilterRow> filters =
		[
			.. ( cache.HpEntryNameFilters ?? [] )
				.OrderBy( f => f.name_proto, StringComparer.OrdinalIgnoreCase )
				.Select( f => new FileTypeEntryFilterRow
				{
					Id = f.id ?? 0,
					Proto = f.name_proto ?? "",
					RegEx = f.name_regex ?? "",
					Description = f.description ?? "",
				} )
		];

		string restrictTypes = cache.RestrictTypes switch
		{
			true => "Unknown extensions: Restricted to registered types",
			false => "Unknown extensions: Allowed",
			null => "Server policy not loaded (sign in to view live server rules)",
		};
		string restrictProps = cache.RestrictProperties switch
		{
			true => " · Custom properties: Restricted",
			false => " · Custom properties: Unrestricted",
			null => "",
		};
		return (types, filters, restrictTypes + restrictProps);
	}

	public static (List<FileTypeRow> Types, List<FileTypeEntryFilterRow> Filters, string PolicySummary) BuildRows(
		LookupTablesDto dto,
		bool? restrictTypesSetting = null,
		bool? restrictPropertiesSetting = null )
	{
		ArgumentNullException.ThrowIfNull( dto );
		Dictionary<int, string> categoryById = [];
		foreach( CategoryDto c in dto.Categories )
			categoryById[ c.Id ] = c.Name ?? string.Empty;

		List<FileTypeRow> types =
		[
			.. dto.FileTypes
				.OrderBy( t => t.Extension, StringComparer.OrdinalIgnoreCase )
				.Select( t => new FileTypeRow
				{
					Extension = string.IsNullOrWhiteSpace( t.Extension ) ? "" : $".{t.Extension.TrimStart( '.' ).ToLowerInvariant()}",
					Category = t.CategoryId is int cid && categoryById.TryGetValue( cid, out string? cname ) ? cname : "",
					RegEx = t.TypeRegex ?? "",
					Description = t.Name ?? "",
				} )
		];

		List<FileTypeEntryFilterRow> filters =
		[
			.. dto.EntryFilters
				.OrderBy( f => f.Name, StringComparer.OrdinalIgnoreCase )
				.Select( f => new FileTypeEntryFilterRow
				{
					Id = f.Id,
					Proto = f.Name ?? "",
					RegEx = f.Regex ?? "",
					Description = "",
				} )
		];

		string restrictTypes = restrictTypesSetting switch
		{
			true => "Unknown extensions: Restricted to registered types",
			false => "Unknown extensions: Allowed",
			null => "Server policy not loaded (sign in to view live server rules)",
		};
		string restrictProps = restrictPropertiesSetting switch
		{
			true => " · Custom properties: Restricted",
			false => " · Custom properties: Unrestricted",
			null => "",
		};
		return (types, filters, restrictTypes + restrictProps);
	}

	public static (List<FileTypeRow> Types, List<FileTypeEntryFilterRow> Filters) FilterRows(
		IReadOnlyList<FileTypeRow> allTypes,
		IReadOnlyList<FileTypeEntryFilterRow> allFilters,
		string? rawQuery )
	{
		string query = ( rawQuery ?? string.Empty ).Trim();
		if( query.Length == 0 )
			return ([ .. allTypes ], [ .. allFilters ]);

		List<FileTypeRow> types = [ .. allTypes.Where( t => MatchesAny( query, t.Extension, t.Category, t.RegEx, t.Description ) ) ];
		List<FileTypeEntryFilterRow> filters = [ .. allFilters.Where( f => MatchesAny( query, f.Proto, f.RegEx, f.Description ) ) ];
		return (types, filters);
	}

	public static List<UnknownExtensionRow> FilterUnknownExtensions(
		IReadOnlyList<UnknownExtensionRow> allUnknown,
		string? rawQuery )
	{
		string query = ( rawQuery ?? string.Empty ).Trim();
		if( query.Length == 0 )
			return [ .. allUnknown ];
		return [ .. allUnknown.Where( u => MatchesAny( query, u.Extension, u.SamplePath, u.SamplePaths ) ) ];
	}

	public static List<UnknownExtensionRow> ScanLocalUnknownExtensions(
		string? vaultRoot,
		OdooLookupCache? cache,
		CancellationToken token = default )
	{
		if( string.IsNullOrWhiteSpace( vaultRoot ) || !Directory.Exists( vaultRoot ) )
			return [];

		OdooLookupCache effectiveCache = cache ?? OdooLookupCache.Empty;
		Regex? fallbackFilterRegex = effectiveCache.EntryFilterRegex is null && effectiveCache.HpEntryNameFilters is { Length: > 0 }
			? BuildFallbackFilterRegex( effectiveCache.HpEntryNameFilters.Select( static f => f.name_regex ) )
			: null;
		HashSet<string>? fallbackExtensions = effectiveCache.ExtToType.Count == 0 && effectiveCache.HpTypes is { Length: > 0 }
			? BuildExtensionSet( effectiveCache.HpTypes.Select( static t => t.file_ext ) )
			: null;

		return ScanCore(
			vaultRoot,
			isFiltered: name =>
				( effectiveCache.EntryFilterRegex is { } re && IsRegexMatchSafe( re, name ) )
				|| ( fallbackFilterRegex is not null && IsRegexMatchSafe( fallbackFilterRegex, name ) ),
			isKnownType: name =>
			{
				if( effectiveCache.TryResolveType( name, out _ ) )
					return true;
				if( fallbackExtensions is not null )
				{
					string ext = Path.GetExtension( name );
					return ext.Length > 1 && fallbackExtensions.Contains( ext );
				}
				return false;
			},
			token );
	}

	public static List<UnknownExtensionRow> ScanLocalUnknownExtensions(
		string? vaultRoot,
		IReadOnlyList<FileTypeDto> fileTypes,
		IReadOnlyList<EntryFilterDto>? entryFilters = null,
		CancellationToken token = default )
	{
		ArgumentNullException.ThrowIfNull( fileTypes );
		if( string.IsNullOrWhiteSpace( vaultRoot ) || !Directory.Exists( vaultRoot ) )
			return [];

		Regex? filterRegex = entryFilters is { Count: > 0 }
			? BuildFallbackFilterRegex( entryFilters.Select( static f => f.Regex ) )
			: null;
		HashSet<string> knownExtensions = BuildExtensionSet( fileTypes.Select( static t => t.Extension ) );
		List<Regex> typeRegexes = BuildTypeRegexes( fileTypes.Select( static t => t.TypeRegex ) );

		return ScanCore(
			vaultRoot,
			isFiltered: name => filterRegex is not null && IsRegexMatchSafe( filterRegex, name ),
			isKnownType: name =>
			{
				foreach( Regex re in typeRegexes )
				{
					if( IsRegexMatchSafe( re, name ) )
						return true;
				}
				string ext = Path.GetExtension( name );
				return ext.Length > 1 && knownExtensions.Contains( ext );
			},
			token );
	}

	private static List<UnknownExtensionRow> ScanCore(
		string vaultRoot,
		Func<string, bool> isFiltered,
		Func<string, bool> isKnownType,
		CancellationToken token )
	{
		const int MaxSamplesPerExtension = 5;
		string fullRoot = Path.GetFullPath( vaultRoot );
		EnumerationOptions options = new()
		{
			RecurseSubdirectories = true,
			IgnoreInaccessible = true,
			AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
		};

		Dictionary<string, (int Count, List<string> Samples)> grouped = new( StringComparer.OrdinalIgnoreCase );
		foreach( string filePath in Directory.EnumerateFiles( fullRoot, "*", options ) )
		{
			token.ThrowIfCancellationRequested();
			string fileName = Path.GetFileName( filePath );
			if( string.IsNullOrEmpty( fileName ) || isFiltered( fileName ) || isKnownType( fileName ) )
				continue;

			string ext = Path.GetExtension( fileName );
			string key = string.IsNullOrEmpty( ext ) ? "(no extension)" : ext.ToLowerInvariant();
			string relative = Path.GetRelativePath( fullRoot, filePath );
			if( !grouped.TryGetValue( key, out var entry ) )
			{
				grouped[ key ] = (1, [ relative ]);
			}
			else
			{
				if( entry.Samples.Count < MaxSamplesPerExtension )
					entry.Samples.Add( relative );
				grouped[ key ] = (entry.Count + 1, entry.Samples);
			}
		}

		return
		[
			.. grouped
				.OrderByDescending( static kv => kv.Value.Count )
				.ThenBy( static kv => kv.Key, StringComparer.OrdinalIgnoreCase )
				.Select( static kv => new UnknownExtensionRow(
					Extension: kv.Key,
					FileCount: kv.Value.Count,
					SamplePath: kv.Value.Samples[ 0 ],
					SamplePaths: string.Join( Environment.NewLine, kv.Value.Samples ) ) )
		];
	}

	private static HashSet<string> BuildExtensionSet( IEnumerable<string?> extensions )
	{
		HashSet<string> set = new( StringComparer.OrdinalIgnoreCase );
		foreach( string? raw in extensions )
		{
			if( string.IsNullOrWhiteSpace( raw ) )
				continue;
			string trimmed = raw.Trim().TrimStart( '.' );
			if( trimmed.Length > 0 )
				set.Add( $".{trimmed.ToLowerInvariant()}" );
		}
		return set;
	}

	private static List<Regex> BuildTypeRegexes( IEnumerable<string?> patterns )
	{
		List<Regex> regexes = [];
		TimeSpan timeout = TimeSpan.FromMilliseconds( 250 );
		foreach( string? pattern in patterns )
		{
			if( string.IsNullOrWhiteSpace( pattern ) )
				continue;
			try
			{
				regexes.Add( new Regex( pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, timeout ) );
			}
			catch( ArgumentException )
			{
			}
		}
		return regexes;
	}

	private static Regex? BuildFallbackFilterRegex( IEnumerable<string?> patterns )
	{
		List<string> valid = [];
		foreach( string? pattern in patterns )
		{
			if( string.IsNullOrWhiteSpace( pattern ) )
				continue;
			try
			{
				_ = new Regex( pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds( 250 ) );
				valid.Add( $"(?:{pattern})" );
			}
			catch( ArgumentException )
			{
			}
		}
		return valid.Count == 0
			? null
			: new Regex( string.Join( "|", valid ), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds( 250 ) );
	}

	private static bool IsRegexMatchSafe( Regex regex, string input )
	{
		try
		{
			return regex.IsMatch( input );
		}
		catch( RegexMatchTimeoutException )
		{
			return false;
		}
	}

	private static bool MatchesAny( string query, params string?[] fields )
	{
		foreach( string? text in fields )
		{
			if( !string.IsNullOrEmpty( text ) && text.Contains( query, StringComparison.OrdinalIgnoreCase ) )
				return true;
		}
		return false;
	}
}
