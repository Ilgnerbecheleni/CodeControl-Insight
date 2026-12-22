using System.Text.RegularExpressions;

namespace CodeControl.Insight.Domain.Devices;

/// <summary>
/// Placa cadastrada pelo usuário. O <see cref="Id"/> é interno e permanente; o <see cref="HardwareId"/>
/// é o identificador gravado na placa, obtido no pareamento. Nenhum dos dois depende do nome.
/// </summary>
public sealed partial class Device
{
    private readonly List<Variable> _variables = [];

    // Construtor usado pelo Entity Framework ao materializar a entidade.
    private Device() { }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = "";
    public string Location { get; private set; } = "";
    public string ModelCode { get; private set; } = "";
    public string? HardwareId { get; private set; }
    public string? FirmwareVersion { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? PairedAtUtc { get; private set; }

    public IReadOnlyList<Variable> Variables => _variables;
    public bool IsPaired => HardwareId is not null;

    /// <summary>Cria o dispositivo já com todos os canais físicos do modelo.</summary>
    public static Device Create(string name, string location, DateTime nowUtc, DeviceModel? model = null)
    {
        model ??= DeviceModel.Acquisition4Ai4Di;
        var device = new Device
        {
            Id = Guid.CreateVersion7(),
            ModelCode = model.Code,
            CreatedAtUtc = nowUtc
        };
        device.Rename(name, location);
        device._variables.AddRange(model.Channels.Select(c => new Variable(device.Id, c)));
        return device;
    }

    public void Rename(string name, string location)
    {
        var errors = new List<FieldError>();
        name = (name ?? "").Trim();
        location = (location ?? "").Trim();
        if (name.Length == 0) errors.Add(new(nameof(Name), "Informe o nome do dispositivo."));
        if (name.Length > 80) errors.Add(new(nameof(Name), "Use no máximo 80 caracteres no nome."));
        if (location.Length == 0) errors.Add(new(nameof(Location), "Informe o local de instalação."));
        if (location.Length > 80) errors.Add(new(nameof(Location), "Use no máximo 80 caracteres no local."));
        if (errors.Count > 0) throw new ValidationException(errors);

        Name = name;
        Location = location;
    }

    public void Pair(string hardwareId, string? firmwareVersion, DateTime nowUtc)
    {
        if (!IsValidHardwareId(hardwareId))
            throw new DomainException("A placa informou um identificador inválido.");
        if (IsPaired && !string.Equals(HardwareId, hardwareId, StringComparison.Ordinal))
            throw new DomainException("Este dispositivo já está associado a outra placa. Desassocie-a antes de continuar.");

        HardwareId = hardwareId;
        FirmwareVersion = firmwareVersion;
        PairedAtUtc = nowUtc;
    }

    public void Unpair()
    {
        HardwareId = null;
        PairedAtUtc = null;
    }

    public void UpdateFirmware(string? version) => FirmwareVersion = version ?? FirmwareVersion;

    /// <summary>O identificador faz parte do tópico MQTT, então só aceita caracteres seguros.</summary>
    public static bool IsValidHardwareId(string? value) => value is not null && HardwareIdPattern().IsMatch(value);

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{2,63}$")]
    private static partial Regex HardwareIdPattern();
}
