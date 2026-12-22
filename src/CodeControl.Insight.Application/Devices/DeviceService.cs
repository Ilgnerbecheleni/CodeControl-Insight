using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.Acquisition;
using CodeControl.Insight.Application.Security;
using CodeControl.Insight.Application.Settings;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Alarms;
using CodeControl.Insight.Domain.Devices;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Application.Devices;

/// <summary>Resultado do envio de uma configuração para a placa.</summary>
public enum BoardConfigurationResult
{
    NotNeeded,
    Applied,
    NotSupported,
    NotConfirmed
}

/// <summary>Casos de uso do cadastro de dispositivos e de suas variáveis.</summary>
public sealed class DeviceService(
    IDeviceRepository devices,
    IAlarmRepository alarms,
    AcquisitionEngine engine,
    BoardLink board,
    ILicenseService license,
    ISession session,
    IAuditLog audit,
    RuntimeMode mode,
    TimeProvider clock)
{
    public event Action? Changed;

    public Task<IReadOnlyList<Device>> ListAsync(CancellationToken ct = default) => devices.ListAsync(ct);

    public async Task<Device> CreateAsync(string name, string location, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        await EnsureLicensedAsync(ct);
        var device = Device.Create(name, location, clock.GetUtcNow().UtcDateTime);
        await devices.AddAsync(device, ct);
        await audit.WriteAsync("Dispositivo cadastrado", $"{device.Name} · {device.Location}", ct);
        await NotifyAsync();
        return device;
    }

    public async Task RenameAsync(Guid id, string name, string location, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        var device = await GetAsync(id, ct);
        device.Rename(name, location);
        await devices.UpdateAsync(device, ct);
        await audit.WriteAsync("Dispositivo alterado", $"{device.Name} · {device.Location}", ct);
        await NotifyAsync();
    }

    /// <summary>Associa a placa física. Confere duplicidade e obtém a autorização da própria placa.</summary>
    public async Task PairAsync(Guid id, string hardwareId, string? code, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        var device = await GetAsync(id, ct);
        var info = await AuthorizeAsync(hardwareId, code, ct);
        device.Pair(hardwareId, info.Firmware, clock.GetUtcNow().UtcDateTime);
        await devices.UpdateAsync(device, ct);
        await audit.WriteAsync("Placa associada", $"{device.Name} ← {hardwareId}", ct);
        await NotifyAsync();
    }

    /// <summary>Fluxo principal: escolher uma placa encontrada e informar somente nome e local.</summary>
    public async Task<Device> CreateAndPairAsync(string name, string location, string hardwareId, string? code, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        await EnsureLicensedAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        // Create valida o formulário antes de a placa ser consultada.
        var device = Device.Create(name, location, now);
        var info = await AuthorizeAsync(hardwareId, code, ct);
        device.Pair(hardwareId, info.Firmware, now);
        await devices.AddAsync(device, ct);
        await audit.WriteAsync("Dispositivo cadastrado", $"{device.Name} · {device.Location} ← {hardwareId}", ct);
        await NotifyAsync();
        return device;
    }

    public async Task UnpairAsync(Guid id, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        var device = await GetAsync(id, ct);
        if (device.HardwareId is not { } hardwareId) return;
        // Se a placa estiver desligada, a liberação local continua valendo para não prender o usuário.
        await board.ReleaseAsync(hardwareId, ct);
        device.Unpair();
        await devices.UpdateAsync(device, ct);
        await audit.WriteAsync("Placa desassociada", $"{device.Name} × {hardwareId}", ct);
        await NotifyAsync();
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        var device = await GetAsync(id, ct);
        if (device.HardwareId is { } hardwareId) await board.ReleaseAsync(hardwareId, ct);
        await devices.DeleteAsync(id, ct);
        await audit.WriteAsync("Dispositivo excluído", $"{device.Name} · {device.Location}", ct);
        await NotifyAsync();
    }

    public async Task<BoardConfigurationResult> ConfigureAsync(Guid deviceId, int variableId, string name, bool enabled, AnalogSettings settings, CancellationToken ct = default)
    {
        var (device, variable) = await GetForEditAsync(deviceId, variableId, ct);
        variable.Configure(name, enabled, settings);
        await SaveVariableAsync(device, variable, ct);
        return BoardConfigurationResult.NotNeeded;
    }

    public async Task<BoardConfigurationResult> ConfigureAsync(Guid deviceId, int variableId, string name, bool enabled, DigitalSettings settings, CancellationToken ct = default)
    {
        var (device, variable) = await GetForEditAsync(deviceId, variableId, ct);
        var before = variable.Digital!;
        variable.Configure(name, enabled, settings);
        await SaveVariableAsync(device, variable, ct);
        var edgeChanged = settings.Mode == DigitalMode.Counter && (before.Mode != DigitalMode.Counter || before.Edge != settings.Edge);
        return edgeChanged ? await SendConfigurationAsync(device, null, ct) : BoardConfigurationResult.NotNeeded;
    }

    /// <summary>Envia à placa as bordas de contagem e, opcionalmente, o intervalo de publicação.</summary>
    public async Task<BoardConfigurationResult> SendConfigurationAsync(Device device, int? publishIntervalSeconds, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        if (publishIntervalSeconds is < 1 or > 60)
            throw new ValidationException([new("PublishInterval", "Use um intervalo de 1 a 60 segundos.")]);
        if (device.HardwareId is not { } hardwareId) return BoardConfigurationResult.NotNeeded;
        var edges = device.Variables.Where(v => v.Kind == ChannelKind.Digital).ToDictionary(v => v.Channel, v => v.Digital!.Edge);
        return await board.ConfigureAsync(hardwareId, publishIntervalSeconds, edges, ct);
    }

    public async Task SetFavoriteAsync(Guid deviceId, int variableId, bool favorite, CancellationToken ct = default)
    {
        session.Require(Permission.View);
        var device = await GetAsync(deviceId, ct);
        device.Variables.Single(v => v.Id == variableId).IsFavorite = favorite;
        await devices.UpdateAsync(device, ct);
        await NotifyAsync();
    }

    public async Task ResetCounterAsync(Variable variable, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        await engine.ResetCounterAsync(variable.Id);
        await audit.WriteAsync("Contador zerado", variable.Name, ct);
    }

    public async Task RegisterMaintenanceAsync(Variable variable, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        await engine.RegisterMaintenanceAsync(variable.Id);
        await audit.WriteAsync("Manutenção registrada", variable.Name, ct);
    }

    public Task<bool> IdentifyAsync(string hardwareId, CancellationToken ct = default) => board.IdentifyAsync(hardwareId, ct);

    /// <summary>
    /// Placas anunciadas que ainda não pertencem a nenhum dispositivo desta instalação. Placas simuladas só
    /// aparecem na demonstração, e as reais só fora dela.
    /// </summary>
    public async Task<IReadOnlyList<InfoFrame>> ListAvailableBoardsAsync(CancellationToken ct = default)
    {
        var paired = (await devices.ListAsync(ct)).Select(d => d.HardwareId).ToHashSet();
        return [.. board.OnlineBoards.Where(b => !paired.Contains(b.HardwareId) && b.IsSimulated == mode.IsDemo && DeviceModel.IsSupported(b.Model))];
    }

    private async Task EnsureLicensedAsync(CancellationToken ct)
    {
        if (license.Limits.MaxDevices is { } max && (await devices.ListAsync(ct)).Count >= max)
            throw new DomainException($"Sua licença permite até {max} dispositivos.");
    }

    private async Task<InfoFrame> AuthorizeAsync(string hardwareId, string? code, CancellationToken ct)
    {
        await EnsureNotPairedAsync(hardwareId, ct);
        return await board.PairAsync(hardwareId, code, ct);
    }

    private async Task EnsureNotPairedAsync(string hardwareId, CancellationToken ct)
    {
        if (await devices.FindByHardwareIdAsync(hardwareId, ct) is { } owner)
            throw new DomainException($"Esta placa já está associada ao dispositivo \"{owner.Name}\".");
    }

    private async Task<Device> GetAsync(Guid id, CancellationToken ct) =>
        await devices.FindAsync(id, ct) ?? throw new DomainException("O dispositivo não existe mais. Atualize a tela.");

    private async Task<(Device, Variable)> GetForEditAsync(Guid deviceId, int variableId, CancellationToken ct)
    {
        session.Require(Permission.Configure);
        var device = await GetAsync(deviceId, ct);
        return (device, device.Variables.Single(v => v.Id == variableId));
    }

    private async Task SaveVariableAsync(Device device, Variable variable, CancellationToken ct)
    {
        await devices.UpdateAsync(device, ct);
        await SyncLimitAlarmsAsync(device, variable, ct);
        await audit.WriteAsync("Variável configurada", $"{device.Name} · {variable.Channel} · {variable.Name}", ct);
        await NotifyAsync();
    }

    /// <summary>Os limites informados na variável viram regras de alarme comuns, avaliadas pelo mesmo motor.</summary>
    private async Task SyncLimitAlarmsAsync(Device device, Variable variable, CancellationToken ct)
    {
        var rules = (await alarms.ListRulesAsync(ct)).Where(r => r.VariableId == variable.Id).ToList();

        // Regras que deixaram de combinar com o modo da variável não teriam mais efeito.
        foreach (var orphan in rules.Where(r => !AlarmRule.Accepts(r.Type, variable.Type))) await alarms.DeleteRuleAsync(orphan.Id, ct);
        if (variable.Analog is not { } settings) return;

        await Sync(AlarmType.AboveLimit, settings.HighLimit, "acima do limite", AlarmPriority.High);
        await Sync(AlarmType.BelowLimit, settings.LowLimit, "abaixo do limite", AlarmPriority.High);

        async Task Sync(AlarmType type, double? limit, string label, AlarmPriority priority)
        {
            var rule = rules.FirstOrDefault(r => r.IsFromVariableLimits && r.Type == type);
            if (limit is null)
            {
                if (rule is not null) await alarms.DeleteRuleAsync(rule.Id, ct);
                return;
            }
            rule ??= new AlarmRule
            {
                Type = type,
                Priority = priority,
                DeviceId = device.Id,
                VariableId = variable.Id,
                IsFromVariableLimits = true,
                Hysteresis = Math.Abs(settings.ScaleMax - settings.ScaleMin) * 0.01
            };
            rule.Name = $"{variable.Name} {label}";
            rule.Threshold = limit;
            await alarms.SaveRuleAsync(rule, ct);
        }
    }

    private async Task NotifyAsync()
    {
        await engine.ReloadAsync();
        Changed?.Invoke();
    }
}
