using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Odoo;
using HackPDM.Core.Primitives;
using HackPDM.Core.Services;
using HackPDM.Full.Presentation.Settings;
using HackPDM.Infrastructure;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.UI.Xaml.Data;

namespace HackPDM.Settings;

/// <summary>View model for <see cref="OdooFileTypeManagerView"/>: registered file types, ignore filters, debounced search, and cancellable refresh.</summary>
[Bindable]
public sealed partial class OdooFileTypeManagerViewModel : OperationLockedViewModelBase
{
	private const int FilterDebounceMs = 180;
	private const string LogCategory = "FileTypes";

	private readonly IPdmReadClient _readClient;
	private readonly LoginSession? _session;
	private List<FileTypeRow> _allTypes = [];
	private List<FileTypeEntryFilterRow> _allFilters = [];
	private List<UnknownExtensionRow> _allUnknownExtensions = [];
	private bool _hasScannedVault;
	private CancellationTokenSource? _refreshCts;
	private CancellationTokenSource? _cacheLoadCts;
	private CancellationTokenSource? _scanCts;
	private CancellationTokenSource? _filterDebounceCts;

	public OdooFileTypeManagerViewModel(
		IPdmReadClient readClient,
		LoginSession? session = null,
		IPdmOperationLock? operationLock = null )
		: base( operationLock )
	{
		_readClient = readClient;
		_session = session;
	}

	public event Action? UnknownExtensionsScanCompleted;

	public RangeObservableCollection<FileTypeRow> FilteredTypes { get; } = [];
	public RangeObservableCollection<FileTypeEntryFilterRow> FilteredEntryFilters { get; } = [];
	public RangeObservableCollection<UnknownExtensionRow> FilteredUnknownExtensions { get; } = [];

	[ObservableProperty] public partial string FilterQuery { get; set; } = string.Empty;
	[ObservableProperty] public partial string PolicySummaryText { get; set; } = string.Empty;
	[ObservableProperty] public partial string TypesTabHeader { get; set; } = "Registered Types";
	[ObservableProperty] public partial string FiltersTabHeader { get; set; } = "Ignore Filters";
	[ObservableProperty] public partial string UnknownTabHeader { get; set; } = "Unknown Local Extensions";
	[ObservableProperty] public partial string UnknownScanStatusText { get; set; } = "Click \"Scan Vault for Unknown Extensions\" to inspect local workspace files against cached server rules.";
	[ObservableProperty] public partial string CountSummaryText { get; set; } = string.Empty;

	[ObservableProperty]
	[NotifyCanExecuteChangedFor( nameof( RefreshCommand ) )]
	[NotifyPropertyChangedFor( nameof( IsBusy ) )]
	public partial bool IsRefreshing { get; set; }

	[ObservableProperty]
	[NotifyCanExecuteChangedFor( nameof( ScanVaultCommand ) )]
	[NotifyPropertyChangedFor( nameof( IsBusy ) )]
	public partial bool IsScanningVault { get; set; }

	public bool IsBusy => IsRefreshing || IsScanningVault;

	protected override void OnOperationLockChanged()
	{
		RefreshCommand.NotifyCanExecuteChanged();
		ScanVaultCommand.NotifyCanExecuteChanged();
	}

	private bool CanRefresh() => !IsRefreshing && !IsOperationLocked;
	private bool CanScanVault() => !IsScanningVault && !IsOperationLocked;

	partial void OnFilterQueryChanged( string value )
		=> _ = DebounceApplyFilterAsync( value, CtsHelper.Replace( ref _filterDebounceCts ).Token );

	public async Task LoadFromCacheAsync()
	{
		CtsHelper.CancelAndDispose( ref _filterDebounceCts );
		CancellationTokenSource opCts = CtsHelper.Replace( ref _cacheLoadCts );
		CancellationToken token = opCts.Token;
		OdooLookupCache cache = OdooDefaults.Instance.Lookups;
		string rawQuery = FilterQuery;

		List<UnknownExtensionRow> sourceUnknown = _allUnknownExtensions;
		try
		{
			var built = await Task.Run( () =>
			{
				(List<FileTypeRow> allTypes, List<FileTypeEntryFilterRow> allFilters, string policySummary) = OdooFileTypeRules.BuildRows( cache );
				(List<FileTypeRow> filteredTypes, List<FileTypeEntryFilterRow> filteredFilters) = OdooFileTypeRules.FilterRows( allTypes, allFilters, rawQuery );
				List<UnknownExtensionRow> filteredUnknown = OdooFileTypeRules.FilterUnknownExtensions( sourceUnknown, rawQuery );
				return (allTypes, allFilters, policySummary, filteredTypes, filteredFilters, filteredUnknown);
			}, token );
			if( token.IsCancellationRequested || !ReferenceEquals( Volatile.Read( ref _cacheLoadCts ), opCts ) )
				return;

			_allTypes = built.allTypes;
			_allFilters = built.allFilters;
			PolicySummaryText = built.policySummary;
			ApplyFilteredResults( built.filteredTypes, built.filteredFilters, built.filteredUnknown );
		}
		catch( OperationCanceledException ) when( token.IsCancellationRequested )
		{
		}
		catch( Exception ex )
		{
			HackLogger.Warn( LogCategory, $"Loading cached file types failed: {ex.Message}", ex );
			PolicySummaryText = $"Could not read cached server rules: {ex.Message}";
		}
	}

