using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

namespace HackPDM.Adapters.Common;

/// <summary>
/// Composes Core's canonical <see cref="IExtensibleOperationCatalog"/> with Full-only read projections,
/// delegating storage and strict read-only query validation directly to <c>HackPDM.Core</c>.
/// </summary>
public sealed class CompositeOperationCatalog : IExtensibleOperationCatalog
{
	public static OperationDescriptor DependencyGraphDescriptor { get; } = new(
		Name: "pdm.dependency_graph",
		Category: "graph",
		Title: "Get Dependency Graph",
		Description: "Loads the recursive parent/child dependency graph for one or more entries via the read-only gateway.",
		Kind: OperationKind.Query,
		Capabilities: PdmOperationCapabilities.ReadOnly
			| PdmOperationCapabilities.Idempotent
			| PdmOperationCapabilities.RequiresAuth
			| PdmOperationCapabilities.OpenWorld,
		Parameters:
		[
			new( "entryIds", "integer[]", "Root hp.entry IDs", Required: true ),
			new( "direction", "string", "Traversal direction", Required: false, DefaultJson: "\"Both\"",
				AllowedValues: [ "Children", "Parents", "Both" ] ),
		],
		RequestClrType: null,
		ResponseClrType: typeof( DependencyGraph ) );

	private readonly IExtensibleOperationCatalog _inner;

	public CompositeOperationCatalog( IOperationCatalog? coreCatalog = null, bool includeFullGraphExtensions = true )
		: this( CreateBackingCatalog( coreCatalog ), includeFullGraphExtensions )
	{
	}

	public CompositeOperationCatalog( IExtensibleOperationCatalog innerCatalog, bool includeFullGraphExtensions = true )
	{
		ArgumentNullException.ThrowIfNull( innerCatalog );
		this._inner = innerCatalog;

		if( includeFullGraphExtensions && !this._inner.TryGet( DependencyGraphDescriptor.Name, out _ ) ) {
			this._inner.AddQuery( DependencyGraphDescriptor );
		}
	}

	public IReadOnlyList<OperationDescriptor> GetAll()
	{
		return this._inner.GetAll();
	}

	public bool TryGet( string name, out OperationDescriptor descriptor )
	{
		return this._inner.TryGet( name, out descriptor );
	}

	public IReadOnlyList<OperationDescriptor> GetQueryExtensions()
	{
		return this._inner.GetQueryExtensions();
	}

	public IReadOnlyList<OperationDescriptor> GetReadExtensions()
	{
		return this._inner.GetQueryExtensions();
	}

	public IReadOnlySet<string> GetMutationNames()
	{
		return this._inner.GetMutationNames();
	}

	public void AddQuery( OperationDescriptor descriptor )
	{
		this._inner.AddQuery( descriptor );
	}

	public void RegisterReadExtension( OperationDescriptor descriptor )
	{
		this._inner.AddQuery( descriptor );
	}

	public void ReplaceQuery( string operationName, OperationDescriptor replacement )
	{
		this._inner.ReplaceQuery( operationName, replacement );
	}

	public bool RemoveQuery( string operationName )
	{
		return this._inner.RemoveQuery( operationName );
	}

	private static IExtensibleOperationCatalog CreateBackingCatalog( IOperationCatalog? coreCatalog )
	{
		return coreCatalog is IExtensibleOperationCatalog extensible
			? extensible
			: new ExtensibleOperationCatalog( coreCatalog ?? CoreOperationCatalog.Instance );
	}
}