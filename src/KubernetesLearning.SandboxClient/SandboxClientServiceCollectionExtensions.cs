using KubernetesLearning.SandboxClient.Fakes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KubernetesLearning.SandboxClient;

/// <summary>Registers SandboxClient in a service collection.</summary>
public static class SandboxClientServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="ISandboxSessionFactory"/> that <c>Sandbox:Mode</c> (<c>Sandbox__Mode</c>) picks.
    /// <c>Fake</c> plays the script named by <c>Sandbox:FakeScript</c>, or <c>steady</c> when it is empty, on the
    /// registered <see cref="TimeProvider"/> or the system clock. <c>Real</c> isn't available yet.
    /// </summary>
    /// <exception cref="InvalidOperationException">The mode or the script is unknown, or the mode is <c>Real</c>.</exception>
    public static IServiceCollection AddSandboxClient(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var mode = configuration["Sandbox:Mode"];
        if (string.Equals(mode, "Fake", StringComparison.OrdinalIgnoreCase))
        {
            var script = configuration["Sandbox:FakeScript"];
            script = string.IsNullOrWhiteSpace(script) ? FakeSandboxSession.DefaultScript : script.Trim();
            if (!FakeSandboxSession.Scripts.Contains(script, StringComparer.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Sandbox__FakeScript must be one of {string.Join(", ", FakeSandboxSession.Scripts)}, not '{script}'.");
            }

            services.TryAddSingleton<ISandboxSessionFactory>(provider =>
                new FakeSandboxSessionFactory(script, provider.GetService<TimeProvider>() ?? TimeProvider.System));
            return services;
        }

        if (string.Equals(mode, "Real", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Sandbox__Mode=Real isn't available in this version of SandboxClient.");
        }

        throw new InvalidOperationException($"Sandbox__Mode must be Fake or Real, not '{mode}'.");
    }
}
