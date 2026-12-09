namespace HackPDM.Adapters.Tests.Common;

public sealed class AdapterCallContextFactoryTests
{
	[Fact]
	public void Create_NormalizesPrincipalAndGeneratesCallId()
	{
		PdmCallContext ctx = AdapterCallContextFactory.Create( " rest ", "  alice  " );
		Assert.Equal( "rest", ctx.Transport );
		Assert.Equal( "alice", ctx.CallerPrincipal );
		Assert.False( string.IsNullOrWhiteSpace( ctx.CallId ) );
		Assert.Null( ctx.NarrowedPolicy );

		PdmCallContext anon = AdapterCallContextFactory.Create( "mcp" );
		Assert.Equal( "anonymous", anon.CallerPrincipal );
	}

	[Fact]
	public void NarrowPolicy_OnlyTightens_NeverRelaxes()
	{
		PdmExecutionPolicy strictSession = new(
			ReadOnly: true,
			AllowDestructive: false,
			RequirePlanConfirmationToken: true,
			DeniedOperations: new HashSet<string>( [ "pdm.execute_commit" ], StringComparer.OrdinalIgnoreCase ),
			MaxConcurrentReads: 4 );

		PdmExecutionPolicy permissiveCall = new(
			ReadOnly: false,
			AllowDestructive: true,
			RequirePlanConfirmationToken: false,
			DeniedOperations: new HashSet<string>( [ "pdm.execute_checkout" ], StringComparer.OrdinalIgnoreCase ),
			MaxConcurrentReads: 32 );

		PdmExecutionPolicy effective = AdapterCallContextFactory.NarrowPolicy( strictSession, permissiveCall );
		Assert.True( effective.ReadOnly );
		Assert.False( effective.AllowDestructive );
		Assert.True( effective.RequirePlanConfirmationToken );
		Assert.Equal( 4, effective.MaxConcurrentReads );
		Assert.NotNull( effective.DeniedOperations );
		Assert.Contains( "pdm.execute_commit", effective.DeniedOperations! );
		Assert.Contains( "pdm.execute_checkout", effective.DeniedOperations! );
	}

	[Fact]
	public void CreateFromScopes_MapsStandardPdmScopesToPolicy()
	{
		PdmCallContext ctx = AdapterCallContextFactory.CreateFromScopes(
			"graphql",
			"svc-ci",
			[ "pdm:read", "pdm:require-plan-digest", "pdm:deny:pdm.execute_commit" ] );

		Assert.NotNull( ctx.NarrowedPolicy );
		Assert.True( ctx.NarrowedPolicy!.ReadOnly );
		Assert.False( ctx.NarrowedPolicy.AllowDestructive );
		Assert.True( ctx.NarrowedPolicy.RequirePlanConfirmationToken );
		Assert.Contains( "pdm.execute_commit", ctx.NarrowedPolicy.DeniedOperations! );
	}
}
