namespace KubernetesLearning.SandboxClient.Fakes;

/// <summary>Opens a <see cref="FakeSandboxSession"/> for any sandbox ID, all playing the same script.</summary>
public sealed class FakeSandboxSessionFactory : ISandboxSessionFactory
{
    private readonly string _script;
    private readonly TimeProvider _time;

    /// <summary>Creates a factory for one script.</summary>
    /// <param name="script">One of <see cref="FakeSandboxSession.Scripts"/>, in any case.</param>
    /// <param name="time">The clock the scripts run on; the system clock when null.</param>
    /// <exception cref="ArgumentException">The script is unknown.</exception>
    public FakeSandboxSessionFactory(string script = FakeSandboxSession.DefaultScript, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (!FakeSandboxSession.Scripts.Contains(script, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"There is no fake script named '{script}'. The scripts are {string.Join(", ", FakeSandboxSession.Scripts)}.", nameof(script));
        }

        _script = script;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    public Task<ISandboxSession> OpenAsync(string sandboxId, string? host, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<ISandboxSession>(new FakeSandboxSession(sandboxId, _script, _time));
    }
}
