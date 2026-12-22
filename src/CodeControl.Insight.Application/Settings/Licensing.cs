namespace CodeControl.Insight.Application.Settings;

public enum LicenseEdition
{
    Starter,
    Professional,
    Business
}

/// <summary>Limites de uma edição. Nulo significa sem limite.</summary>
public sealed record LicenseLimits(
    int? MaxDevices = null,
    int? MaxDashboards = null,
    int? MaxRetentionDays = null,
    bool ExternalDatabase = true,
    bool Reports = true);

/// <summary>
/// Fronteira do licenciamento comercial. Os casos de uso consultam os limites aqui, então trocar a
/// implementação basta para ativar as edições, sem servidor obrigatório.
/// </summary>
public interface ILicenseService
{
    LicenseEdition Edition { get; }
    LicenseLimits Limits { get; }
}

public sealed class UnlimitedLicenseService : ILicenseService
{
    public LicenseEdition Edition => LicenseEdition.Business;
    public LicenseLimits Limits { get; } = new();
}
