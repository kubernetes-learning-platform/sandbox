namespace KubernetesLearning.SandboxClient.Real;

internal sealed class Backoff
{
    private readonly TimeSpan initial;
    private readonly TimeSpan max;
    private readonly Random random;
    private TimeSpan step;

    public Backoff(TimeSpan initial, TimeSpan max, Random random)
    {
        ArgumentNullException.ThrowIfNull(random);
        this.initial = initial;
        this.max = max;
        this.random = random;
        step = initial;
    }

    public TimeSpan Next()
    {
        var delay = TimeSpan.FromTicks((long)(step.Ticks * random.NextDouble()));
        step = TimeSpan.FromTicks(Math.Min(step.Ticks * 2, max.Ticks));
        return delay;
    }

    public void Reset() => step = initial;
}
