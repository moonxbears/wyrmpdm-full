namespace HackPDM.Adapters.Tests.Common;

public sealed class OperationJobRegistryTests
{
	[Fact]
	public async Task Start_TracksCompletion_TypedSnapshot_AndProgressStream()
	{
		using OperationJobRegistry registry = new();
		PdmCallContext call = AdapterCallContextFactory.Create( "rest", "alice" );

		OperationJobHandle<int> handle = registry.Start(
			"pdm.execute_checkout",
			call,
			async ( progress, _, ct ) =>
			{
				progress.Report( new PdmProgressEvent( "", "pdm.execute_checkout", PdmProgressKind.ItemProcessed, Processed: 1, Total: 2, Message: "step 1" ) );
				await Task.Delay( 20, ct );
				progress.Report( new PdmProgressEvent( "", "pdm.execute_checkout", PdmProgressKind.ItemProcessed, Processed: 2, Total: 2, Message: "step 2" ) );
				return PdmResult<int>.Success( 42 );
			} );

		List<PdmProgressEvent> streamed = [];
		await foreach( PdmProgressEvent ev in registry.StreamProgressAsync( handle.OperationId ) )
			streamed.Add( ev );

		PdmResult<int> result = await handle.Completion;
		Assert.True( result.IsSuccess );
		Assert.Equal( 42, result.Value );

		Assert.True( registry.TryGet( handle.OperationId, out OperationJobSnapshot<int> snap ) );
		Assert.Equal( OperationJobStatus.Completed, snap.Status );
		Assert.Equal( 42, snap.Outcome );
		Assert.Equal( "rest", snap.Transport );
		Assert.Equal( "alice", snap.CallerPrincipal );

		Assert.Contains( streamed, static e => e.Kind == PdmProgressKind.Started );
		Assert.Contains( streamed, static e => e.Kind == PdmProgressKind.Completed );
	}

	[Fact]
	public async Task PauseResume_AndCancel_ControlRunningJob()
	{
		using OperationJobRegistry registry = new();
		PdmCallContext call = AdapterCallContextFactory.Create( "grpc", "bob" );
		TaskCompletionSource enteredGate = new( TaskCreationOptions.RunContinuationsAsynchronously );

		OperationJobHandle<string> handle = registry.Start<string>(
			"pdm.execute_commit",
			call,
			async ( _, pause, ct ) =>
			{
				enteredGate.TrySetResult();
				while( true )
				{
					await pause.WaitIfPausedAsync( ct );
					await Task.Delay( 25, ct );
				}
			} );

		await enteredGate.Task.WaitAsync( TimeSpan.FromSeconds( 5 ) );
		Assert.True( registry.Pause( handle.OperationId ) );
		Assert.Equal( OperationPauseState.Paused, handle.PauseController.State );
		Assert.True( registry.TryGet( handle.OperationId, out OperationJobSnapshot pausedSnap ) );
		Assert.Equal( OperationJobStatus.Paused, pausedSnap.Status );

		Assert.True( registry.Resume( handle.OperationId ) );
		Assert.Equal( OperationPauseState.Running, handle.PauseController.State );

		Assert.True( registry.Cancel( handle.OperationId ) );
		PdmResult<string> outcome = await handle.Completion;
		Assert.False( outcome.IsSuccess );
		Assert.Equal( PdmErrorCode.Cancelled, outcome.Error!.Code );

		Assert.True( registry.TryGet( handle.OperationId, out OperationJobSnapshot finalSnap ) );
		Assert.Equal( OperationJobStatus.Cancelled, finalSnap.Status );
	}

	[Fact]
	public async Task Start_DeliversAllProgressEventsSynchronouslyBeforeCompleted_WithoutDroppingOrReordering()
	{
		using OperationJobRegistry registry = new();
		PdmCallContext call = AdapterCallContextFactory.Create( "rest", "alice" );

		for( int iteration = 0; iteration < 25; iteration++ )
		{
			TaskCompletionSource readyToEmit = new( TaskCreationOptions.RunContinuationsAsynchronously );
			OperationJobHandle<int> handle = registry.Start(
				"pdm.execute_checkout",
				call,
				async ( progress, _, _ ) =>
				{
					await readyToEmit.Task.ConfigureAwait( false );
					for( int i = 1; i <= 10; i++ )
					{
						progress.Report( new PdmProgressEvent(
							"",
							"pdm.execute_checkout",
							PdmProgressKind.ItemProcessed,
							Processed: i,
							Total: 10,
							Message: $"item-{i}" ) );
					}
					return PdmResult<int>.Success( 10 );
				} );

			List<PdmProgressEvent> received = [];
			using CancellationTokenSource cts = new( TimeSpan.FromSeconds( 5 ) );
			Task streamTask = Task.Run( async () =>
			{
				await foreach( PdmProgressEvent ev in registry.StreamProgressAsync( handle.OperationId, ct: cts.Token ) )
					received.Add( ev );
			}, cts.Token );

			// Allow stream subscription to attach before emitting rapid bursts right before return
			await Task.Delay( 5, cts.Token );
			readyToEmit.TrySetResult();

			await handle.Completion.WaitAsync( cts.Token );
			await streamTask;

			Assert.Equal( 12, received.Count );
			Assert.Equal( PdmProgressKind.Started, received[ 0 ].Kind );
			for( int i = 1; i <= 10; i++ )
			{
				Assert.Equal( PdmProgressKind.ItemProcessed, received[ i ].Kind );
				Assert.Equal( i, received[ i ].Processed );
			}
			Assert.Equal( PdmProgressKind.Completed, received[ 11 ].Kind );
		}
	}
}
