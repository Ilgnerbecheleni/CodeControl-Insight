namespace CodeControl.Insight.Domain.Acquisition;

/// <summary>
/// Transforma o valor acumulado enviado pelo firmware em incrementos. É isso que evita perder pulsos
/// quando o aplicativo fica desconectado: na volta, a diferença cobre todo o período.
/// </summary>
public static class PulseCounter
{
    private const long UInt32Span = 1L << 32;

    /// <summary>Faixa próxima do limite de 32 bits em que uma queda no valor é interpretada como estouro.</summary>
    private const long OverflowWindow = 1L << 24;

    public static long Delta(long? previous, long current, bool sameBoot)
    {
        if (current < 0) return 0;
        // Primeira leitura: vira referência. Os pulsos anteriores ao cadastro não pertencem a esta variável.
        if (previous is not { } last) return 0;
        if (current >= last) return current - last;

        var overflowed = sameBoot && last < UInt32Span && last >= UInt32Span - OverflowWindow && current < OverflowWindow;
        // Fora do estouro, valor menor significa que a placa reiniciou o contador: tudo que ela contou desde então é novo.
        return overflowed ? UInt32Span - last + current : current;
    }
}
