using System.Text.Json.Nodes;

using HackPDM.Core.Contracts;
using HackPDM.Core.Primitives;
using HackPDM.Presentation.Contracts;
using HackPDM.Presentation.Dialogs;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace HackPDM.Adapters.AutomationBridge;

/// <summary>How message boxes raised while an automation command runs are handled.</summary>
public enum AutomationDialogMode
{
	Show,
	AutoOk,
	AutoAccept,
	AutoDecline,
}

public sealed record CapturedDialog(
	string Caption, string Message, MessageBoxButtons Buttons, DialogResult? AutoAnswer, DateTimeOffset Time );

public sealed record OpenAutomationDialog(
	int Id,
	string Caption,
	string Message,
	MessageBoxButtons Buttons,
	IReadOnlyList<DialogResult> AllowedResults,
	DateTimeOffset OpenedAt,
	Func<DialogResult, bool?, bool> Respond,
	string? OptionLabel = null,
	bool DefaultOptionChecked = false );

public readonly struct DialogCaptureRun( AutomationArgs args, AutomationEventHub events, int maxLog )
{
	private readonly AutomationDialogMode _mode = AutomationAwareDialogService.ParseModeOrDefault( args );
	private readonly List<CapturedDialog> _dialogs = [];
	private readonly long _startSeq = events.LastSequence;

	public IDisposable Begin()
	{
		return AutomationAwareDialogService.BeginScope( this._mode, this._dialogs );
	}

	public List<object> DialogSummaries()
	{
		return this._dialogs.Select( static d => ( object )new {
			d.Caption,
			d.Message,
			buttons = d.Buttons.ToString(),
			autoAnswer = d.AutoAnswer?.ToString(),
		} ).ToList();
	}

	public List<JsonNode?> StatusLog()
	{
		return events.PayloadsSince( this._startSeq, maxLog, "status.log" );
	}
}

/// <summary>
/// Instance-scoped tracker for open automation dialogs shared via DI between
/// <see cref="AutomationAwareDialogService"/> and <see cref="AutomationHost"/>.
/// </summary>
public sealed class AutomationDialogTracker
{
	private readonly Lock _openGate = new();
	private readonly List<OpenAutomationDialog> _open = [];
	private int _nextDialogId;

	public IReadOnlyList<OpenAutomationDialog> OpenDialogs {
		get {
			lock( this._openGate ) {
				return [ .. this._open ];
			}
		}
	}

	internal int NextId()
	{
		return Interlocked.Increment( ref this._nextDialogId );
	}

	internal void Add( OpenAutomationDialog entry )
	{
		ArgumentNullException.ThrowIfNull( entry );
		lock( this._openGate ) {
			this._open.Add( entry );
		}
	}

	internal void Remove( OpenAutomationDialog entry )
	{
		ArgumentNullException.ThrowIfNull( entry );
		lock( this._openGate ) {
			this._open.Remove( entry );
		}
	}

	public OpenAutomationDialog Respond( int? id, DialogResult result, bool? optionChecked = null )
	{
		IReadOnlyList<OpenAutomationDialog> open = this.OpenDialogs;
		if( open.Count == 0 ) {
			throw AutomationException.NotFound( "no dialog is open" );
		}

		OpenAutomationDialog dialog = id is int wanted
			? open.FirstOrDefault( d => d.Id == wanted ) ?? throw AutomationException.NotFound( $"no open dialog {wanted}" )
			: open[ ^1 ];

		if( !dialog.AllowedResults.Contains( result ) ) {
			throw AutomationException.Invalid(
				$"dialog {dialog.Id} offers {string.Join( ", ", dialog.AllowedResults )}, not {result}" );
		}

		dialog.Respond( result, optionChecked );
		return dialog;
	}
}

