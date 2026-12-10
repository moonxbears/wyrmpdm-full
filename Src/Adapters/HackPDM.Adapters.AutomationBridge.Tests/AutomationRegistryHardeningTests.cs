using HackPDM.Adapters.AutomationBridge.Tests.TestHelpers;

namespace HackPDM.Adapters.AutomationBridge.Tests;

public class AutomationRegistryHardeningTests
{
	[Fact]
	public async Task Registry_ConcurrentRegisterListAndInvoke_IsThreadSafe()
	{
		AutomationRegistry registry = new();
		await Task.WhenAll( Enumerable.Range( 0, 32 ).Select( i => Task.Run( async () => {
			string name = $"concurrent.cmd_{i}";
			registry.Register( name, name, "Concurrent test", null, AutomationHints.ReadOnly, ( _, _ ) => i );
			IReadOnlyList<AutomationCommandInfo> listed = registry.List( category: "concurrent" );
			Assert.NotEmpty( listed );
			JsonNode value = await registry.InvokeOkAsync( name );
			Assert.Equal( ( long )i, value.GetValue<long>() );
		} ) ) );

		Assert.Equal( 32, registry.List( category: "concurrent" ).Count );
	}

	[Theory]
	[InlineData( "entries.upload_preview", """{"version_id":1,"base64":"AAAA"}""" )]
	[InlineData( "pdm.delete", """{"entry_ids":[1]}""" )]
	[InlineData( "pdm.permanent_delete", """{"entry_ids":[1]}""" )]
	[InlineData( "pdm.download_versions", """{"version_ids":[1]}""" )]
	[InlineData( "settings.set", """{"key":"k","value":"v"}""" )]
	public async Task Policy_AllowDestructiveFalse_RefusesDestructiveCommands( string command, string argsJson )
	{
		AutomationRegistry registry = AutomationTestKit.CreatePdmRegistry( allowDestructive: false );
		Assert.True( registry.TryGet( command, out IAutomationCommand cmd ) );
		Assert.True( cmd.Info.IsDestructive );
		await registry.InvokeErrorAsync( command, argsJson, AutomationErrorCodes.Disabled );
	}

	[Fact]
	public void PdmRegistry_DoesNotRegisterRetiredRawOdooCommands()
	{
		AutomationRegistry registry = AutomationTestKit.CreatePdmRegistry();
		foreach( string retired in ( string[] )[ "odoo.models", "odoo.create", "odoo.write", "odoo.unlink", "odoo.execute", "odoo.call" ] )
			Assert.False( registry.TryGet( retired, out _ ), $"Retired raw Odoo command '{retired}' must not be registered." );
	}

	[Fact]
	public async Task Policy_Denied_MatchesCaseInsensitivelyWithDefaultHashSet()
	{
		AutomationRegistry registry = new()
		{
			Policy = new AutomationPolicy { Denied = new HashSet<string> { "automation.describe", "events.*" } },
		};

		foreach( string denied in new[] { "AUTOMATION.DESCRIBE", "EVENTS.POLL" } )
			await registry.InvokeErrorAsync( denied, "{}", AutomationErrorCodes.Disabled );
		await registry.InvokeOkAsync( "automation.list" );
	}

	[Fact]
	public async Task InvokeAsync_InternalOperationCanceledException_MapsToCancelled()
	{
		AutomationRegistry registry = new();
		registry.Register( "test.internal_cancel_task", "Internal Cancel Task", "Returns canceled task",
			null, AutomationHints.ReadOnly, ( _, _, _ ) => Task.FromCanceled<object?>( TestKit.Canceled ) );
		registry.Register( "test.internal_cancel_throw", "Internal Cancel Throw", "Throws OperationCanceledException",
			null, AutomationHints.ReadOnly,
			( _, _, _ ) => Task.FromException<object?>( new OperationCanceledException( "internal abort" ) ) );

		await registry.InvokeErrorAsync( "test.internal_cancel_task", "{}", AutomationErrorCodes.Cancelled );
		AutomationResult r2 = await registry.InvokeErrorAsync(
			"test.internal_cancel_throw", "{}", AutomationErrorCodes.Cancelled );
		Assert.Equal( "internal abort", r2.ErrorMessage );
	}

	[Fact]
	public async Task Policy_AllowDestructiveFalse_RefusesSettingsSet_WithoutMutatingSettings()
	{
		InMemorySettingsProvider settings = new();
		settings.Set( "k", "before" );
		AutomationRegistry registry = AutomationTestKit.CreatePdmRegistry(
			new PdmAutomationServices
			{
				Workflow = static () => new FakeWorkflowService().Service,
				Reads = new FakeReadClient().Service,
				Session = new DefaultPdmSessionContext(),
				Settings = settings,
			},
			allowDestructive: false );

		Assert.True( registry.TryGet( "settings.set", out IAutomationCommand cmd ) );
		Assert.True( cmd.Info.IsDestructive );
		await registry.InvokeErrorAsync( "settings.set", """{"key":"k","value":"after"}""", AutomationErrorCodes.Disabled );
		Assert.Equal( "before", settings.Get<string>( "k" ) );
	}

	[Fact]
	public async Task Policy_AllowDestructiveFalse_UndoCheckout_BlocksRevertLocalChanges_WithoutInvokingWorkflow()
	{
		FakeWorkflowService workflow = new();
		int workflowCalls = 0;
		AutomationRegistry registry = AutomationTestKit.CreatePdmRegistry(
			new PdmAutomationServices
			{
				Workflow = () =>
				{
					Interlocked.Increment( ref workflowCalls );
					return workflow.Service;
				},
				Reads = new FakeReadClient().Service,
				Session = new DefaultPdmSessionContext(),
			},
			allowDestructive: false );

		await registry.InvokeErrorAsync(
			"pdm.undo_checkout",
			"""{"entry_ids":[1],"revert_local_changes":true}""",
			AutomationErrorCodes.Disabled );
		Assert.Equal( 0, workflowCalls );
		Assert.Empty( workflow.InvokedMethods );

		await registry.InvokeOkAsync( "pdm.undo_checkout", """{"entry_ids":[1],"revert_local_changes":false}""" );
		await registry.InvokeOkAsync( "pdm.undo_checkout", """{"entry_ids":[1]}""" );
		Assert.Equal( 2, workflow.InvokedMethods.Count( static m => m == nameof( IPdmWorkflowService.ExecuteUnCheckoutAsync ) ) );
	}
}