namespace HackPDM.Adapters.Tests.Common;

[CollectionDefinition( "CoreStatics", DisableParallelization = true )]
public sealed class CoreStaticsCollection;

[Collection( "CoreStatics" )]
public sealed class PdmAdapterHostBuilderTests
{
	[Fact]
	public async Task Build_InitializesAllPorts_AndBridgesEventsWithoutUi()
	{
		InMemorySettingsProvider settings = new();
		ISettingsProvider? prevOdooSettings = OdooDefaults.Instance.Settings;
		ISettingsProvider? prevHackSettings = HackDefaults.Instance.SettingsProvider;
		string prevTemp = PdmConstants.TemporaryPath;

		string tempDir = Path.Combine( Path.GetTempPath(), "wyrmpdm-host-test-" + Guid.NewGuid().ToString( "N" ) );
		Directory.CreateDirectory( tempDir );
		try
		{
			await using PdmAdapterHost host = new PdmAdapterHostBuilder()
				.WithPolicy( PdmExecutionPolicy.HeadlessSafeDefault )
				.WithSettingsProvider( settings )
				.WithTempRoot( tempDir )
				.WithReadClient( new FakeReadClient() )
				.Build();

			Assert.NotNull( host.Session );
			Assert.NotNull( host.OperationLock );
			Assert.NotNull( host.Reads );
			Assert.NotNull( host.Workflow );
			Assert.NotNull( host.Graph );
			Assert.NotNull( host.Events );
			Assert.NotNull( host.PolicyGate );
			Assert.NotNull( host.Catalog );
			Assert.NotNull( host.Jobs );

			Assert.Equal( PdmExecutionPolicy.HeadlessSafeDefault, host.Session.Policy );
			Assert.True( host.Catalog.TryGet( "pdm.dependency_graph", out _ ) );

			using( host.OperationLock.AcquireOrThrow( "test-op" ) )
			{
				Assert.True( host.OperationLock.IsLocked );
			}

			IReadOnlyList<PdmDomainEvent> lockEvents = host.Events.GetSince( 0, kind: PdmDomainEventKind.OperationLockChanged );
			Assert.True( lockEvents.Count >= 2 );
			Assert.True( lockEvents[ 0 ].IsLocked );
			Assert.False( lockEvents[ ^1 ].IsLocked );
		}
		finally
		{
			OdooDefaults.Instance.Settings = prevOdooSettings;
			HackDefaults.Instance.SettingsProvider = prevHackSettings;
			PdmConstants.TemporaryPath = prevTemp;
			if( Directory.Exists( tempDir ) )
				Directory.Delete( tempDir, recursive: true );
		}
	}

	[Fact]
	public void WithReadExtension_RejectsMutationExtensionDuringBuild()
	{
		PdmAdapterHostBuilder builder = new PdmAdapterHostBuilder()
			.WithReadClient( new FakeReadClient() )
			.WithReadExtension( new OperationDescriptor(
				"pdm.full.illegal_write",
				"bad",
				"Illegal Write",
				"Should be rejected",
				OperationKind.Mutation,
				PdmOperationCapabilities.None,
				[] ) );

		Assert.Throws<InvalidOperationException>( () => builder.Build() );
	}
}
