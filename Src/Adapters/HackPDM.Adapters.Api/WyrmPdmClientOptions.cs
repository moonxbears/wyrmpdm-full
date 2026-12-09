using HackPDM.Core.Application;
using HackPDM.Core.Configuration;

namespace WyrmPDM.Sdk;

public sealed record WyrmPdmClientOptions
{
	public string? ProfileId { get; init; }
	public string? OdooUrl { get; init; }
	public string? Database { get; init; }
	public string? Username { get; init; }
	public string? Password { get; init; }
	public bool UseHttps { get; init; } = true;
	public bool VerifyClientVersion { get; init; } = true;
	public string? VaultRootPath { get; init; }
	public string? TempRootPath { get; init; }
	public string? SettingsFilePath { get; init; }
	public ISettingsProvider? SettingsProvider { get; init; }
	public PdmExecutionPolicy Policy { get; init; } = PdmExecutionPolicy.HeadlessSafeDefault;
	public string? CallerPrincipal { get; init; }
	public string TransportName { get; init; } = "sdk";
	public bool AutoSignIn { get; init; } = true;
}
