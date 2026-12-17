namespace KubernetesLearning.SandboxClient.Real;

public sealed class SandboxSessionFactory(TimeProvider? time = null) : ISandboxSessionFactory, IDisposable
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, EnvironmentManagerClient> clients = new(StringComparer.Ordinal);
    private readonly TimeProvider time = time ?? TimeProvider.System;
    private bool disposed;

    public async Task<ISandboxSession> OpenAsync(string sandboxId, string? host, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxId);
        if (!Uri.TryCreate(host, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException(
                $"Sandbox__Mode=Real needs the sandbox's host, the http:// address of its envmgr, not '{host}'.", nameof(host));
        }

        EnvironmentManagerClient client;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!clients.TryGetValue(uri.AbsoluteUri, out var existing))
            {
                existing = new EnvironmentManagerClient(uri);
                clients.Add(uri.AbsoluteUri, existing);
            }

            client = existing;
        }

        var session = new SandboxSession(sandboxId, client, time);
        try
        {
            await session.WaitForFirstAttemptAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return session;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            foreach (var client in clients.Values)
            {
                client.Dispose();
            }

            clients.Clear();
        }
    }
}
