using System.Collections.Frozen;

using Grpc.Core;

using HackPDM.Adapters.Grpc.V1;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

namespace HackPDM.Adapters.Grpc;

public sealed class PdmEventGrpcService( IPdmEventStream events ) : PdmEventService.PdmEventServiceBase
{
	private readonly IPdmEventStream _events = events ?? throw new ArgumentNullException( nameof( events ) );

	public override async Task SubscribeEvents(
		EventFilter request,
		IServerStreamWriter<DomainEvent> responseStream,
		ServerCallContext context )
	{
		HashSet<PdmDomainEventKind>? kinds = null;
		if( request.Kinds.Count > 0 )
		{
			kinds = [];
			foreach( string rawKind in request.Kinds )
			{
				if( !Enum.TryParse<PdmDomainEventKind>( rawKind, ignoreCase: true, out PdmDomainEventKind parsed ) )
				{
					throw GrpcErrorMapper.ToRpcException( new PdmError(
						PdmErrorCode.InvalidInput,
						$"Unknown PdmDomainEventKind '{rawKind}'." ) );
				}
				kinds.Add( parsed );
			}
		}

		PdmEventFilter filter = new(
			Kinds: kinds is { Count: > 0 } ? kinds.ToFrozenSet() : null,
			AfterSequence: request.HasAfterSequence ? request.AfterSequence : null );

		try
		{
			await foreach( PdmDomainEvent ev in _events.SubscribeAsync( filter, context.CancellationToken ).ConfigureAwait( false ) )
			{
				await responseStream.WriteAsync( ProtoMappers.ToProto( ev ), context.CancellationToken ).ConfigureAwait( false );
			}
		}
		catch( OperationCanceledException ) when( context.CancellationToken.IsCancellationRequested )
		{
		}
	}
}
