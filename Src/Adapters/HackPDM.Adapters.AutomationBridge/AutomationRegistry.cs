using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

using HackPDM.Core.Application;
using HackPDM.Core.Configuration;
using HackPDM.Core.Pdm;
using HackPDM.Core.Primitives;

namespace HackPDM.Adapters.AutomationBridge;

public sealed record AutomationPolicy
{
	public bool ReadOnly { get; init; }
	public bool AllowDestructive { get; init; } = true;
	public IReadOnlySet<string> Denied { get; init; } = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

	public static AutomationPolicy Default { get; } = new();

	public string? Refusal( AutomationCommandInfo info )
		=> IsDenied( info.Name ) ? $"'{info.Name}' is disabled by the automation policy"
			: ReadOnly && !info.IsReadOnly ? $"'{info.Name}' changes state and automation is in read-only mode"
			: !AllowDestructive && info.IsDestructive ? $"'{info.Name}' is destructive and destructive commands are disabled"
			: null;

	private bool IsDenied( string name )
		=> Denied is { Count: > 0 }
			&& ( Denied.Contains( name )
				|| Denied.Any( p => p.EndsWith( ".*", StringComparison.Ordinal )
					? name.StartsWith( p[ ..^1 ], StringComparison.OrdinalIgnoreCase )
					: string.Equals( p, name, StringComparison.OrdinalIgnoreCase ) ) );
}

public readonly struct CommandGroup(
	AutomationRegistry registry, string category, AutomationHints defaultHints = AutomationHints.None )
{
	public IAutomationCommand Add(
		string name, string title, string desc, Action<SchemaBuilder>? schema,
		Func<AutomationArgs, AutomationContext, object?> handler, AutomationHints? hints = null )
		=> registry.Register( $"{category}.{name}", title, desc, schema, hints ?? defaultHints, handler );

	public IAutomationCommand Add(
		string name, string title, string desc,
		Func<AutomationArgs, AutomationContext, object?> handler, AutomationHints? hints = null )
		=> Add( name, title, desc, null, handler, hints );

	public IAutomationCommand Add<T>(
		string name, string title, string desc, Action<SchemaBuilder>? schema,
		Func<AutomationArgs, AutomationContext, CancellationToken, Task<T>> handler, AutomationHints? hints = null )
		=> registry.Register( $"{category}.{name}", title, desc, schema, hints ?? defaultHints, handler );

	public IAutomationCommand Add<T>(
		string name, string title, string desc,
		Func<AutomationArgs, AutomationContext, CancellationToken, Task<T>> handler, AutomationHints? hints = null )
		=> Add( name, title, desc, null, handler, hints );
}

/// <summary>
/// Catalog of commands exposed over <see cref="AutomationBridgeServer"/>.
/// </summary>
public sealed class AutomationRegistry
{
	private static readonly Lazy<AutomationRegistry> SharedInstance =
		new( static () => new AutomationRegistry(), LazyThreadSafetyMode.ExecutionAndPublication );
	private readonly Lock _gate = new();
	private readonly Dictionary<string, IAutomationCommand> _commands = new( StringComparer.OrdinalIgnoreCase );
	private volatile AutomationPolicy _policy = AutomationPolicy.Default;
	private volatile Func<bool> _isLoggedIn = static () => false;
	private volatile Func<bool> _isUiAvailable = static () => false;

	public AutomationRegistry( AutomationEventHub? events = null )
	{
		Events = events ?? new AutomationEventHub();
		RegisterBuiltIns();
	}

	public static AutomationRegistry Shared => SharedInstance.Value;
	public AutomationEventHub Events { get; }

	public AutomationPolicy Policy
	{
		get => _policy;
		set => _policy = value ?? AutomationPolicy.Default;
	}

	public Func<bool> IsLoggedIn
	{
		get => _isLoggedIn;
		set => _isLoggedIn = value ?? ( static () => false );
	}

	public Func<bool> IsUiAvailable
	{
		get => _isUiAvailable;
		set => _isUiAvailable = value ?? ( static () => false );
	}

	public event Action<AutomationCommandInfo, AutomationContext, AutomationResult>? Invoked;

	public int Count
	{
		get
		{
			lock( _gate )
				return _commands.Count;
		}
	}

	public CommandGroup Group( string category, AutomationHints defaultHints = AutomationHints.None )
		=> new( this, category, defaultHints );

	public void Register( IAutomationCommand command )
	{
		ValidateName( command.Info.Name );
		lock( _gate )
			_commands[ command.Info.Name ] = command;
	}

	public IAutomationCommand Register(
		string name, string title, string description, Action<SchemaBuilder>? schema,
		AutomationHints hints, Func<AutomationArgs, AutomationContext, CancellationToken, Task<object?>> handler )
	{
		SchemaBuilder builder = new();
		schema?.Invoke( builder );
		string category = name.Contains( '.' ) ? name[ ..name.IndexOf( '.' ) ] : "general";
		DelegateAutomationCommand command = new( new( name, title, description, category, builder.Build(), hints ), handler );
		Register( command );
		return command;
	}

