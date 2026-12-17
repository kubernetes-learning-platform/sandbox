using System.Text.Json.Serialization;

namespace KubernetesLearning.EnvManager.Lifecycle;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(SandboxState))]
public sealed partial class StateJsonContext : JsonSerializerContext;
