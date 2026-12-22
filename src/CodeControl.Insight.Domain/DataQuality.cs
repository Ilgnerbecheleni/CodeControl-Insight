namespace CodeControl.Insight.Domain;

/// <summary>Qualidade de uma leitura. Os números são gravados no histórico e não devem ser reordenados.</summary>
public enum DataQuality
{
    Good = 0,
    /// <summary>A placa enviou o dado sem relógio confiável; foi usado o horário de recebimento.</summary>
    ClockUncertain = 1,
    /// <summary>Mensagem que chegou atrasada, por exemplo após uma queda de rede.</summary>
    Late = 2,
    UnderRange = 3,
    OverRange = 4,
    Invalid = 5,
    /// <summary>Marca o instante em que a comunicação foi perdida. Não tem valor.</summary>
    Offline = 6,
    NoData = 7
}

public static class DataQualityExtensions
{
    /// <summary>Indica se a leitura pode alimentar alarmes, médias e indicadores.</summary>
    public static bool IsUsable(this DataQuality quality) =>
        quality is DataQuality.Good or DataQuality.ClockUncertain or DataQuality.Late;

    public static string ToDisplay(this DataQuality quality) => quality switch
    {
        DataQuality.Good => "Boa",
        DataQuality.ClockUncertain => "Relógio não sincronizado",
        DataQuality.Late => "Recebida com atraso",
        DataQuality.UnderRange => "Sinal abaixo da faixa",
        DataQuality.OverRange => "Sinal acima da faixa",
        DataQuality.Invalid => "Dado inválido",
        DataQuality.Offline => "Sem comunicação",
        _ => "Sem dados"
    };
}
