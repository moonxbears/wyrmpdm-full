using System.Collections.Frozen;

using HackPDM.Core.Contracts;
using HackPDM.Full.Graph;

namespace HackPDM.Adapters.Common;

/// <summary>
/// Composes Core's canonical <see cref="IOperationCatalog"/> with Full-only read projections,
/// mechanically rejecting any extension that is not a strict read-only query.
/// </summary>
public sealed class CompositeOperationCatalog : IOperationCatalog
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

	private readonly Lock _gate = new();
	private readonly IOperationCatalog _coreCatalog;
	private readonly List<OperationDescriptor> _readExtensions = [];
	private IReadOnlyList<OperationDescriptor> _all;
	private FrozenDictionary<string, OperationDescriptor> _byName;

	public CompositeOperationCatalog( IOperationCatalog? coreCatalog = null, bool includeFullGraphExtensions = true )
	{
		_coreCatalog = coreCatalog ?? CoreOperationCatalog.Instance;
		_all = _coreCatalog.GetAll().ToArray();
		_byName = _all.ToFrozenDictionary( static d => d.Name, StringComparer.OrdinalIgnoreCase );

		if( includeFullGraphExtensions )
			RegisterReadExtension( DependencyGraphDescriptor );
	}

	public IReadOnlyList<OperationDescriptor> GetAll()
	{
		lock( _gate )
			return _all;
	}

	public IReadOnlyList<OperationDescriptor> GetReadExtensions()
	{
		lock( _gate )
			return _readExtensions.ToArray();
	}

	public IReadOnlySet<string> GetMutationNames()
	{
		lock( _gate )
		{
			return _all
				.Where( static d => d.Kind == OperationKind.Mutation )
				.Select( static d => d.Name )
				.ToFrozenSet( StringComparer.OrdinalIgnoreCase );
		}
	}

	public bool TryGet( string name, out OperationDescriptor descriptor )
	{
		ArgumentException.ThrowIfNullOrWhiteSpace( name );
		FrozenDictionary<string, OperationDescriptor> map;
		lock( _gate )
			map = _byName;
		return map.TryGetValue( name, out descriptor! );
	}

	public void RegisterReadExtension( OperationDescriptor descriptor )
	{
		ArgumentNullException.ThrowIfNull( descriptor );
		if( string.IsNullOrWhiteSpace( descriptor.Name ) )
			throw new ArgumentException( "Operation descriptor name cannot be empty.", nameof( descriptor ) );

		if( descriptor.Kind != OperationKind.Query )
		{
			throw new InvalidOperationException(
				$"Server-mutation parity violation: Full extension '{descriptor.Name}' has Kind='{descriptor.Kind}', "
				+ "but only OperationKind.Query extensions are permitted." );
		}

		if( !descriptor.Capabilities.HasFlag( PdmOperationCapabilities.ReadOnly ) )
		{
			throw new InvalidOperationException(
				$"Server-mutation parity violation: Full extension '{descriptor.Name}' must declare PdmOperationCapabilities.ReadOnly." );
		}

		if( descriptor.Capabilities.HasFlag( PdmOperationCapabilities.Destructive )
			|| descriptor.Capabilities.HasFlag( PdmOperationCapabilities.RequiresWorkspaceLock ) )
		{
			throw new InvalidOperationException(
				$"Server-mutation parity violation: Full read extension '{descriptor.Name}' cannot declare Destructive or RequiresWorkspaceLock." );
		}

		lock( _gate )
		{
			if( _byName.ContainsKey( descriptor.Name ) )
				throw new InvalidOperationException( $"Operation '{descriptor.Name}' is already registered in the catalog." );

			_readExtensions.Add( descriptor );
			OperationDescriptor[] combined = [ .. _coreCatalog.GetAll(), .. _readExtensions ];
			_all = combined;
			_byName = combined.ToFrozenDictionary( static d => d.Name, StringComparer.OrdinalIgnoreCase );
		}
	}
}