	[RelayCommand( CanExecute = nameof( CanRefresh ) )]
	private async Task RefreshAsync()
	{
		if( IsRefreshing )
			return;
		if( LockGate.Lock is { IsLocked: true } opLock && !opLock.IsHeldByCurrentFlow )
		{
			PolicySummaryText = opLock.FormatBusyMessage( "Refresh File Types" );
			return;
		}
		if( OdooDefaults.Instance is not OdooDefaults concrete || concrete.OdooId == 0 )
		{
			await LoadFromCacheAsync();
			return;
		}

		OdooSessionEpoch epoch = OdooFileTypeRules.CaptureEpoch( concrete, _session );
		CancellationToken token = CtsHelper.Replace( ref _refreshCts ).Token;
		IsRefreshing = true;
		try
		{
			PdmResult<LookupTablesDto> loadedResult = default;
			bool hasLoadedResult = false;
			using( IDisposable? lease = LockGate.Lock?.TryAcquire( "Refresh File Types" ) )
			{
				if( LockGate.Lock is not null && lease is null )
				{
					PolicySummaryText = LockGate.Lock.FormatBusyMessage( "Refresh File Types" );
					return;
				}
				loadedResult = await _readClient.GetLookupTablesAsync(
					new LookupTablesQuery( ForceReload: true ), token );
				hasLoadedResult = true;
			}
			if( token.IsCancellationRequested || !hasLoadedResult )
				return;
			if( !loadedResult.IsSuccess )
			{
				PolicySummaryText = $"Could not refresh server rules: {loadedResult.Error?.Message ?? "unknown error"}";
				return;
			}
			if( !OdooFileTypeRules.IsStillValid( epoch, OdooDefaults.Instance, _session ) )
			{
				HackLogger.Warn( LogCategory, "Discarded stale Odoo lookup refresh because the session or account changed." );
				await LoadFromCacheAsync();
				return;
			}
			string rawQuery = FilterQuery;
			OdooLookupCache snapshot = concrete.Lookups;
			List<UnknownExtensionRow> sourceUnknown = _allUnknownExtensions;
			var built = await Task.Run( () =>
			{
				(List<FileTypeRow> allTypes, List<FileTypeEntryFilterRow> allFilters, string policySummary) = OdooFileTypeRules.BuildRows(
					loadedResult.Value!, snapshot.RestrictTypes, snapshot.RestrictProperties );
				(List<FileTypeRow> filteredTypes, List<FileTypeEntryFilterRow> filteredFilters) = OdooFileTypeRules.FilterRows( allTypes, allFilters, rawQuery );
				List<UnknownExtensionRow> filteredUnknown = OdooFileTypeRules.FilterUnknownExtensions( sourceUnknown, rawQuery );
				return (allTypes, allFilters, policySummary, filteredTypes, filteredFilters, filteredUnknown);
			}, token );
			if( token.IsCancellationRequested )
				return;
			_allTypes = built.allTypes;
			_allFilters = built.allFilters;
			PolicySummaryText = built.policySummary;
			ApplyFilteredResults( built.filteredTypes, built.filteredFilters, built.filteredUnknown );
		}
		catch( OperationCanceledException ) when( token.IsCancellationRequested )
		{
		}
		catch( Exception ex )
		{
			HackLogger.Warn( LogCategory, $"Refreshing file types failed: {ex.Message}", ex );
			PolicySummaryText = $"Could not refresh server rules: {ex.Message}";
		}
		finally
		{
			IsRefreshing = false;
		}
	}