/// <summary>
/// Decorates <see cref="IDialogService"/> for automation runs: answers dialogs according to the active
/// <see cref="AutomationDialogMode"/> scope, preserves checkbox state on <see cref="ConfirmWithOptionAsync"/>,
/// tracks open modal dialogs for <c>dialogs.list</c>/<c>dialogs.respond</c>, and publishes
/// <c>dialog.opened</c>/<c>dialog.closed</c> events without polluting <c>HackPDM.Core</c>.
/// </summary>
public sealed class AutomationAwareDialogService(
	IDialogService inner,
	AutomationEventHub events,
	AutomationWindows? windows = null,
	AutomationDialogTracker? tracker = null ) : IDialogService
{
	public static readonly string[] ModeNames = [ "auto_ok", "auto_accept", "auto_decline", "show" ];

	private static readonly AsyncLocal<Scope?> s_currentScope = new();
	private readonly IDialogService _inner = inner ?? throw new ArgumentNullException( nameof( inner ) );
	private readonly AutomationEventHub _events = events ?? throw new ArgumentNullException( nameof( events ) );
	private readonly AutomationWindows? _windows = windows;
	private readonly AutomationDialogTracker _tracker = tracker ?? new AutomationDialogTracker();

	public static AutomationDialogMode? ActiveMode => s_currentScope.Value?.Mode;

	public IReadOnlyList<OpenAutomationDialog> OpenDialogs => this._tracker.OpenDialogs;

	public static IDisposable BeginScope( AutomationDialogMode mode, List<CapturedDialog>? captured = null )
	{
		return s_currentScope.Value = new Scope( mode, captured ?? [], s_currentScope.Value );
	}

	public async Task<DialogResult> ShowMessageAsync(
		string message,
		string? caption = null,
		MessageBoxButtons buttons = MessageBoxButtons.OK,
		MessageBoxIcon icon = MessageBoxIcon.Information )
	{
		if( TryAutoAnswer( message, caption, buttons, out DialogResult autoAnswer ) ) {
			return autoAnswer;
		}

		string safeCaption = string.IsNullOrWhiteSpace( caption ) ? "Info" : caption;
		int dialogId = this._tracker.NextId();
		TaskCompletionSource<DialogResult> automationTcs = new( TaskCreationOptions.RunContinuationsAsynchronously );
		OpenAutomationDialog entry = new(
			dialogId,
			safeCaption,
			message,
			buttons,
			ResultsFor( buttons ),
			DateTimeOffset.Now,
			( res, _ ) => automationTcs.TrySetResult( res ) );

		this._tracker.Add( entry );
		this._events.Publish( "dialog.opened", DescribeDialog( entry ) );

		DialogResult? finalResult = null;
		try {
			Task<DialogResult> uiTask = this._inner.ShowMessageAsync( message, caption, buttons, icon );
			Task completed = await Task.WhenAny( uiTask, automationTcs.Task ).ConfigureAwait( false );
			if( ReferenceEquals( completed, automationTcs.Task ) ) {
				DialogResult chosen = await automationTcs.Task.ConfigureAwait( false );
				finalResult = chosen;
				this.CloseMatchingMessageWindow();
				return chosen;
			}

			DialogResult uiResult = await uiTask.ConfigureAwait( false );
			finalResult = uiResult;
			return uiResult;
		} finally {
			this._tracker.Remove( entry );
			this._events.Publish( "dialog.closed", new {
				id = entry.Id,
				caption = entry.Caption,
				result = finalResult?.ToString(),
			} );
		}
	}

	public async Task<bool> ConfirmAsync( string message, string caption, MessageBoxIcon icon = MessageBoxIcon.Question )
	{
		DialogResult result = await this.ShowMessageAsync( message, caption, MessageBoxButtons.YesNoCancel, icon ).ConfigureAwait( false );
		return DialogRules.IsConfirmResultApproved( result );
	}

	public async Task<ConfirmWithOptionResult> ConfirmWithOptionAsync(
		string message,
		string caption,
		string optionLabel,
		bool defaultOptionChecked = false,
		MessageBoxIcon icon = MessageBoxIcon.Question )
	{
		if( TryAutoAnswer( message, caption, MessageBoxButtons.YesNoCancel, out DialogResult autoAnswer ) ) {
			bool confirmed = DialogRules.IsConfirmResultApproved( autoAnswer );
			return new ConfirmWithOptionResult( confirmed, confirmed && defaultOptionChecked );
		}

		string safeCaption = string.IsNullOrWhiteSpace( caption ) ? "Confirm" : caption;
		int dialogId = this._tracker.NextId();
		TaskCompletionSource<ConfirmWithOptionResult> automationTcs = new( TaskCreationOptions.RunContinuationsAsynchronously );
		OpenAutomationDialog entry = new(
			dialogId,
			safeCaption,
			message,
			MessageBoxButtons.YesNoCancel,
			ResultsFor( MessageBoxButtons.YesNoCancel ),
			DateTimeOffset.Now,
			( res, optionChecked ) =>
			{
				bool confirmed = DialogRules.IsConfirmResultApproved( res );
				bool effectiveChecked = confirmed && ( optionChecked ?? defaultOptionChecked );
				return automationTcs.TrySetResult( new ConfirmWithOptionResult( confirmed, effectiveChecked ) );
			},
			OptionLabel: optionLabel,
			DefaultOptionChecked: defaultOptionChecked );

		this._tracker.Add( entry );
		this._events.Publish( "dialog.opened", DescribeDialog( entry ) );

		ConfirmWithOptionResult? finalResult = null;
		try {
			Task<ConfirmWithOptionResult> uiTask = this._inner.ConfirmWithOptionAsync(
				message,
				caption,
				optionLabel,
				defaultOptionChecked,
				icon );
			Task completed = await Task.WhenAny( uiTask, automationTcs.Task ).ConfigureAwait( false );
			if( ReferenceEquals( completed, automationTcs.Task ) ) {
				ConfirmWithOptionResult chosen = await automationTcs.Task.ConfigureAwait( false );
				finalResult = chosen;
				this.CloseMatchingMessageWindow();
				return chosen;
			}

			ConfirmWithOptionResult uiResult = await uiTask.ConfigureAwait( false );
			finalResult = uiResult;
			return uiResult;
		} finally {
			this._tracker.Remove( entry );
			this._events.Publish( "dialog.closed", new {
				id = entry.Id,
				caption = entry.Caption,
				result = finalResult is { } r ? ( r.Confirmed ? DialogResult.Yes.ToString() : DialogResult.Cancel.ToString() ) : null,
				optionChecked = finalResult?.OptionChecked,
			} );
		}
	}

	public Task ShowErrorAsync( PdmError error )
	{
		ArgumentNullException.ThrowIfNull( error );
		return this.ShowMessageAsync( error.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error );
	}

	public OpenAutomationDialog Respond( int? id, DialogResult result, bool? optionChecked = null )
	{
		return this._tracker.Respond( id, result, optionChecked );
	}

	public static object DescribeDialog( OpenAutomationDialog d )
	{
		ArgumentNullException.ThrowIfNull( d );
		return new {
			id = d.Id,
			caption = d.Caption,
			message = d.Message,
			buttons = d.Buttons.ToString(),
			results = d.AllowedResults.Select( static x => x.ToString() ).ToList(),
			openedAt = d.OpenedAt,
			optionLabel = d.OptionLabel,
			defaultOptionChecked = d.OptionLabel is not null ? ( bool? )d.DefaultOptionChecked : null,
		};
	}

	public static IReadOnlyList<DialogResult> ResultsFor( MessageBoxButtons buttons )
	{
		return buttons switch {
			MessageBoxButtons.OKCancel => [ DialogResult.Cancel, DialogResult.OK ],
			MessageBoxButtons.AbortRetryIgnore => [ DialogResult.Abort, DialogResult.Retry, DialogResult.Ignore ],
			MessageBoxButtons.YesNoCancel => [ DialogResult.Cancel, DialogResult.No, DialogResult.Yes ],
			MessageBoxButtons.YesNo => [ DialogResult.No, DialogResult.Yes ],
			MessageBoxButtons.RetryCancel => [ DialogResult.Cancel, DialogResult.Retry ],
			MessageBoxButtons.CancelTryContinue => [ DialogResult.Cancel, DialogResult.TryAgain, DialogResult.Continue ],
			_ => [ DialogResult.OK ],
		};
	}

	public static bool TryParseMode( string? text, out AutomationDialogMode mode )
	{
		mode = AutomationDialogMode.AutoOk;
		return !string.IsNullOrWhiteSpace( text )
			&& Enum.TryParse( text.Replace( "_", string.Empty, StringComparison.Ordinal ), ignoreCase: true, out mode );
	}

	public static AutomationDialogMode ParseModeOrDefault( AutomationArgs args )
	{
		return TryParseMode( args.String( "dialogs" ), out AutomationDialogMode parsed ) ? parsed : AutomationDialogMode.AutoOk;
	}

	public static DialogResult Affirmative( MessageBoxButtons buttons )
	{
		return buttons switch {
			MessageBoxButtons.YesNo or MessageBoxButtons.YesNoCancel => DialogResult.Yes,
			MessageBoxButtons.RetryCancel or MessageBoxButtons.AbortRetryIgnore => DialogResult.Retry,
			MessageBoxButtons.CancelTryContinue => DialogResult.Continue,
			_ => DialogResult.OK,
		};
	}

	public static DialogResult Negative( MessageBoxButtons buttons )
	{
		return buttons switch {
			MessageBoxButtons.YesNo => DialogResult.No,
			MessageBoxButtons.AbortRetryIgnore => DialogResult.Abort,
			MessageBoxButtons.OK => DialogResult.OK,
			_ => DialogResult.Cancel,
		};
	}

	private static bool TryAutoAnswer( string? message, string? caption, MessageBoxButtons buttons, out DialogResult answer )
	{
		answer = DialogResult.None;
		if( s_currentScope.Value is not { } scope ) {
			return false;
		}

		DialogResult? auto = scope.Mode switch
		{
			AutomationDialogMode.AutoOk when buttons == MessageBoxButtons.OK => DialogResult.OK,
			AutomationDialogMode.AutoAccept => Affirmative( buttons ),
			AutomationDialogMode.AutoDecline => Negative( buttons ),
			_ => null,
		};
		scope.Record( new CapturedDialog( caption ?? string.Empty, message ?? string.Empty, buttons, auto, DateTimeOffset.Now ) );
		if( auto is not { } value ) {
			return false;
		}
		answer = value;
		return true;
	}

	private void CloseMatchingMessageWindow()
	{
		if( this._windows is null ) {
			return;
		}
		AutomationWindows tracked = this._windows;
		_ = UiThread.RunAsync( () => {
			foreach( (int _, Window window) in tracked.All.Reverse() ) {
				if( ReferenceEquals( window, tracked.MainWindow ) ) {
					continue;
				}
				object? content = ( window.Content as Frame )?.Content ?? window.Content;
				if( content is not null && string.Equals( content.GetType().Name, "MessageBox", StringComparison.Ordinal ) ) {
					window.Close();
					break;
				}
			}
		} );
	}

	private sealed class Scope( AutomationDialogMode mode, List<CapturedDialog> captured, Scope? previous ) : IDisposable
	{
		private readonly Lock _gate = new();
		public AutomationDialogMode Mode { get; } = mode;

		public void Record( CapturedDialog dialog )
		{
			lock( this._gate ) {
				captured.Add( dialog );
			}
		}

		public void Dispose()
		{
			if( ReferenceEquals( s_currentScope.Value, this ) ) {
				s_currentScope.Value = previous;
			}
		}
	}
}