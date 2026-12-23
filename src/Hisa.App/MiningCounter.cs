namespace Hisa.App;

internal readonly record struct MiningTotals(double Volume, decimal Isk);

internal sealed class MiningCounter
{
    private const long MaxDelayMs = 10_000;
    private readonly Queue<(long Due, MiningTotals Total)> _deadlines = new();
    private MiningTotals _start;
    private MiningTotals _target;
    private long _started;
    private long _duration;
    private double _interval = 5_000;

    public bool Moving => _duration > 0;

    public void Reset(MiningTotals total, long now)
    {
        _deadlines.Clear();
        _target = total;
        _started = now;
        _duration = 0;
        _interval = 5_000;
    }

    public void Update(MiningTotals total, long received)
    {
        if (total == _target)
            return;
        if (total.Volume < _target.Volume || total.Isk < _target.Isk)
        {
            Reset(total, received);
            return;
        }

        var elapsed = received - _started;
        _start = Read(received);
        _started = received;
        _target = total;
        if (elapsed > 0)
            _interval = 0.5 * _interval + 0.5 * Math.Min(elapsed, MaxDelayMs);
        _duration = (long)Math.Clamp(_interval * 1.5, 2_000, MaxDelayMs);

        // A new target can extend the animation, but must still cross every earlier
        // confirmed total by its deadline. Both counters use the same progress.
        while (_deadlines.TryPeek(out var first) &&
               first.Total.Volume <= _start.Volume && first.Total.Isk <= _start.Isk)
            _deadlines.Dequeue();
        foreach (var (due, previous) in _deadlines)
        {
            var volumeFraction = total.Volume > _start.Volume
                ? (previous.Volume - _start.Volume) / (total.Volume - _start.Volume) : 0;
            var iskFraction = total.Isk > _start.Isk
                ? (double)((previous.Isk - _start.Isk) / (total.Isk - _start.Isk)) : 0;
            var fraction = Math.Max(volumeFraction, iskFraction);
            if (fraction > 0 && fraction * _duration > due - received)
                _duration = (long)((due - received) / fraction);
        }
        _deadlines.Enqueue((received + MaxDelayMs, total));
    }

    public MiningTotals Read(long now)
    {
        if (!Moving || now - _started >= _duration)
        {
            _duration = 0;
            _deadlines.Clear();
            return _target;
        }

        var fraction = Math.Max(0, now - _started) / (double)_duration;
        return new MiningTotals(
            _start.Volume + (_target.Volume - _start.Volume) * fraction,
            _start.Isk + (_target.Isk - _start.Isk) * (decimal)fraction);
    }
}
