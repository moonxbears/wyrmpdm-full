using HackPDM.Adapters.Common;
using HackPDM.Core.Application;
using HackPDM.Core.Contracts;
using HackPDM.Core.Services;
using HackPDM.Full.Graph;

namespace WyrmPDM.Sdk;

/// <summary>Factory entry point for the in-process WyrmPDM .NET SDK (<see cref="IWyrmPdmClient"/>).</summary>
public static class WyrmPdmClient
{
	public static async Task<PdmResult<IWyrmPdmClient>> ConnectAsync(
		WyrmPdmClientOptions options,
		IProgress<PdmProgressEvent>? progress = null,
		CancellationToken ct = default )
	{
		ArgumentNullException.ThrowIfNull( options );
		ct.ThrowIfCancellationRequested();

		if( options.AutoSignIn
			&& string.IsNullOrWhiteSpace( options.OdooUrl )
			&& string.IsNullOrWhiteSpace( options.ProfileId ) )
		{
			return PdmResult<IWyrmPdmClient>.Failure(
				PdmErrorCode.InvalidInput,
				"OdooUrl or ProfileId must be specified when AutoSignIn is enabled." );
		}

		if( !string.IsNullOrWhiteSpace( options.ProfileId ) && File.Exists( options.ProfileId ) )
		{
			try
			{
				SavedProfileData? profile = await ProfileStore.ReadAsync( options.ProfileId ).ConfigureAwait( false );
				if( profile is not null )
					await ProfileStore.ApplyAsync( profile ).ConfigureAwait( false );
			}
			catch( OperationCanceledException ) when( ct.IsCancellationRequested )
			{
				return PdmResult<IWyrmPdmClient>.Failure( PdmErrorCode.Cancelled, "Profile load cancelled." );
			}
			catch( Exception ex )
			{
				return PdmResult<IWyrmPdmClient>.Failure( PdmErrorCode.IoError, $"Failed to load profile '{options.ProfileId}': {ex.Message}" );
			}
		}

		PdmAdapterHostBuilder builder = new PdmAdapterHostBuilder()
			.WithPolicy( options.Policy );

		if( options.SettingsProvider is not null )
			builder.WithSettingsProvider( options.SettingsProvider );
		else if( !string.IsNullOrWhiteSpace( options.SettingsFilePath ) )
			builder.WithSettingsFile( options.SettingsFilePath );

		if( !string.IsNullOrWhiteSpace( options.VaultRootPath ) )
			builder.WithVaultRoot( options.VaultRootPath );

		if( !string.IsNullOrWhiteSpace( options.TempRootPath ) )
			builder.WithTempRoot( options.TempRootPath );

		if( !string.IsNullOrWhiteSpace( options.OdooUrl ) )
		{
			builder.WithEndpoint(
				options.OdooUrl,
				options.Database,
				options.Username,
				options.Password,
				options.UseHttps );
		}

		PdmAdapterHost host = builder.Build();
		try
		{
			if( options.AutoSignIn )
			{
				if( options.Policy.DeniedOperations?.Contains( "pdm.sign_in" ) ?? false )
				{
					await host.DisposeAsync().ConfigureAwait( false );
					return PdmResult<IWyrmPdmClient>.Failure(
						PdmErrorCode.PolicyDenied,
						"Operation 'pdm.sign_in' is denied by execution policy." );
				}

				SignInCommand cmd = new(
					ProfileId: options.ProfileId,
					OdooUrl: options.OdooUrl,
					Database: options.Database,
					Username: options.Username,
					Password: options.Password,
					UseHttps: options.UseHttps,
					VerifyClientVersion: options.VerifyClientVersion );

				PdmResult<SessionStatusDto> signIn = await host.Workflow.SignInAsync( cmd, progress, ct ).ConfigureAwait( false );
				if( !signIn.IsSuccess )
				{
					await host.DisposeAsync().ConfigureAwait( false );
					return PdmResult<IWyrmPdmClient>.Failure( signIn.Error! );
				}
			}

			return PdmResult<IWyrmPdmClient>.Success( FromHost( host, options.CallerPrincipal, options.TransportName ) );
		}
		catch
		{
			await host.DisposeAsync().ConfigureAwait( false );
			throw;
		}
	}

	public static IWyrmPdmClient FromHost(
		PdmAdapterHost host,
		string? callerPrincipal = null,
		string transportName = "sdk",
		PdmExecutionPolicy? narrowedPolicy = null )
	{
		ArgumentNullException.ThrowIfNull( host );
		PdmCallContext callContext = AdapterCallContextFactory.Create(
			transportName,
			callerPrincipal ?? Environment.UserName,
			narrowedPolicy );
		PolicyGuardedWorkflowService workflows = new(
			host.Workflow,
			host.Session,
			host.PolicyGate,
			host.Catalog,
			callContext );
		return new WyrmPdmClientInstance( host, workflows );
	}

	private sealed class WyrmPdmClientInstance(
		PdmAdapterHost host,
		IWyrmWorkflowClient workflows ) : IWyrmPdmClient
	{
		public IPdmSessionContext Session => host.Session;
		public IPdmReadClient Vault => host.Reads;
		public IWyrmWorkflowClient Workflows => workflows;
		public IDependencyGraphService Graph => host.Graph;
		public IPdmEventStream Events => host.Events;
		public IOperationCatalog Catalog => host.Catalog;

		public ValueTask DisposeAsync() => host.DisposeAsync();
	}
}
