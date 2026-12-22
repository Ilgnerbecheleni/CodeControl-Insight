using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Application.Acquisition;

/// <summary>Decide quais leituras vão para o histórico conforme o modo escolhido na variável.</summary>
internal sealed class AnalogStoragePolicy
{
    private DateTime? _lastUtc;
    private double? _lastValue;
    private DataQuality? _lastQuality;

    public bool ShouldStore(AnalogSettings settings, DateTime utc, double? value, DataQuality quality)
    {
        if (!settings.HistoryEnabled) return false;

        var store = _lastUtc is null || quality != _lastQuality || settings.StorageMode switch
        {
            // Meio segundo de folga evita perder uma leitura por variação no período de publicação.
            StorageMode.Interval => Math.Abs((utc - _lastUtc.Value).TotalSeconds) >= settings.IntervalSeconds - 0.5,
            StorageMode.OnChange => Rounded(value, settings) != Rounded(_lastValue, settings),
            _ => value is null != _lastValue is null || Math.Abs((value ?? 0) - (_lastValue ?? 0)) >= settings.Deadband
        };
        if (store) (_lastUtc, _lastValue, _lastQuality) = (utc, value, quality);
        return store;
    }

    private static double? Rounded(double? value, AnalogSettings settings) => value is { } v ? Math.Round(v, settings.Decimals) : null;
}