	[RelayCommand( CanExecute = nameof( CanScanVault ) )]
	private async Task ScanVaultAsync()
	{
		if( IsScanningVault )
			return;

		string? vaultRoot = ResolveVaultRoot();
		if( string.IsNullOrWhiteSpace( vaultRoot ) || !Directory.Exists( vaultRoot ) )
		{
			_allUnknownExtensions = [];
			_hasScannedVault = true;
			UnknownScanStatusText = "No local vault folder is configured or present on disk.";
			ApplyFilteredResults( [ .. FilteredTypes ], [ .. FilteredEntryFilters ], [] );
			UnknownExtensionsScanCompleted?.Invoke();
			return;
		}

		CancellationTokenSource opCts = CtsHelper.Replace( ref _scanCts );
		CancellationToken token = opCts.Token;
		OdooLookupCache cache = OdooDefaults.Instance.Lookups;
		string rawQuery = FilterQuery;

		IsScanningVault = true;
		UnknownScanStatusText = $"Scanning '{vaultRoot}'…";
		try
		{
			var result = await Task.Run( () =>
			{
				List<UnknownExtensionRow> allUnknown = OdooFileTypeRules.ScanLocalUnknownExtensions( vaultRoot, cache, token );
				List<UnknownExtensionRow> filteredUnknown = OdooFileTypeRules.FilterUnknownExtensions( allUnknown, rawQuery );
				return (allUnknown, filteredUnknown);
			}, token );
			if( token.IsCancellationRequested || !ReferenceEquals( Volatile.Read( ref _scanCts ), opCts ) )
				return;

			_allUnknownExtensions = result.allUnknown;
			_hasScannedVault = true;
			int totalFiles = result.allUnknown.Sum( static r => r.FileCount );
			UnknownScanStatusText = result.allUnknown.Count == 0
				? $"Scanned '{vaultRoot}': all local files match cached server rules."
				: $"Scanned '{vaultRoot}': found {result.allUnknown.Count} unknown extension(s) across {totalFiles} file(s). Add approved types in Odoo Web.";
			ApplyFilteredResults( [ .. FilteredTypes ], [ .. FilteredEntryFilters ], result.filteredUnknown );
			UnknownExtensionsScanCompleted?.Invoke();
		}
		catch( OperationCanceledException ) when( token.IsCancellationRequested )
		{
		}
		catch( Exception ex )
		{
			HackLogger.Warn( LogCategory, $"Scanning vault for unknown extensions failed: {ex.Message}", ex );
			UnknownScanStatusText = $"Could not scan vault folder: {ex.Message}";
		}
		finally
		{
			IsScanningVault = false;
		}
	}

	public void CancelPendingOperations()
	{
		CtsHelper.CancelAndDispose( ref _refreshCts );
		CtsHelper.CancelAndDispose( ref _cacheLoadCts );
		CtsHelper.CancelAndDispose( ref _scanCts );
		CtsHelper.CancelAndDispose( ref _filterDebounceCts );
	}

	public override void Dispose()
	{
		base.Dispose();
		CancelPendingOperations();
	}

	private static string? ResolveVaultRoot()
	{
		string? configured = HackDefaults.Instance?.PwaPathAbsolute;
		if( !string.IsNullOrWhiteSpace( configured ) )
			return configured;
		string vault = PwaPaths.Vault;
		return string.IsNullOrWhiteSpace( vault ) ? null : vault;
	}

	private async Task DebounceApplyFilterAsync( string rawQuery, CancellationToken token )
	{
		if( !await CtsHelper.DelayAsync( FilterDebounceMs, token ) )
			return;
		List<FileTypeRow> sourceTypes = _allTypes;
		List<FileTypeEntryFilterRow> sourceFilters = _allFilters;
		List<UnknownExtensionRow> sourceUnknown = _allUnknownExtensions;
		var result = await Task.Run( () =>
		{
			if( token.IsCancellationRequested )
				return ((List<FileTypeRow> Types, List<FileTypeEntryFilterRow> Filters, List<UnknownExtensionRow> Unknown)?)null;
			var (types, filters) = OdooFileTypeRules.FilterRows( sourceTypes, sourceFilters, rawQuery );
			List<UnknownExtensionRow> unknown = OdooFileTypeRules.FilterUnknownExtensions( sourceUnknown, rawQuery );
			return (types, filters, unknown);
		} );
		if( result is var (types, filters, unknown) && !token.IsCancellationRequested )
			ApplyFilteredResults( types, filters, unknown );
	}

	private void ApplyFilteredResults(
		List<FileTypeRow> types,
		List<FileTypeEntryFilterRow> filters,
		List<UnknownExtensionRow> unknown )
	{
		FilteredTypes.ReplaceAll( types );
		FilteredEntryFilters.ReplaceAll( filters );
		FilteredUnknownExtensions.ReplaceAll( unknown );
		TypesTabHeader = $"Registered Types ({types.Count})";
		FiltersTabHeader = $"Ignore Filters ({filters.Count})";
		UnknownTabHeader = _hasScannedVault
			? $"Unknown Local Extensions ({unknown.Count})"
			: "Unknown Local Extensions";
		CountSummaryText = _hasScannedVault
			? $"{types.Count} of {_allTypes.Count} file type(s) · {filters.Count} of {_allFilters.Count} ignore filter(s) · {unknown.Count} of {_allUnknownExtensions.Count} unknown extension(s)"
			: $"{types.Count} of {_allTypes.Count} file type(s) · {filters.Count} of {_allFilters.Count} ignore filter(s)";
	}
}
