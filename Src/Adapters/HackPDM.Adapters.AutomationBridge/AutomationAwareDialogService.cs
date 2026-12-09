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
	Func<DialogResult, bool> Respond );

public readonly struct DialogCaptureRun( AutomationArgs args, AutomationEventHub events, int maxLog )
{
	private readonly AutomationDialogMode _mode = AutomationAwareDialogService.ParseModeOrDefault( args );
	private readonly List<CapturedDialog> _dialogs = [];
	private readonly long _startSeq = events.LastSequence;

	public IDisposable Begin() => AutomationAwareDialogService.BeginScope( _mode, _dialogs );

	public List<object> DialogSummaries() => _dialogs.Select( static d => (object)new
	{
		d.Caption, d.Message, buttons = d.Buttons.ToString(), autoAnswer = d.AutoAnswer?.ToString(),
	} ).ToList();

	public List<JsonNode?> StatusLog() => events.PayloadsSince( _startSeq, maxLog, "status.log" );
}

/// <summary>
/// Decorates <see cref="IDialogService"/> for automation runs: answers dialogs according to the active
/// <see cref="AutomationDialogMode"/> scope, tracks open modal dialogs for <c>dialogs.list</c>/<c>dialogs.respond</c>,
/// and publishes <c>dialog.opened</c>/<c>dialog.closed</c> events without polluting <c>HackPDM.Core</c>.
/// </summary>
public sealed class AutomationAwareDialogService(
	IDialogService inner,
	AutomationEventHub events,
	AutomationWindows? windows = null ) : IDialogService
{
	public static readonly string[] ModeNames = [ "auto_ok", "auto_accept", "auto_decline", "show" ];

	private static readonly AsyncLocal<Scope?> CurrentScope = new();
	private readonly Lock _openGate = new();
	private readonly List<OpenAutomationDialog> _open = [];
	private int _nextDialogId;

	public static AutomationDialogMode? ActiveMode => CurrentScope.Value?.Mode;

	public IReadOnlyList<OpenAutomationDialog> OpenDialogs
	{
		get
		{
			lock( _openGate )
				return [ .. _open ];
		}
	}

	public static IDisposable BeginScope( AutomationDialogMode mode, List<CapturedDialog>? captured = null )
		=> CurrentScope.Value = new Scope( mode, captured ?? [], CurrentScope.Value );

	public async Task<DialogResult> ShowMessageAsync(
		string message,
		string? caption = null,
		MessageBoxButtons buttons = MessageBoxButtons.OK,
		MessageBoxIcon icon = MessageBoxIcon.Information )
	{
		if( TryAutoAnswer( message, caption, buttons, out DialogResult autoAnswer ) )
			return autoAnswer;

		string safeCaption = string.IsNullOrWhiteSpace( caption ) ? "Info" : caption;
		int dialogId = Interlocked.Increment( ref _nextDialogId );
		TaskCompletionSource<DialogResult> automationTcs = new( TaskCreationOptions.RunContinuationsAsynchronously );
		OpenAutomationDialog entry = new(
			dialogId,
			safeCaption,
			message,
			buttons,
			ResultsFor( buttons ),
			DateTimeOffset.Now,
			res => automationTcs.TrySetResult( res ) );

		lock( _openGate )
			_open.Add( entry );

		events.Publish( "dialog.opened", DescribeDialog( entry ) );

		DialogResult? finalResult = null;
		try
		{
			Task<DialogResult> uiTask = inner.ShowMessageAsync( message, caption, buttons, icon );
			Task completed = await Task.WhenAny( uiTask, automationTcs.Task ).ConfigureAwait( false );
			if( ReferenceEquals( completed, automationTcs.Task ) )
			{
				DialogResult chosen = await automationTcs.Task.ConfigureAwait( false );
				finalResult = chosen;
				CloseMatchingMessageWindow();
				return chosen;
			}

			DialogResult uiResult = await uiTask.ConfigureAwait( false );
			finalResult = uiResult;
			return uiResult;
		}
		finally
		{
			lock( _openGate )
				_open.Remove( entry );
			events.Publish( "dialog.closed", new
			{
				id = entry.Id,
				caption = entry.Caption,
				result = finalResult?.ToString(),
			} );
		}
	}

	public async Task<bool> ConfirmAsync( string message, string caption, MessageBoxIcon icon = MessageBoxIcon.Question )
		=> DialogRules.IsConfirmResultApproved(
			await ShowMessageAsync( message, caption, MessageBoxButtons.YesNoCancel, icon ).ConfigureAwait( false ) );

	public Task ShowErrorAsync( PdmError error )
		=> ShowMessageAsync( error.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error );

	public OpenAutomationDialog Respond( int? id, DialogResult result )
	{
		IReadOnlyList<OpenAutomationDialog> open = OpenDialogs;
		if( open.Count == 0 )
			throw AutomationException.NotFound( "no dialog is open" );

		OpenAutomationDialog dialog = id is int wanted
			? open.FirstOrDefault( d => d.Id == wanted ) ?? throw AutomationException.NotFound( $"no open dialog {wanted}" )
			: open[ ^1 ];

		if( !dialog.AllowedResults.Contains( result ) )
		{
			throw AutomationException.Invalid(
				$"dialog {dialog.Id} offers {string.Join( ", ", dialog.AllowedResults )}, not {result}" );
		}

		dialog.Respond( result );
		return dialog;
	}

	public static object DescribeDialog( OpenAutomationDialog d ) => new
	{
		id = d.Id,
		caption = d.Caption,
		message = d.Message,
		buttons = d.Buttons.ToString(),
		results = d.AllowedResults.Select( static x => x.ToString() ).ToList(),
		openedAt = d.OpenedAt,
	};

	public static IReadOnlyList<DialogResult> ResultsFor( MessageBoxButtons buttons ) => buttons switch
	{
		MessageBoxButtons.OKCancel => [ DialogResult.Cancel, DialogResult.OK ],
		MessageBoxButtons.AbortRetryIgnore => [ DialogResult.Abort, DialogResult.Retry, DialogResult.Ignore ],
		MessageBoxButtons.YesNoCancel => [ DialogResult.Cancel, DialogResult.No, DialogResult.Yes ],
		MessageBoxButtons.YesNo => [ DialogResult.No, DialogResult.Yes ],
		MessageBoxButtons.RetryCancel => [ DialogResult.Cancel, DialogResult.Retry ],
		MessageBoxButtons.CancelTryContinue => [ DialogResult.Cancel, DialogResult.TryAgain, DialogResult.Continue ],
		_ => [ DialogResult.OK ],
	};

	public static bool TryParseMode( string? text, out AutomationDialogMode mode )
	{
		mode = AutomationDialogMode.AutoOk;
		return !string.IsNullOrWhiteSpace( text )
			&& Enum.TryParse( text.Replace( "_", "", StringComparison.Ordinal ), ignoreCase: true, out mode );
	}

	public static AutomationDialogMode ParseModeOrDefault( AutomationArgs args )
		=> TryParseMode( args.String( "dialogs" ), out AutomationDialogMode parsed ) ? parsed : AutomationDialogMode.AutoOk;

	public static DialogResult Affirmative( MessageBoxButtons buttons ) => buttons switch
	{
		MessageBoxButtons.YesNo or MessageBoxButtons.YesNoCancel => DialogResult.Yes,
		MessageBoxButtons.RetryCancel or MessageBoxButtons.AbortRetryIgnore => DialogResult.Retry,
		MessageBoxButtons.CancelTryContinue => DialogResult.Continue,
		_ => DialogResult.OK,
	};

	public static DialogResult Negative( MessageBoxButtons buttons ) => buttons switch
	{
		MessageBoxButtons.YesNo => DialogResult.No,
		MessageBoxButtons.AbortRetryIgnore => DialogResult.Abort,
		MessageBoxButtons.OK => DialogResult.OK,
		_ => DialogResult.Cancel,
	};

	private static bool TryAutoAnswer( string? message, string? caption, MessageBoxButtons buttons, out DialogResult answer )
	{
		answer = DialogResult.None;
		if( CurrentScope.Value is not { } scope )
			return false;

		DialogResult? auto = scope.Mode switch
		{
			AutomationDialogMode.AutoOk when buttons == MessageBoxButtons.OK => DialogResult.OK,
			AutomationDialogMode.AutoAccept => Affirmative( buttons ),
			AutomationDialogMode.AutoDecline => Negative( buttons ),
			_ => null,
		};
		scope.Record( new CapturedDialog( caption ?? "", message ?? "", buttons, auto, DateTimeOffset.Now ) );
		if( auto is not { } value )
			return false;
		answer = value;
		return true;
	}

	private void CloseMatchingMessageWindow()
	{
		if( windows is null )
			return;
		_ = UiThread.RunAsync( () =>
		{
			foreach( var (_, window) in windows.All.Reverse() )
			{
				if( ReferenceEquals( window, windows.MainWindow ) )
					continue;
				object? content = ( window.Content as Frame )?.Content ?? window.Content;
				if( content is not null && string.Equals( content.GetType().Name, "MessageBox", StringComparison.Ordinal ) )
				{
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
			lock( _gate )
				captured.Add( dialog );
		}

		public void Dispose()
		{
			if( ReferenceEquals( CurrentScope.Value, this ) )
				CurrentScope.Value = previous;
		}
	}
}
