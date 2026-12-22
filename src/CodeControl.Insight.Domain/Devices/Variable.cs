namespace CodeControl.Insight.Domain.Devices;

/// <summary>Variável vinculada permanentemente a um canal físico da placa.</summary>
public sealed class Variable
{
    private Variable() { }

    internal Variable(Guid deviceId, ChannelDefinition channel)
    {
        DeviceId = deviceId;
        Channel = channel.Code;
        Kind = channel.Kind;
        Name = channel.DefaultName;
        IsEnabled = true;
        if (Kind == ChannelKind.Analog) Analog = new AnalogSettings();
        else Digital = new DigitalSettings();
    }

    public int Id { get; private set; }
    public Guid DeviceId { get; private set; }
    public string Channel { get; private set; } = "";
    public ChannelKind Kind { get; private set; }
    public string Name { get; private set; } = "";
    public bool IsEnabled { get; private set; }
    public bool IsFavorite { get; set; }
    public AnalogSettings? Analog { get; private set; }
    public DigitalSettings? Digital { get; private set; }

    public VariableType Type => Kind == ChannelKind.Analog
        ? VariableType.Analog
        : Digital!.Mode switch
        {
            DigitalMode.Counter => VariableType.Counter,
            DigitalMode.HourMeter => VariableType.HourMeter,
            _ => VariableType.Discrete
        };

    public string Unit => Type switch
    {
        VariableType.Analog => Analog!.Unit,
        VariableType.Counter => Digital!.Unit,
        VariableType.HourMeter => "h",
        _ => ""
    };

    public void Configure(string name, bool isEnabled, AnalogSettings settings)
    {
        if (Kind != ChannelKind.Analog) throw new DomainException("Este canal não é analógico.");
        Apply(name, isEnabled, settings.Validate());
        Analog = settings;
    }

    public void Configure(string name, bool isEnabled, DigitalSettings settings)
    {
        if (Kind != ChannelKind.Digital) throw new DomainException("Este canal não é digital.");
        Apply(name, isEnabled, settings.Validate());
        Digital = settings;
    }

    private void Apply(string name, bool isEnabled, IEnumerable<FieldError> settingsErrors)
    {
        name = (name ?? "").Trim();
        var errors = new List<FieldError>();
        if (name.Length == 0) errors.Add(new(nameof(Name), "Informe o nome da variável."));
        if (name.Length > 80) errors.Add(new(nameof(Name), "Use no máximo 80 caracteres no nome."));
        errors.AddRange(settingsErrors);
        if (errors.Count > 0) throw new ValidationException(errors);
        Name = name;
        IsEnabled = isEnabled;
    }
}

/// <summary>Tipo efetivo da variável, combinando o canal físico com o modo escolhido.</summary>
public enum VariableType
{
    Analog,
    Discrete,
    Counter,
    HourMeter
}
