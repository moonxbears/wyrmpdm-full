using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

using HotChocolate;
using HotChocolate.Types;

namespace HackPDM.Adapters.GraphQl;

public sealed class Subscription
{
	public IAsyncEnumerable<PdmProgressEvent> SubscribeOperationProgress(
		string operationId,
		[Service] OperationJobRegistry jobs,
		CancellationToken ct )
		=> jobs.StreamProgressAsync( operationId, afterIndex: null, ct );

	[Subscribe( With = nameof( SubscribeOperationProgress ) )]
	public PdmProgressEvent OperationProgress(
		string operationId,
		[EventMessage] PdmProgressEvent progress )
		=> progress;

	public IAsyncEnumerable<PdmDomainEvent> SubscribeVaultEvents(
		IReadOnlyList<PdmDomainEventKind>? kinds,
		[Service] IPdmEventStream events,
		CancellationToken ct )
	{
		IReadOnlySet<PdmDomainEventKind>? kindSet = kinds is { Count: > 0 }
			? kinds.ToHashSet()
			: null;
		return events.SubscribeAsync( new PdmEventFilter( Kinds: kindSet ), ct );
	}

	[Subscribe( With = nameof( SubscribeVaultEvents ) )]
	public PdmDomainEvent VaultEvents(
		IReadOnlyList<PdmDomainEventKind>? kinds,
		[EventMessage] PdmDomainEvent vaultEvent )
		=> vaultEvent;
}
