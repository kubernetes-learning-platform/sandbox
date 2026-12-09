namespace KubernetesLearning.SandboxClient.Fakes;

public sealed class FakeSandboxSessionFactory : ISandboxSessionFactory
{
    private readonly string script;
    private readonly TimeProvider time;

    public FakeSandboxSessionFactory(string script = FakeSandboxSession.DefaultScript, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        if (!FakeSandboxSession.Scripts.Contains(script, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                $"There is no fake script named '{script}'. The scripts are {string.Join(", ", FakeSandboxSession.Scripts)}.", nameof(script));
        }

        this.script = script;
        this.time = time ?? TimeProvider.System;
    }

    public Task<ISandboxSession> OpenAsync(string sandboxId, string? host, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<ISandboxSession>(new FakeSandboxSession(sandboxId, script, time));
    }
}
