using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Contracts;
using HackPDM.Core.Services;
using HackPDM.Full.Presentation.Settings;
using HackPDM.Infrastructure;

using Microsoft.UI.Xaml.Data;

namespace HackPDM.Settings;

/// <summary>View model for <see cref="OdooFileTypeManagerView"/>: registered file types, ignore filters, debounced search, and cancellable refresh.</summary>
[Bindable]
public sealed partial class OdooFileTypeManagerViewModel : OperationLockedViewModelBase
{
	private readonly record struct LookupRowsSnapshot(
		List<FileTypeRow> AllTypes,
		List<FileTypeEntryFilterRow> AllFilters,
		string PolicySummary,
		List<FileTypeRow> FilteredTypes,
		List<FileTypeEntryFilterRow> FilteredFilters,
		List<UnknownExtensionRow> FilteredUnknown );

	private readonly record struct UnknownScanSnapshot(
		List<UnknownExtensionRow> AllUnknown,
		List<UnknownExtensionRow> FilteredUnknown );

	private readonly record struct FilteredRowsSnapshot(
		List<FileTypeRow> Types,
		List<FileTypeEntryFilterRow> Filters,
		List<UnknownExtensionRow> Unknown );

	private const int FilterDebounceMs = 180;
	private const string LogCategory = "FileTypes";

	private static readonly LookupTablesDto s_emptyLookups = new( [], [], [], [], IsComplete: false );

	private readonly IPdmReadClient _readClient;
	private readonly LoginSession? _session;
	private LookupTablesDto? _cachedLookups;
	private List<FileTypeRow> _allTypes = [];
	private List<FileTypeEntryFilterRow> _allFilters = [];
	private List<UnknownExtensionRow> _allUnknownExtensions = [];
	private bool _hasScannedVault;
	private bool _isScanStale;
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
		ArgumentNullException.ThrowIfNull( readClient );
		this._readClient = readClient;
		this._session = session;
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
	[ObservableProperty] public partial string UnknownScanStatusText { get; set; } = OdooFileTypeRules.InitialUnknownScanStatus;
	[ObservableProperty] public partial string CountSummaryText { get; set; } = string.Empty;

	[ObservableProperty]
	[NotifyCanExecuteChangedFor( nameof( RefreshCommand ) )]
	[NotifyPropertyChangedFor( nameof( IsBusy ) )]
	public partial bool IsRefreshing { get; set; }

	[ObservableProperty]
	[NotifyCanExecuteChangedFor( nameof( ScanVaultCommand ) )]
	[NotifyPropertyChangedFor( nameof( IsBusy ) )]
	public partial bool IsScanningVault { get; set; }

	public bool IsBusy => this.IsRefreshing || this.IsScanningVault;

	protected override void OnOperationLockChanged()
	{
		this.RefreshCommand.NotifyCanExecuteChanged();
		this.ScanVaultCommand.NotifyCanExecuteChanged();
	}

	private bool CanRefresh()
	{
		return !this.IsRefreshing && !this.IsOperationLocked;
	}

	private bool CanScanVault()
	{
		return !this.IsScanningVault && !this.IsOperationLocked;
	}

	partial void OnFilterQueryChanged( string value )
	{
		_ = this.DebounceApplyFilterAsync( value, CtsHelper.Replace( ref this._filterDebounceCts ).Token );
	}