	public IAutomationCommand Register<T>(
		string name, string title, string description, Action<SchemaBuilder>? schema,
		AutomationHints hints, Func<AutomationArgs, AutomationContext, CancellationToken, Task<T>> handler )
		=> Register( name, title, description, schema, hints,
			async ( a, c, t ) => (object?)await handler( a, c, t ).ConfigureAwait( false ) );

	public IAutomationCommand Register(
		string name, string title, string description, Action<SchemaBuilder>? schema,
		AutomationHints hints, Func<AutomationArgs, AutomationContext, object?> handler )
		=> Register( name, title, description, schema, hints, ( a, c, _ ) => Task.FromResult( handler( a, c ) ) );

	public bool Unregister( string name )
	{
		lock( _gate )
			return _commands.Remove( name );
	}

	public bool TryGet( string name, out IAutomationCommand command )
	{
		lock( _gate )
			return _commands.TryGetValue( name, out command! );
	}

	public IReadOnlyList<AutomationCommandInfo> List( string? category = null, string? search = null )
	{
		IAutomationCommand[] all;
		lock( _gate )
			all = [ .. _commands.Values ];
		return all
			.Select( static c => c.Info )
			.Where( i => category is null || string.Equals( i.Category, category, StringComparison.OrdinalIgnoreCase ) )
			.Where( i => search is null
				|| i.Name.Contains( search, StringComparison.OrdinalIgnoreCase )
				|| i.Title.Contains( search, StringComparison.OrdinalIgnoreCase )
				|| i.Description.Contains( search, StringComparison.OrdinalIgnoreCase ) )
			.OrderBy( static i => i.Name, StringComparer.Ordinal )
			.ToList();
	}

	public Task<AutomationResult> InvokeAsync(
		string name, string? argumentsJson, string caller = "in-process", CancellationToken token = default )
	{
		AutomationArgs args;
		try
		{
			args = AutomationArgs.Parse( argumentsJson );
		}
		catch( Exception e ) when( e is JsonException or AutomationException )
		{
			return Task.FromResult( AutomationResult.Failure(
				AutomationErrorCodes.InvalidArguments, $"arguments are not a JSON object: {e.Message}", null, 0 ) );
		}
		return InvokeAsync( name, args, caller, token );
	}

	public async Task<AutomationResult> InvokeAsync(
		string name, AutomationArgs args, string caller = "in-process", CancellationToken token = default )
	{
		Stopwatch sw = Stopwatch.StartNew();
		AutomationResult Fail( string code, string message )
			=> AutomationResult.Failure( code, message, null, sw.ElapsedMilliseconds );

		if( !TryGet( name, out IAutomationCommand command ) )
		{
			string? hint = List().Select( static i => i.Name )
				.FirstOrDefault( n => n.EndsWith( name, StringComparison.OrdinalIgnoreCase ) );
			string suggestion = hint is null ? "" : $" (did you mean '{hint}'?)";
			return Fail(
				AutomationErrorCodes.UnknownCommand,
				$"unknown command '{name}'{suggestion}; call automation.list for the catalog" );
		}

		AutomationCommandInfo info = command.Info;
		AutomationContext context = new() { Registry = this, Caller = caller };
		AutomationResult result = Policy.Refusal( info ) is { } refusal
			? Fail( AutomationErrorCodes.Disabled, refusal )
			: info.RequiresUi && !AutomationSafe.TryGet( IsUiAvailable )
				? Fail( AutomationErrorCodes.UiUnavailable, "the desktop UI is not running in this process" )
			: info.RequiresLogin && !AutomationSafe.TryGet( IsLoggedIn )
				? Fail( AutomationErrorCodes.NotLoggedIn, "not signed in to Odoo; call session.login first (or session.status to see why)" )
			: await RunAsync( command, args, context, sw, token ).ConfigureAwait( false );

		if( result.Ok )
			HackLogger.Debug( "Automation", $"[{context.CallId}] {caller} -> {info.Name} ok in {result.ElapsedMs} ms" );
		else
			HackLogger.Info( "Automation", $"[{context.CallId}] {caller} -> {info.Name} failed ({result.ErrorCode}): {result.ErrorMessage}" );

		if( Invoked is { } invoked )
			AutomationSafe.RunQuiet( () => invoked( info, context, result ) );
		return result;
	}

	private static async Task<AutomationResult> RunAsync(
		IAutomationCommand command, AutomationArgs args, AutomationContext context, Stopwatch sw, CancellationToken token )
	{
		try
		{
			object? value = await command.ExecuteAsync( args, context, token ).ConfigureAwait( false );
			return AutomationResult.Success( AutomationValueSerializer.ToNode( value ), sw.ElapsedMilliseconds );
		}
		catch( Exception e )
		{
			(string code, string message, JsonNode? data) = e switch
			{
				AutomationException ae => ( ae.Code, ae.Message, AutomationValueSerializer.ToNode( ae.Details ) ),
				OperationCanceledException when token.IsCancellationRequested => ( AutomationErrorCodes.Cancelled, "the call was cancelled", null ),
				OperationCanceledException oce => (
					AutomationErrorCodes.Cancelled,
					string.IsNullOrWhiteSpace( oce.Message ) ? "the operation was cancelled" : oce.Message, null ),
				TimeoutException te => ( AutomationErrorCodes.Timeout, te.Message, null ),
				PdmOperationInProgressException pe => ( AutomationErrorCodes.Busy, pe.Message, null ),
				OdooException oe => ( AutomationErrorCodes.ServerError, oe.Message, null ),
				_ => ( AutomationErrorCodes.Internal, $"{e.GetType().Name}: {e.Message}", null ),
			};
			if( code == AutomationErrorCodes.Internal )
				HackLogger.Error( "Automation", $"[{context.CallId}] {command.Info.Name} threw: {e.Message}", e );
			return AutomationResult.Failure( code, message, data, sw.ElapsedMilliseconds );
		}
	}

