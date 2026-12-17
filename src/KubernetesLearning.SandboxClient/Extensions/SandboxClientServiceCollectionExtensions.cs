using KubernetesLearning.SandboxClient.Fakes;
using KubernetesLearning.SandboxClient.Real;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace KubernetesLearning.SandboxClient;

public static class SandboxClientServiceCollectionExtensions
{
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
            services.TryAddSingleton<ISandboxSessionFactory>(provider =>
                new SandboxSessionFactory(provider.GetService<TimeProvider>() ?? TimeProvider.System));
            return services;
        }

        throw new InvalidOperationException($"Sandbox__Mode must be Fake or Real, not '{mode}'.");
    }
}
