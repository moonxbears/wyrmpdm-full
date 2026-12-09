using Grpc.Core;

using HackPDM.Adapters.Grpc.V1;
using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

namespace HackPDM.Adapters.Grpc;

public sealed class PdmGraphGrpcService( IDependencyGraphService graph ) : PdmGraphService.PdmGraphServiceBase
{
	private readonly IDependencyGraphService _graph = graph ?? throw new ArgumentNullException( nameof( graph ) );

	public override async Task<DependencyGraphReply> GetDependencyGraph(
		DependencyGraphRequest request,
		ServerCallContext context )
	{
		if( request.EntryIds.Count == 0 )
		{
			throw GrpcErrorMapper.ToRpcException( new PdmError(
				PdmErrorCode.InvalidInput,
				"At least one entry_id is required." ) );
		}

		GraphDirection direction = ProtoMappers.FromProto( request.Direction );
		PdmResult<DependencyGraph> result = await _graph.LoadAsync(
			[ .. request.EntryIds ],
			direction,
			context.CancellationToken ).ConfigureAwait( false );

		return ProtoMappers.ToProto( GrpcErrorMapper.UnwrapOrThrow( result ) );
	}
}