	private static void ValidateName( string name )
	{
		if( string.IsNullOrWhiteSpace( name )
			|| name.Any( static c => !( char.IsAsciiLetterOrDigit( c ) || c is '.' or '_' or '-' ) ) )
			throw new ArgumentException( $"automation command names may only use letters, digits, '.', '_' and '-': '{name}'", nameof( name ) );
	}

	private void RegisterBuiltIns()
	{
		CommandGroup auto = Group( "automation", AutomationHints.ReadOnly | AutomationHints.Idempotent );
		auto.Add( "list", "List commands",
			"Lists every automation command with its JSON input schema and behavior hints. "
				+ "Filter by category or a free-text search.",
			static s => s.Strings( ("category", "Only this category"), ("search", "Substring of name/title/description") )
				.Boolean( "schemas", "Include input schemas (default true)", @default: true ),
			( a, _ ) =>
			{
				bool schemas = a.Bool( "schemas", true );
				return AutomationValueSerializer.ToJsonArray( List( a.String( "category" ), a.String( "search" ) ).Select( info =>
				{
					JsonObject json = info.ToJson();
					if( !schemas )
						json.Remove( "inputSchema" );
					return (JsonNode)json;
				} ) );
			} );

		auto.Add( "describe", "Describe the client",
			"Summary of this client and its automation surface: version, process, policy, UI availability, login state, categories with counts.",
			( _, _ ) =>
			{
				IReadOnlyList<AutomationCommandInfo> all = List();
				return new
				{
					product = "HackPDM",
					clientVersion = ClientUpdate.CurrentText,
					protocolVersion = AutomationBridgeServer.ProtocolVersion,
					processId = Environment.ProcessId,
					os = RuntimeInformation.OSDescription,
					uiAvailable = AutomationSafe.TryGet( IsUiAvailable ),
					loggedIn = AutomationSafe.TryGet( IsLoggedIn ),
					policy = new { Policy.ReadOnly, Policy.AllowDestructive, denied = Policy.Denied.ToArray() },
					commandCount = all.Count,
					categories = all
						.GroupBy( static i => i.Category )
						.OrderBy( static g => g.Key )
						.ToDictionary( static g => g.Key, static g => g.Count() ),
					lastEventSequence = Events.LastSequence,
				};
			} );

		CommandGroup events = Group( "events", AutomationHints.ReadOnly );
		events.Add( "poll", "Poll events",
			"Returns client events with a sequence number greater than 'after'.",
			static s => s.Integer( "after", "Return events after this sequence number (0 = oldest kept)", @default: 0 )
				.Integer( "max", "Maximum events to return", @default: 200, minimum: 1, maximum: 2000 )
				.String( "kind_prefix", "Only kinds starting with this, e.g. 'dialog.' or 'status.'" ),
			( a, _ ) => new
			{
				lastSequence = Events.LastSequence,
				events = Events.Since( a.Int( "after", 0 ), a.Int( "max", 200 ), a.String( "kind_prefix" ) )
					.Select( static e => e.ToJson() )
					.ToList(),
			} );

		events.Add( "wait", "Wait for an event",
			"Blocks until an event whose kind starts with 'kind_prefix' arrives after sequence 'after', or the timeout passes.",
			static s => s.String( "kind_prefix", "Event kind prefix to wait for", required: true )
				.Integer( "after", "Only events after this sequence (default: now)" )
				.String( "contains", "Substring that must appear in the event payload JSON" )
				.TimeoutMs( 30_000, "How long to wait", 0, 600_000 ),
			async ( a, _, token ) =>
			{
				string prefix = a.RequiredString( "kind_prefix" );
				string? contains = a.String( "contains" );
				long after = a.Int( "after" ) ?? Events.LastSequence;
				AutomationEvent? evt = await Events.WaitForAsync(
					after,
					e => e.Kind.StartsWith( prefix, StringComparison.OrdinalIgnoreCase )
						&& ( contains is null || ( e.Payload?.ToJsonString() ?? "" ).Contains( contains, StringComparison.OrdinalIgnoreCase ) ),
					a.TimeSpanMs( "timeout_ms", 30_000 ),
					token ).ConfigureAwait( false );
				return new { found = evt is not null, @event = evt?.ToJson(), lastSequence = Events.LastSequence };
			} );
	}
}
