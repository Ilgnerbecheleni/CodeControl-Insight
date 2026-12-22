using System.Security.Cryptography;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Application.Settings;

/// <summary>Casos de uso do módulo Configurações: permissão, validação, proteção de senhas e auditoria.</summary>
public sealed class ConfigurationService(ISettingsStore store, ISecretProtector secrets, ILicenseService license, ISession session, IAuditLog audit)
{
    public T Get<T>() where T : class, new() => store.Get<T>();

    /// <summary>Prepara o primeiro uso: identidade da instalação e senha aleatória do broker, exclusiva deste computador.</summary>
    public async Task EnsureDefaultsAsync(CancellationToken ct = default)
    {
        if (store.Get<InstallationSettings>().InstallationId.Length == 0)
            await store.SaveAsync(new InstallationSettings { InstallationId = Guid.CreateVersion7().ToString("N") }, ct);
        var broker = store.Get<InternalBrokerSettings>();
        if (broker.PasswordProtected.Length == 0)
            await store.SaveAsync(broker with { PasswordProtected = secrets.Protect(GeneratePassword()) }, ct);
    }

    /// <summary>Senha legível: sem caracteres ambíguos, porque será digitada na página da placa.</summary>
    public static string GeneratePassword() => RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 14);

    public string Reveal(string protectedText)
    {
        session.Require(Permission.Configure);
        return secrets.Unprotect(protectedText) ?? "";
    }

    public async Task SaveBrokerAsync(InternalBrokerSettings value, string password, string certificatePassword, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        Validate(ValidateBroker(value, password));
        await store.SaveAsync(value with
        {
            UserName = value.UserName.Trim(),
            PasswordProtected = secrets.Protect(password),
            CertificatePasswordProtected = certificatePassword.Length == 0 ? "" : secrets.Protect(certificatePassword)
        }, ct);
        await audit.WriteAsync("Broker interno configurado", value.Enabled ? $"Porta {value.Port}" : "Desativado", ct);
    }

    public static IEnumerable<FieldError> ValidateBroker(InternalBrokerSettings value, string password)
    {
        if (value.Port is < 1 or > 65535) yield return new(nameof(value.Port), "A porta deve ficar entre 1 e 65535.");
        if (string.IsNullOrWhiteSpace(value.UserName)) yield return new(nameof(value.UserName), "Informe o usuário das placas.");
        if (password.Length < 8) yield return new("Password", "Use pelo menos 8 caracteres na senha das placas.");
        if (value.UseTls && !File.Exists(value.CertificatePath)) yield return new(nameof(value.CertificatePath), "Selecione o arquivo de certificado (.pfx).");
    }

    public async Task SaveConnectionAsync(ExternalConnection value, string password, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        value = Normalize(value);
        Validate(ValidateConnection(value));
        value = value with { PasswordProtected = password.Length == 0 ? "" : secrets.Protect(password) };
        var list = store.Get<ExternalConnectionsSettings>().Connections.ToList();
        var index = list.FindIndex(c => c.Id == value.Id);
        if (index >= 0) list[index] = value;
        else list.Add(value);
        await store.SaveAsync(new ExternalConnectionsSettings { Connections = list }, ct);
        await audit.WriteAsync("Conexão MQTT configurada", $"{value.Name} · {value.Host}:{value.Port}", ct);
    }

    public async Task DeleteConnectionAsync(ExternalConnection value, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        var list = store.Get<ExternalConnectionsSettings>().Connections.Where(c => c.Id != value.Id).ToList();
        await store.SaveAsync(new ExternalConnectionsSettings { Connections = list }, ct);
        await audit.WriteAsync("Conexão MQTT excluída", value.Name, ct);
    }

    public static ExternalConnection Normalize(ExternalConnection value) => value with
    {
        Name = value.Name.Trim(),
        Host = value.Host.Trim(),
        UserName = value.UserName.Trim(),
        ClientId = value.ClientId.Trim(),
        BaseTopic = value.BaseTopic.Trim().Trim('/')
    };

    public static IEnumerable<FieldError> ValidateConnection(ExternalConnection value)
    {
        if (value.Name.Length is 0 or > 60) yield return new(nameof(value.Name), "Informe um nome de até 60 caracteres.");
        if (Uri.CheckHostName(value.Host) == UriHostNameType.Unknown) yield return new(nameof(value.Host), "Informe um host ou endereço IP válido, sem http:// ou mqtt://.");
        if (value.Port is < 1 or > 65535) yield return new(nameof(value.Port), "A porta deve ficar entre 1 e 65535.");
        if (value.KeepAliveSeconds is < 5 or > 3600) yield return new(nameof(value.KeepAliveSeconds), "Use de 5 a 3.600 segundos.");
        if (value.Qos is < 0 or > 2) yield return new(nameof(value.Qos), "O QoS deve ser 0, 1 ou 2.");
        if (value.BaseTopic.Length == 0 || value.BaseTopic.IndexOfAny(['#', '+']) >= 0) yield return new(nameof(value.BaseTopic), "Informe um tópico base sem # ou +.");
    }

    public async Task SaveAcquisitionAsync(AcquisitionSettings value, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        var errors = value.Schedule.Validate().ToList();
        if (value.OfflineTimeoutSeconds is < 5 or > 3600) errors.Add(new(nameof(value.OfflineTimeoutSeconds), "Use de 5 a 3.600 segundos."));
        Validate(errors);
        await store.SaveAsync(value, ct);
        await audit.WriteAsync("Aquisição configurada", $"Offline após {value.OfflineTimeoutSeconds} s, {value.Shifts.Count} turnos", ct);
    }

    public async Task SaveExternalDatabaseAsync(ExternalDatabaseSettings value, string password, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        if (value.Destination != HistoryDestination.LocalOnly)
        {
            if (!license.Limits.ExternalDatabase) throw new DomainException("Banco externo não faz parte da sua licença.");
            Validate(ValidateExternalDatabase(value));
        }
        await store.SaveAsync(value with { PasswordProtected = password.Length == 0 ? "" : secrets.Protect(password) }, ct);
        await audit.WriteAsync("Banco externo configurado", $"{value.Destination} · {value.Kind} · {value.Server}", ct);
    }

    public static IEnumerable<FieldError> ValidateExternalDatabase(ExternalDatabaseSettings value)
    {
        if (string.IsNullOrWhiteSpace(value.Server)) yield return new(nameof(value.Server), "Informe o servidor.");
        if (value.Port is < 1 or > 65535) yield return new(nameof(value.Port), "A porta deve ficar entre 1 e 65535.");
        if (string.IsNullOrWhiteSpace(value.Database)) yield return new(nameof(value.Database), "Informe o nome do banco.");
        if (string.IsNullOrWhiteSpace(value.UserName)) yield return new(nameof(value.UserName), "Informe o usuário.");
        if (value.TimeoutSeconds is < 1 or > 120) yield return new(nameof(value.TimeoutSeconds), "Use de 1 a 120 segundos.");
    }

    public async Task SaveRetentionAsync(RetentionSettings value, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        var errors = new List<FieldError>();
        var maxDays = license.Limits.MaxRetentionDays ?? 3650;
        if (value.RetentionDays < 1 || value.RetentionDays > maxDays) errors.Add(new(nameof(value.RetentionDays), $"Use de 1 a {maxDays:N0} dias."));
        if (value.MaxRecords is < 1000) errors.Add(new(nameof(value.MaxRecords), "Use pelo menos 1.000 registros ou deixe em branco."));
        if (value.MaxDatabaseMegabytes is < 50) errors.Add(new(nameof(value.MaxDatabaseMegabytes), "Use pelo menos 50 MB ou deixe em branco."));
        Validate(errors);
        await store.SaveAsync(value, ct);
        await audit.WriteAsync("Retenção configurada", $"{value.RetentionDays} dias", ct);
    }

    public async Task SaveBackupAsync(BackupSettings value, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        if (value.KeepCopies is < 1 or > 365) Validate([new(nameof(value.KeepCopies), "Mantenha de 1 a 365 cópias.")]);
        await store.SaveAsync(value, ct);
        await audit.WriteAsync("Backup configurado", value.Automatic ? $"Automático, {value.KeepCopies} cópias" : "Manual", ct);
    }

    /// <summary>A aparência é preferência de uso e não exige perfil de administrador.</summary>
    public Task SaveAppearanceAsync(AppearanceSettings value, CancellationToken ct = default) => store.SaveAsync(value, ct);

    private static void Validate(IEnumerable<FieldError> errors)
    {
        var list = errors.ToList();
        if (list.Count > 0) throw new ValidationException(list);
    }
}
