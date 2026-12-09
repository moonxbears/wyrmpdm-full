using System.Collections.Frozen;

using HackPDM.Core.Application;

namespace HackPDM.Adapters.Common;

/// <summary>
/// Builds <see cref="PdmCallContext"/> instances and enforces <see cref="PdmExecutionPolicy"/>
/// narrowing invariants so per-call scopes can only tighten, never relax, session policies.
/// </summary>
public static class AdapterCallContextFactory
{
	public const string ReadOnlyScope = "pdm:read";
	public const string NoDestructiveScope = "pdm:no-destructive";
	public const string RequirePlanDigestScope = "pdm:require-plan-digest";
	public const string DenyOperationScopePrefix = "pdm:deny:";

	public static PdmCallContext Create(
		string transport,
		string? callerPrincipal = null,
		PdmExecutionPolicy? narrowedPolicy = null,
		string? callId = null )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( transport );

		string normalizedPrincipal = string.IsNullOrWhiteSpace( callerPrincipal )
			? "anonymous"
			: callerPrincipal.Trim();
		string normalizedCallId = string.IsNullOrWhiteSpace( callId )
			? Guid.NewGuid().ToString( "N" )
			: callId.Trim();

		return new PdmCallContext(
			CallId: normalizedCallId,
			CallerPrincipal: normalizedPrincipal,
			Transport: transport.Trim(),
			NarrowedPolicy: narrowedPolicy );
	}

	public static PdmCallContext CreateFromScopes(
		string transport,
		string? callerPrincipal,
		IEnumerable<string>? scopes,
		bool readOnly = false,
		bool allowDestructive = true,
		bool requirePlanConfirmationToken = false,
		IEnumerable<string>? deniedOperations = null,
		int maxConcurrentReads = 8,
		string? callId = null )
	{
		HashSet<string>? denied = deniedOperations is null
			? null
			: new HashSet<string>( deniedOperations.Where( static s => !string.IsNullOrWhiteSpace( s ) ).Select( static s => s.Trim() ), StringComparer.OrdinalIgnoreCase );

		if( scopes is not null )
		{
			foreach( string rawScope in scopes )
			{
				if( string.IsNullOrWhiteSpace( rawScope ) )
					continue;
				string scope = rawScope.Trim();
				if( string.Equals( scope, ReadOnlyScope, StringComparison.OrdinalIgnoreCase ) )
				{
					readOnly = true;
					allowDestructive = false;
				}
				else if( string.Equals( scope, NoDestructiveScope, StringComparison.OrdinalIgnoreCase ) )
				{
					allowDestructive = false;
				}
				else if( string.Equals( scope, RequirePlanDigestScope, StringComparison.OrdinalIgnoreCase ) )
				{
					requirePlanConfirmationToken = true;
				}
				else if( scope.StartsWith( DenyOperationScopePrefix, StringComparison.OrdinalIgnoreCase ) )
				{
					string op = scope[ DenyOperationScopePrefix.Length.. ].Trim();
					if( op.Length > 0 )
					{
						denied ??= new HashSet<string>( StringComparer.OrdinalIgnoreCase );
						denied.Add( op );
					}
				}
			}
		}

		PdmExecutionPolicy policy = new(
			ReadOnly: readOnly,
			AllowDestructive: allowDestructive,
			RequirePlanConfirmationToken: requirePlanConfirmationToken,
			DeniedOperations: denied is { Count: > 0 } ? denied.ToFrozenSet( StringComparer.OrdinalIgnoreCase ) : null,
			MaxConcurrentReads: Math.Max( 1, maxConcurrentReads ) );

		return Create( transport, callerPrincipal, policy, callId );
	}

	/// <summary>
	/// Computes the effective policy by narrowing <paramref name="sessionPolicy"/> with <paramref name="requestedNarrowing"/>.
	/// </summary>
	public static PdmExecutionPolicy NarrowPolicy(
		PdmExecutionPolicy sessionPolicy,
		PdmExecutionPolicy? requestedNarrowing )
	{
		ArgumentNullException.ThrowIfNull( sessionPolicy );
		if( requestedNarrowing is null )
			return sessionPolicy;

		IReadOnlySet<string>? mergedDenied = MergeDenied( sessionPolicy.DeniedOperations, requestedNarrowing.DeniedOperations );
		int maxReads = Math.Max( 1, Math.Min( sessionPolicy.MaxConcurrentReads, Math.Max( 1, requestedNarrowing.MaxConcurrentReads ) ) );

		return new PdmExecutionPolicy(
			ReadOnly: sessionPolicy.ReadOnly || requestedNarrowing.ReadOnly,
			AllowDestructive: sessionPolicy.AllowDestructive && requestedNarrowing.AllowDestructive,
			RequirePlanConfirmationToken: sessionPolicy.RequirePlanConfirmationToken || requestedNarrowing.RequirePlanConfirmationToken,
			DeniedOperations: mergedDenied,
			MaxConcurrentReads: maxReads );
	}

	private static IReadOnlySet<string>? MergeDenied( IReadOnlySet<string>? first, IReadOnlySet<string>? second )
	{
		if( first is null or { Count: 0 } )
			return second is { Count: > 0 } ? second : null;
		if( second is null or { Count: 0 } )
			return first;

		HashSet<string> union = new( first, StringComparer.OrdinalIgnoreCase );
		foreach( string item in second )
			union.Add( item );
		return union.ToFrozenSet( StringComparer.OrdinalIgnoreCase );
	}
}
