namespace CodeControl.Insight.Application.History;

/// <summary>Ponto de gráfico. Valor nulo interrompe a linha.</summary>
public readonly record struct SeriesPoint(DateTime Utc, double? Value);

/// <summary>
/// Reduz uma série longa para caber no gráfico. Mantém o primeiro, o menor, o maior e o último ponto
/// de cada fatia de tempo: todos são leituras reais, nenhum valor é calculado ou interpolado.
/// </summary>
public sealed class SeriesDecimator(DateTime fromUtc, DateTime toUtc, int slices)
{
    private readonly long _sliceTicks = Math.Max(1, (toUtc - fromUtc).Ticks / Math.Max(1, slices));
    private readonly List<SeriesPoint> _points = [];
    private long _slice = -1;
    private SeriesPoint _first, _min, _max, _last;
    private bool _open;

    public void Add(DateTime utc, double? value)
    {
        if (value is null)
        {
            Close();
            if (_points.Count > 0 && _points[^1].Value is not null) _points.Add(new(utc, null));
            return;
        }

        var point = new SeriesPoint(utc, value);
        var slice = (utc - fromUtc).Ticks / _sliceTicks;
        if (_open && slice == _slice)
        {
            if (value < _min.Value) _min = point;
            if (value > _max.Value) _max = point;
            _last = point;
            return;
        }

        Close();
        (_slice, _open) = (slice, true);
        _first = _min = _max = _last = point;
    }

    public IReadOnlyList<SeriesPoint> Finish()
    {
        Close();
        return _points;
    }

    private void Close()
    {
        if (!_open) return;
        _open = false;
        _points.AddRange(new[] { _first, _min, _max, _last }.Distinct().OrderBy(p => p.Utc));
    }
}
