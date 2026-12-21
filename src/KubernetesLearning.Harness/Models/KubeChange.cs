using System.Text.Json;
using System.Text.Json.Serialization;

namespace KubernetesLearning.Harness.Watch;

public sealed record KubeChange(string Type, [property: JsonPropertyName("object")] JsonElement Item);