	public async Task LoadFromCacheAsync()
	{
		CtsHelper.CancelAndDispose( ref this._filterDebounceCts );
		CancellationTokenSource opCts = CtsHelper.Replace( ref this._cacheLoadCts );
		CancellationToken token = opCts.Token;
		string rawQuery = this.FilterQuery;
		List<UnknownExtensionRow> sourceUnknown = this._allUnknownExtensions;

		try {
			PdmResult<LookupTablesDto> loadedResult = await this._readClient.GetLookupTablesAsync(
				new LookupTablesQuery( ForceReload: false ), token );
			if( token.IsCancellationRequested || !ReferenceEquals( Volatile.Read( ref this._cacheLoadCts ), opCts ) ) {
				return;
			}

			if( !loadedResult.IsSuccess || loadedResult.Value is null ) {
				if( loadedResult.Error?.Code != PdmErrorCode.Cancelled ) {
					this.PolicySummaryText = $"Could not read cached server rules: {loadedResult.Error?.Message ?? "unknown error"}";
				}

				return;
			}

			LookupTablesDto dto = loadedResult.Value;
			LookupRowsSnapshot built = await Task.Run( () => BuildLookupRowsSnapshot( dto, sourceUnknown, rawQuery ), token );
			if( token.IsCancellationRequested || !ReferenceEquals( Volatile.Read( ref this._cacheLoadCts ), opCts ) ) {
				return;
			}

			this._cachedLookups = dto;
			this._allTypes = built.AllTypes;
			this._allFilters = built.AllFilters;
			this.PolicySummaryText = built.PolicySummary;
			this.ApplyFilteredResults( built.FilteredTypes, built.FilteredFilters, built.FilteredUnknown );
		} catch( OperationCanceledException ) when( token.IsCancellationRequested ) {
		} catch( Exception ex ) {
			HackLogger.Warn( LogCategory, $"Loading cached file types failed: {ex.Message}", ex );
			this.PolicySummaryText = $"Could not read cached server rules: {ex.Message}";
		}
	}

	[RelayCommand( CanExecute = nameof( CanRefresh ) )]
	private async Task RefreshAsync()
	{
		if( this.IsRefreshing ) {
			return;
		}

		if( this.LockGate.Lock is { IsLocked: true } opLock && !opLock.IsHeldByCurrentFlow ) {
			this.PolicySummaryText = opLock.FormatBusyMessage( "Refresh File Types" );
			return;
		}

		CancellationToken token = CtsHelper.Replace( ref this._refreshCts ).Token;
		this.IsRefreshing = true;
		try {
			PdmResult<SessionStatusDto> beforeStatus = await this._readClient.GetSessionStatusAsync( token );
			if( token.IsCancellationRequested ) {
				return;
			}

			if( !beforeStatus.IsSuccess || beforeStatus.Value is not { IsAuthenticated: true } sessionBefore ) {
				await this.LoadFromCacheAsync();
				return;
			}

			string? accountBefore = this._session?.Account;
			PdmResult<LookupTablesDto> loadedResult = default;
			bool hasLoadedResult = false;
			using( IDisposable? lease = this.LockGate.Lock?.TryAcquire( "Refresh File Types" ) ) {
				if( this.LockGate.Lock is not null && lease is null ) {
					this.PolicySummaryText = this.LockGate.Lock.FormatBusyMessage( "Refresh File Types" );
					return;
				}

				loadedResult = await this._readClient.GetLookupTablesAsync(
					new LookupTablesQuery( ForceReload: true ), token );
				hasLoadedResult = true;
			}

			if( token.IsCancellationRequested || !hasLoadedResult ) {
				return;
			}

			if( !loadedResult.IsSuccess || loadedResult.Value is null ) {
				if( loadedResult.Error?.Code != PdmErrorCode.Cancelled ) {
					this.PolicySummaryText = $"Could not refresh server rules: {loadedResult.Error?.Message ?? "unknown error"}";
				}

				return;
			}

			PdmResult<SessionStatusDto> afterStatus = await this._readClient.GetSessionStatusAsync( token );
			if( token.IsCancellationRequested ) {
				return;
			}

			if( !OdooFileTypeRules.MatchesSession(
				sessionBefore,
				afterStatus.IsSuccess ? afterStatus.Value : null,
				accountBefore,
				this._session?.IsLoggedIn ?? true,
				this._session?.Account ) ) {
				HackLogger.Warn( LogCategory, "Discarded stale Odoo lookup refresh because the session or account changed." );
				await this.LoadFromCacheAsync();
				return;
			}

			LookupTablesDto refreshed = loadedResult.Value;
			string rawQuery = this.FilterQuery;
			List<UnknownExtensionRow> sourceUnknown = this._allUnknownExtensions;
			LookupRowsSnapshot built = await Task.Run( () => BuildLookupRowsSnapshot( refreshed, sourceUnknown, rawQuery ), token );
			if( token.IsCancellationRequested ) {
				return;
			}

			this._cachedLookups = refreshed;
			this._allTypes = built.AllTypes;
			this._allFilters = built.AllFilters;
			this.PolicySummaryText = built.PolicySummary;

			UnknownScanInvalidation postRefreshScan = OdooFileTypeRules.EvaluatePostRefreshScanState(
				this._hasScannedVault,
				this.UnknownScanStatusText,
				built.FilteredUnknown.Count );
			this._isScanStale = postRefreshScan.IsStale;
			this.UnknownScanStatusText = postRefreshScan.StatusText;

			this.ApplyFilteredResults( built.FilteredTypes, built.FilteredFilters, built.FilteredUnknown );
		} catch( OperationCanceledException ) when( token.IsCancellationRequested ) {
		} catch( Exception ex ) {
			HackLogger.Warn( LogCategory, $"Refreshing file types failed: {ex.Message}", ex );
			this.PolicySummaryText = $"Could not refresh server rules: {ex.Message}";
		} finally {
			this.IsRefreshing = false;
		}
	}

