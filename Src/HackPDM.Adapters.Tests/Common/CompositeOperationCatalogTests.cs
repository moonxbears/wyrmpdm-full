namespace HackPDM.Adapters.Tests.Common;

public sealed class CompositeOperationCatalogTests
{
	[Fact]
	public void Constructor_IncludesCoreOperations_AndDependencyGraphExtension()
	{
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );

		Assert.True( catalog.TryGet( "pdm.execute_checkout", out OperationDescriptor checkout ) );
		Assert.Equal( OperationKind.Mutation, checkout.Kind );

		Assert.True( catalog.TryGet( "pdm.dependency_graph", out OperationDescriptor graph ) );
		Assert.Equal( OperationKind.Query, graph.Kind );
		Assert.True( graph.Capabilities.HasFlag( PdmOperationCapabilities.ReadOnly ) );
		Assert.Equal( typeof( DependencyGraph ), graph.ResponseClrType );

		Assert.Equal( CoreOperationCatalog.Instance.GetAll().Count + 1, catalog.GetAll().Count );
		Assert.Single( catalog.GetReadExtensions() );
	}

	[Fact]
	public void RegisterReadExtension_AllowsValidReadOnlyQuery()
	{
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: false );
		OperationDescriptor customRead = new(
			"pdm.full.custom_stats",
			"analytics",
			"Custom Stats",
			"Read-only vault statistics.",
			OperationKind.Query,
			PdmOperationCapabilities.ReadOnly | PdmOperationCapabilities.Idempotent,
			[] );

		catalog.RegisterReadExtension( customRead );

		Assert.True( catalog.TryGet( "pdm.full.custom_stats", out OperationDescriptor resolved ) );
		Assert.Equal( customRead, resolved );
		Assert.Single( catalog.GetReadExtensions() );
	}

	[Theory]
	[InlineData( OperationKind.Mutation, PdmOperationCapabilities.ReadOnly )]
	[InlineData( OperationKind.Plan, PdmOperationCapabilities.ReadOnly )]
	[InlineData( OperationKind.Query, PdmOperationCapabilities.None )]
	[InlineData( OperationKind.Query, PdmOperationCapabilities.Idempotent )]
	[InlineData( OperationKind.Query, PdmOperationCapabilities.ReadOnly | PdmOperationCapabilities.Destructive )]
	[InlineData( OperationKind.Query, PdmOperationCapabilities.ReadOnly | PdmOperationCapabilities.RequiresWorkspaceLock )]
	public void RegisterReadExtension_RejectsNonReadOnlyOrMutationDescriptors(
		OperationKind kind,
		PdmOperationCapabilities capabilities )
	{
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: false );
		OperationDescriptor bad = new(
			"pdm.full.bad_extension",
			"bad",
			"Bad Extension",
			"Must be rejected.",
			kind,
			capabilities,
			[] );

		Assert.Throws<InvalidOperationException>( () => catalog.RegisterReadExtension( bad ) );
		Assert.False( catalog.TryGet( "pdm.full.bad_extension", out _ ) );
	}

	[Fact]
	public void RegisterReadExtension_RejectsDuplicateNames()
	{
		CompositeOperationCatalog catalog = new( CoreOperationCatalog.Instance, includeFullGraphExtensions: true );
		OperationDescriptor duplicate = new(
			"pdm.dependency_graph",
			"graph",
			"Dup",
			"Duplicate",
			OperationKind.Query,
			PdmOperationCapabilities.ReadOnly,
			[] );

		Assert.Throws<InvalidOperationException>( () => catalog.RegisterReadExtension( duplicate ) );
	}

	[Fact]
	public void ExtensibleCatalogDelegation_SupportsAddReplaceRemove_AndProtectsCoreOperations()
	{
		ExtensibleOperationCatalog backing = new( CoreOperationCatalog.Instance );
		CompositeOperationCatalog catalog = new( backing, includeFullGraphExtensions: false );

		OperationDescriptor original = new(
			"pdm.full.metrics",
			"analytics",
			"Metrics v1",
			"Read-only metrics.",
			OperationKind.Query,
			PdmOperationCapabilities.ReadOnly,
			[] );
		OperationDescriptor updated = original with { Title = "Metrics v2" };

		catalog.AddQuery( original );
		Assert.True( backing.TryGet( "pdm.full.metrics", out OperationDescriptor backed ) );
		Assert.Equal( "Metrics v1", backed.Title );
		Assert.Single( catalog.GetQueryExtensions() );

		catalog.ReplaceQuery( "pdm.full.metrics", updated );
		Assert.True( catalog.TryGet( "pdm.full.metrics", out OperationDescriptor replaced ) );
		Assert.Equal( "Metrics v2", replaced.Title );

		Assert.Throws<InvalidOperationException>( () => catalog.RemoveQuery( "pdm.execute_checkout" ) );
		Assert.True( catalog.RemoveQuery( "pdm.full.metrics" ) );
		Assert.False( backing.TryGet( "pdm.full.metrics", out _ ) );
		Assert.Empty( catalog.GetQueryExtensions() );
	}
}