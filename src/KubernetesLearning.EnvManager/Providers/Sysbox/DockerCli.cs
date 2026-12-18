using System.ComponentModel;
using System.Diagnostics;
using KubernetesLearning.Shared;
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
        var output = string.Empty;
        var errors = string.Empty;
        var failure = await Attempt.RunAsync<Win32Exception, OperationCanceledException>(async () =>
        {
            process.Start();
            var reading = Task.WhenAll(
                process.StandardOutput.ReadToEndAsync(stopping.Token),
                process.StandardError.ReadToEndAsync(stopping.Token));
            await WriteAsync(process.StandardInput.BaseStream, input, stopping.Token);
            await Task.WhenAll(reading, process.WaitForExitAsync(stopping.Token));
            (output, errors) = ((await reading)[0], (await reading)[1]);
        });
        if (failure is Win32Exception)
        {
            throw new ProviderException($"Couldn't run docker: {failure.Message}", failure);
        }

        if (failure is not null)
        {
            Attempt.Run<InvalidOperationException, Win32Exception>(() => process.Kill(entireProcessTree: true));
            cancellationToken.ThrowIfCancellationRequested();
            throw new ProviderException($"docker {arguments[0]} didn't finish within {timeout.TotalSeconds:0} s.");
        }

        if (process.ExitCode == 0)
        {
            return output;
        }

        var reason = errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        throw new ProviderException(
            $"docker {arguments[0]} failed: {reason.LastOrDefault() ?? $"exit code {process.ExitCode}"}");
    }

    private static async Task WriteAsync(Stream stream, ReadOnlyMemory<byte> input, CancellationToken cancellationToken) =>
        await Attempt.RunAsync<IOException>(async () =>
        {
            await stream.WriteAsync(input, cancellationToken);
            await stream.DisposeAsync();
        });
}
