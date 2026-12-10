using System.ComponentModel;
using System.Text.RegularExpressions;

using HackPDM.Core.Contracts;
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

public readonly record struct UnknownScanInvalidation(
	bool IsStale,
	string StatusText,
	string TabHeader );

/// <summary>Pure WinUI-free lookup DTO row building, session equivalence, stale-scan evaluation, and filtering rules.</summary>
public static class OdooFileTypeRules
{
	public const string InitialUnknownScanStatus = "Click \"Scan Vault for Unknown Extensions\" to inspect local workspace files against cached server rules.";
	public const string StaleUnknownScanStatus = "Server rules were refreshed — click Scan Vault again to re-evaluate unknown extensions.";

	public static bool MatchesSession(
		SessionStatusDto before,
		SessionStatusDto? after,
		string? beforeAccount = null,
		bool afterIsLoggedIn = true,
		string? afterAccount = null )
	{
		ArgumentNullException.ThrowIfNull( before );
		return before.IsAuthenticated
			&& after is { IsAuthenticated: true }
			&& before.UserId > 0
			&& after.UserId == before.UserId
			&& string.Equals( after.OdooUrl, before.OdooUrl, StringComparison.OrdinalIgnoreCase )
			&& string.Equals( after.Database, before.Database, StringComparison.Ordinal )
			&& string.Equals( after.Username, before.Username, StringComparison.Ordinal )
			&& afterIsLoggedIn
			&& string.Equals( afterAccount, beforeAccount, StringComparison.OrdinalIgnoreCase );
	}

	public static UnknownScanInvalidation EvaluatePostRefreshScanState(
		bool hasScannedVault,
		string currentStatusText,
		int filteredUnknownCount )
	{
		if( !hasScannedVault ) {
			return new UnknownScanInvalidation( false, currentStatusText, "Unknown Local Extensions" );
		}

		return new UnknownScanInvalidation(
			true,
			StaleUnknownScanStatus,
			$"Unknown Local Extensions ({filteredUnknownCount}, stale)" );
	}

	public static (List<FileTypeRow> Types, List<FileTypeEntryFilterRow> Filters, string PolicySummary) BuildRows( LookupTablesDto dto )
	{
		ArgumentNullException.ThrowIfNull( dto );
		Dictionary<int, string> categoryById = [];
		foreach( CategoryDto category in dto.Categories ) {
			categoryById[ category.Id ] = category.Name ?? string.Empty;
		}

		List<FileTypeRow> types =
		[
			.. dto.FileTypes
				.OrderBy( static t => t.Extension, StringComparer.OrdinalIgnoreCase )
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
				.OrderBy( static f => f.Name, StringComparer.OrdinalIgnoreCase )
				.Select( static f => new FileTypeEntryFilterRow
				{
					Id = f.Id,
					Proto = f.Name ?? "",
					RegEx = f.Regex ?? "",
					Description = f.Description ?? "",
				} )
		];

		return (types, filters, FormatPolicySummary( dto ));
	}

	public static (List<FileTypeRow> Types, List<FileTypeEntryFilterRow> Filters) FilterRows(
		IReadOnlyList<FileTypeRow> allTypes,
		IReadOnlyList<FileTypeEntryFilterRow> allFilters,
		string? rawQuery )
	{
		ArgumentNullException.ThrowIfNull( allTypes );
		ArgumentNullException.ThrowIfNull( allFilters );
		string query = ( rawQuery ?? string.Empty ).Trim();
		if( query.Length == 0 ) {
			return ([ .. allTypes ], [ .. allFilters ]);
		}

		List<FileTypeRow> types = [ .. allTypes.Where( t => MatchesAny( query, t.Extension, t.Category, t.RegEx, t.Description ) ) ];
		List<FileTypeEntryFilterRow> filters = [ .. allFilters.Where( f => MatchesAny( query, f.Proto, f.RegEx, f.Description ) ) ];
		return (types, filters);
	}

	public static List<UnknownExtensionRow> FilterUnknownExtensions(
		IReadOnlyList<UnknownExtensionRow> allUnknown,
		string? rawQuery )
	{
		ArgumentNullException.ThrowIfNull( allUnknown );
		string query = ( rawQuery ?? string.Empty ).Trim();
		if( query.Length == 0 ) {
			return [ .. allUnknown ];
		}

		return [ .. allUnknown.Where( u => MatchesAny( query, u.Extension, u.SamplePath, u.SamplePaths ) ) ];
	}

	public static List<UnknownExtensionRow> ScanLocalUnknownExtensions(
		string? vaultRoot,
		LookupTablesDto lookupTables,
		CancellationToken token = default )
	{
		ArgumentNullException.ThrowIfNull( lookupTables );
		return ScanLocalUnknownExtensions( vaultRoot, lookupTables.FileTypes, lookupTables.EntryFilters, token );
	}

