using System.Text.Json.Serialization;

namespace KubernetesLearning.Harness.Watch;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(KubeChange))]
[JsonSerializable(typeof(KubeBookmark))]
[JsonSerializable(typeof(KubeFailure))]
[JsonSerializable(typeof(KubeNode))]
[JsonSerializable(typeof(KubePod))]
[JsonSerializable(typeof(KubeWorkload))]
[JsonSerializable(typeof(KubeService))]
[JsonSerializable(typeof(KubeEndpointSlice))]
[JsonSerializable(typeof(KubeIngress))]
[JsonSerializable(typeof(KubeEvent))]
public sealed partial class KubeJson : JsonSerializerContext;