	[RelayCommand( CanExecute = nameof( CanScanVault ) )]
	private async Task ScanVaultAsync()
	{
		if( this.IsScanningVault ) {
			return;
		}

		CancellationTokenSource opCts = CtsHelper.Replace( ref this._scanCts );
		CancellationToken token = opCts.Token;
		string rawQuery = this.FilterQuery;

		this.IsScanningVault = true;
		try {
			PdmResult<SessionStatusDto> sessionResult = await this._readClient.GetSessionStatusAsync( token );
			if( token.IsCancellationRequested || !ReferenceEquals( Volatile.Read( ref this._scanCts ), opCts ) ) {
				return;
			}

			string? vaultRoot = sessionResult.IsSuccess ? sessionResult.Value?.VaultRootPath : null;
			if( string.IsNullOrWhiteSpace( vaultRoot ) || !Directory.Exists( vaultRoot ) ) {
				this._allUnknownExtensions = [];
				this._hasScannedVault = true;
				this._isScanStale = false;
				this.UnknownScanStatusText = "No local vault folder is configured or present on disk.";
				this.ApplyFilteredResults( [ .. this.FilteredTypes ], [ .. this.FilteredEntryFilters ], [] );
				this.UnknownExtensionsScanCompleted?.Invoke();
				return;
			}

			LookupTablesDto lookups = await this.ResolveScanLookupsAsync( token );
			if( token.IsCancellationRequested || !ReferenceEquals( Volatile.Read( ref this._scanCts ), opCts ) ) {
				return;
			}

			this.UnknownScanStatusText = $"Scanning '{vaultRoot}'…";
			UnknownScanSnapshot result = await Task.Run( () =>
			{
				List<UnknownExtensionRow> allUnknown = OdooFileTypeRules.ScanLocalUnknownExtensions( vaultRoot, lookups, token );
				List<UnknownExtensionRow> filteredUnknown = OdooFileTypeRules.FilterUnknownExtensions( allUnknown, rawQuery );
				return new UnknownScanSnapshot( allUnknown, filteredUnknown );
			}, token );
			if( token.IsCancellationRequested || !ReferenceEquals( Volatile.Read( ref this._scanCts ), opCts ) ) {
				return;
			}

			this._allUnknownExtensions = result.AllUnknown;
			this._hasScannedVault = true;
			this._isScanStale = false;
			int totalFiles = result.AllUnknown.Sum( static r => r.FileCount );
			this.UnknownScanStatusText = result.AllUnknown.Count == 0
				? $"Scanned '{vaultRoot}': all local files match cached server rules."
				: $"Scanned '{vaultRoot}': found {result.AllUnknown.Count} unknown extension(s) across {totalFiles} file(s). Add approved types in Odoo Web.";
			this.ApplyFilteredResults( [ .. this.FilteredTypes ], [ .. this.FilteredEntryFilters ], result.FilteredUnknown );
			this.UnknownExtensionsScanCompleted?.Invoke();
		} catch( OperationCanceledException ) when( token.IsCancellationRequested ) {
		} catch( Exception ex ) {
			HackLogger.Warn( LogCategory, $"Scanning vault for unknown extensions failed: {ex.Message}", ex );
			this.UnknownScanStatusText = $"Could not scan vault folder: {ex.Message}";
		} finally {
			this.IsScanningVault = false;
		}
	}

