using System.ComponentModel;
using System.Diagnostics;
using SystemProcess = System.Diagnostics.Process;

namespace KubernetesLearning.EnvManager.Providers.Sysbox;

public sealed class DockerCli(TimeProvider time) : IDocker
{
    public async Task<string> RunAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        ReadOnlyMemory<byte> input = default,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var startInfo = new ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new SystemProcess { StartInfo = startInfo };
        using var limit = new CancellationTokenSource(timeout, time);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync(stopping.Token);
            var errors = process.StandardError.ReadToEndAsync(stopping.Token);
            await WriteAsync(process.StandardInput.BaseStream, input, stopping.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(stopping.Token));
            if (process.ExitCode == 0)
            {
                return await output;
            }

            var reason = (await errors).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            throw new ProviderException(
                $"docker {arguments[0]} failed: {reason.LastOrDefault() ?? $"exit code {process.ExitCode}"}");
        }
        catch (Win32Exception exception)
        {
            throw new ProviderException($"Couldn't run docker: {exception.Message}", exception);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new ProviderException($"docker {arguments[0]} didn't finish within {timeout.TotalSeconds:0} s.");
        }
    }

    private static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> input, CancellationToken cancellationToken)
    {
        try
        {
            await stream.WriteAsync(input, cancellationToken);
            await stream.DisposeAsync();
        }
        catch (IOException)
        {
        }
    }

    private static void Kill(SystemProcess process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
        }
    }
}