	public static List<UnknownExtensionRow> ScanLocalUnknownExtensions(
		string? vaultRoot,
		IReadOnlyList<FileTypeDto> fileTypes,
		IReadOnlyList<EntryFilterDto>? entryFilters = null,
		CancellationToken token = default )
	{
		ArgumentNullException.ThrowIfNull( fileTypes );
		if( string.IsNullOrWhiteSpace( vaultRoot ) || !Directory.Exists( vaultRoot ) ) {
			return [];
		}

		Regex? filterRegex = entryFilters is { Count: > 0 }
			? BuildFilterRegex( entryFilters.Select( static f => f.Regex ) )
			: null;
		HashSet<string> knownExtensions = BuildExtensionSet( fileTypes.Select( static t => t.Extension ) );
		List<Regex> typeRegexes = BuildTypeRegexes( fileTypes.Select( static t => t.TypeRegex ) );

		return ScanCore(
			vaultRoot,
			isFiltered: name => filterRegex is not null && IsRegexMatchSafe( filterRegex, name ),
			isKnownType: name => {
				foreach( Regex regex in typeRegexes ) {
					if( IsRegexMatchSafe( regex, name ) ) {
						return true;
					}
				}

				string ext = Path.GetExtension( name );
				return ext.Length > 1 && knownExtensions.Contains( ext );
			},
			token );
	}

	private static string FormatPolicySummary( LookupTablesDto dto )
	{
		string restrictTypes = dto.RestrictTypes switch
		{
			true => "Unknown extensions: Restricted to registered types",
			false => "Unknown extensions: Allowed",
			null => "Server policy not loaded (sign in to view live server rules)",
		};
		string restrictProps = dto.RestrictProperties switch
		{
			true => " · Custom properties: Restricted",
			false => " · Custom properties: Unrestricted",
			null => string.Empty,
		};
		bool hasPartialData = !dto.IsComplete
			&& ( dto.RestrictTypes is not null || dto.FileTypes.Count > 0 || dto.EntryFilters.Count > 0 );
		string partialNote = hasPartialData ? " · Partial server cache (refresh to reload)" : string.Empty;
		return restrictTypes + restrictProps + partialNote;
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
		foreach( string filePath in Directory.EnumerateFiles( fullRoot, "*", options ) ) {
			token.ThrowIfCancellationRequested();
			string fileName = Path.GetFileName( filePath );
			if( string.IsNullOrEmpty( fileName ) || isFiltered( fileName ) || isKnownType( fileName ) ) {
				continue;
			}

			string ext = Path.GetExtension( fileName );
			string key = string.IsNullOrEmpty( ext ) ? "(no extension)" : ext.ToLowerInvariant();
			string relative = Path.GetRelativePath( fullRoot, filePath );
			if( !grouped.TryGetValue( key, out (int Count, List<string> Samples) entry ) ) {
				grouped[ key ] = (1, [ relative ]);
			} else {
				if( entry.Samples.Count < MaxSamplesPerExtension ) {
					entry.Samples.Add( relative );
				}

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
		foreach( string? raw in extensions ) {
			if( string.IsNullOrWhiteSpace( raw ) ) {
				continue;
			}

			string trimmed = raw.Trim().TrimStart( '.' );
			if( trimmed.Length > 0 ) {
				set.Add( $".{trimmed.ToLowerInvariant()}" );
			}
		}

		return set;
	}

	private static List<Regex> BuildTypeRegexes( IEnumerable<string?> patterns )
	{
		List<Regex> regexes = [];
		TimeSpan timeout = TimeSpan.FromMilliseconds( 250 );
		foreach( string? pattern in patterns ) {
			if( string.IsNullOrWhiteSpace( pattern ) ) {
				continue;
			}

			try {
				regexes.Add( new Regex( pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, timeout ) );
			} catch( ArgumentException ) {
			}
		}

		return regexes;
	}

	private static Regex? BuildFilterRegex( IEnumerable<string?> patterns )
	{
		List<string> valid = [];
		foreach( string? pattern in patterns ) {
			if( string.IsNullOrWhiteSpace( pattern ) ) {
				continue;
			}

			try {
				_ = new Regex( pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds( 250 ) );
				valid.Add( $"(?:{pattern})" );
			} catch( ArgumentException ) {
			}
		}

		return valid.Count == 0
			? null
			: new Regex( string.Join( "|", valid ), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds( 250 ) );
	}

	private static bool IsRegexMatchSafe( Regex regex, string input )
	{
		try {
			return regex.IsMatch( input );
		} catch( RegexMatchTimeoutException ) {
			return false;
		}
	}

	private static bool MatchesAny( string query, params string?[] fields )
	{
		foreach( string? text in fields ) {
			if( !string.IsNullOrEmpty( text ) && text.Contains( query, StringComparison.OrdinalIgnoreCase ) ) {
				return true;
			}
		}

		return false;
	}
}