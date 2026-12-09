using HackPDM.Core.Application;
using HackPDM.Core.Contracts;

namespace HackPDM.Full.Graph;

/// <summary>
/// Full-edition read-only service for loading dependency graphs via <see cref="IPdmReadClient.ReadOnlyGateway"/>.
/// </summary>
public interface IDependencyGraphService
{
	Task<PdmResult<DependencyGraph>> LoadAsync(
		IReadOnlyList<int> entryIds,
		GraphDirection direction,
		CancellationToken ct = default );
}

/// <summary>
/// Default <see cref="IDependencyGraphService"/> backed exclusively by <see cref="IOdooReadOnlyGateway"/>.
/// </summary>
public sealed class DependencyGraphService : IDependencyGraphService
{
	private readonly IOdooReadOnlyGateway _gateway;

	public DependencyGraphService( IPdmReadClient readClient )
	{
		ArgumentNullException.ThrowIfNull( readClient );
		_gateway = readClient.ReadOnlyGateway ?? throw new ArgumentException( "ReadOnlyGateway cannot be null.", nameof( readClient ) );
	}

	public DependencyGraphService( IOdooReadOnlyGateway gateway )
	{
		ArgumentNullException.ThrowIfNull( gateway );
		_gateway = gateway;
	}

	public Task<PdmResult<DependencyGraph>> LoadAsync(
		IReadOnlyList<int> entryIds,
		GraphDirection direction,
		CancellationToken ct = default )
		=> DependencyGraphLoader.LoadAsync( _gateway, entryIds, direction, ct );
}