	public void CancelPendingOperations()
	{
		CtsHelper.CancelAndDispose( ref this._refreshCts );
		CtsHelper.CancelAndDispose( ref this._cacheLoadCts );
		CtsHelper.CancelAndDispose( ref this._scanCts );
		CtsHelper.CancelAndDispose( ref this._filterDebounceCts );
	}

	public override void Dispose()
	{
		base.Dispose();
		this.CancelPendingOperations();
	}

	private async Task<LookupTablesDto> ResolveScanLookupsAsync( CancellationToken token )
	{
		if( this._cachedLookups is { } cached ) {
			return cached;
		}

		PdmResult<LookupTablesDto> loaded = await this._readClient.GetLookupTablesAsync(
			new LookupTablesQuery( ForceReload: false ), token );
		if( loaded.IsSuccess && loaded.Value is { } dto ) {
			this._cachedLookups = dto;
			return dto;
		}

		return s_emptyLookups;
	}

	private static LookupRowsSnapshot BuildLookupRowsSnapshot(
		LookupTablesDto dto,
		List<UnknownExtensionRow> sourceUnknown,
		string rawQuery )
	{
		(List<FileTypeRow> allTypes, List<FileTypeEntryFilterRow> allFilters, string policySummary) = OdooFileTypeRules.BuildRows( dto );
		(List<FileTypeRow> filteredTypes, List<FileTypeEntryFilterRow> filteredFilters) = OdooFileTypeRules.FilterRows( allTypes, allFilters, rawQuery );
		List<UnknownExtensionRow> filteredUnknown = OdooFileTypeRules.FilterUnknownExtensions( sourceUnknown, rawQuery );
		return new LookupRowsSnapshot( allTypes, allFilters, policySummary, filteredTypes, filteredFilters, filteredUnknown );
	}

	private async Task DebounceApplyFilterAsync( string rawQuery, CancellationToken token )
	{
		if( !await CtsHelper.DelayAsync( FilterDebounceMs, token ) ) {
			return;
		}

		List<FileTypeRow> sourceTypes = this._allTypes;
		List<FileTypeEntryFilterRow> sourceFilters = this._allFilters;
		List<UnknownExtensionRow> sourceUnknown = this._allUnknownExtensions;
		FilteredRowsSnapshot? result = await Task.Run( () =>
		{
			if( token.IsCancellationRequested ) {
				return (FilteredRowsSnapshot?)null;
			}

			(List<FileTypeRow> types, List<FileTypeEntryFilterRow> filters) = OdooFileTypeRules.FilterRows( sourceTypes, sourceFilters, rawQuery );
			List<UnknownExtensionRow> unknown = OdooFileTypeRules.FilterUnknownExtensions( sourceUnknown, rawQuery );
			return new FilteredRowsSnapshot( types, filters, unknown );
		} );
		if( result is { } filtered && !token.IsCancellationRequested ) {
			this.ApplyFilteredResults( filtered.Types, filtered.Filters, filtered.Unknown );
		}
	}

	private void ApplyFilteredResults(
		List<FileTypeRow> types,
		List<FileTypeEntryFilterRow> filters,
		List<UnknownExtensionRow> unknown )
	{
		this.FilteredTypes.ReplaceAll( types );
		this.FilteredEntryFilters.ReplaceAll( filters );
		this.FilteredUnknownExtensions.ReplaceAll( unknown );
		this.TypesTabHeader = $"Registered Types ({types.Count})";
		this.FiltersTabHeader = $"Ignore Filters ({filters.Count})";
		this.UnknownTabHeader = !this._hasScannedVault
			? "Unknown Local Extensions"
			: this._isScanStale
				? $"Unknown Local Extensions ({unknown.Count}, stale)"
				: $"Unknown Local Extensions ({unknown.Count})";
		this.CountSummaryText = this._hasScannedVault
			? $"{types.Count} of {this._allTypes.Count} file type(s) · {filters.Count} of {this._allFilters.Count} ignore filter(s) · {unknown.Count} of {this._allUnknownExtensions.Count} unknown extension(s){( this._isScanStale ? " (stale)" : string.Empty )}"
			: $"{types.Count} of {this._allTypes.Count} file type(s) · {filters.Count} of {this._allFilters.Count} ignore filter(s)";
	}
}