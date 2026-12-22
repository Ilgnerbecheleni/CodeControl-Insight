using CodeControl.Insight.Domain.Acquisition;
using CodeControl.Insight.Domain.History;

namespace CodeControl.Insight.Application.Acquisition;

/// <summary>
/// Totais em blocos de 15 minutos de uma variável digital. Os totais de dia, turno e mês são somas
/// desses mesmos blocos, então nunca divergem do histórico.
/// </summary>
internal sealed class PeriodLedger
{
    private readonly SortedDictionary<DateTime, PeriodTotal> _buckets = [];
    private readonly HashSet<DateTime> _dirty = [];
    private readonly LinkedList<(DateTime Minute, long Pulses)> _lastHour = [];
    private DateTime _latest;
    private readonly Dictionary<string, (DateTime From, DateTime Bucket, PeriodTotal Sum)> _closedSums = [];

    public PeriodLedger(IEnumerable<PeriodTotal> stored)
    {
        foreach (var total in stored)
        {
            _buckets[total.BucketUtc] = total;
            if (total.BucketUtc > _latest) _latest = total.BucketUtc;
            if (total.Pulses > 0) _lastHour.AddLast((total.BucketUtc, total.Pulses));
        }
    }

    public void Add(int variableId, DateTime utc, long pulses, double run, double off, long starts)
    {
        if (pulses == 0 && run == 0 && off == 0 && starts == 0) return;
        var key = PeriodBucket.StartOf(utc);
        var current = _buckets.GetValueOrDefault(key) ?? new PeriodTotal(variableId, key);
        _buckets[key] = current with
        {
            Pulses = current.Pulses + pulses,
            RunSeconds = current.RunSeconds + run,
            OffSeconds = current.OffSeconds + off,
            Starts = current.Starts + starts
        };
        _dirty.Add(key);
        if (key < _latest) _closedSums.Clear(); // dado atrasado alterou um bloco já fechado
        else _latest = key;

        if (pulses <= 0) return;
        var minute = new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMinute, DateTimeKind.Utc);
        if (_lastHour.Last is { } last && last.Value.Minute == minute) last.Value = (minute, last.Value.Pulses + pulses);
        else _lastHour.AddLast((minute, pulses));
    }

    public PeriodTotal Sum(string period, DateTime fromUtc, DateTime nowUtc)
    {
        var bucket = PeriodBucket.StartOf(nowUtc);
        // Os blocos fechados não mudam, por isso a soma deles é guardada até o próximo bloco começar.
        if (!_closedSums.TryGetValue(period, out var cache) || cache.From != fromUtc || cache.Bucket != bucket)
        {
            var sum = new PeriodTotal(0, fromUtc);
            foreach (var (start, total) in _buckets)
                if (start >= fromUtc && start < bucket)
                    sum = Plus(sum, total);
            cache = (fromUtc, bucket, sum);
            _closedSums[period] = cache;
        }

        var result = cache.Sum;
        if (_buckets.TryGetValue(bucket, out var open)) result = Plus(result, open);
        return result;
    }

    public long PulsesLastHour(DateTime nowUtc)
    {
        while (_lastHour.First is { } first && first.Value.Minute <= nowUtc.AddMinutes(-60)) _lastHour.RemoveFirst();
        return _lastHour.Sum(x => x.Pulses);
    }

    public IEnumerable<PeriodTotal> TakeDirty()
    {
        var result = _dirty.Select(k => _buckets[k]).ToList();
        _dirty.Clear();
        return result;
    }

    public void Trim(DateTime olderThanUtc)
    {
        foreach (var key in _buckets.Keys.TakeWhile(k => k < olderThanUtc).ToList())
            if (!_dirty.Contains(key)) _buckets.Remove(key);
    }

    private static PeriodTotal Plus(PeriodTotal a, PeriodTotal b) => a with
    {
        Pulses = a.Pulses + b.Pulses,
        RunSeconds = a.RunSeconds + b.RunSeconds,
        OffSeconds = a.OffSeconds + b.OffSeconds,
        Starts = a.Starts + b.Starts
    };
}
