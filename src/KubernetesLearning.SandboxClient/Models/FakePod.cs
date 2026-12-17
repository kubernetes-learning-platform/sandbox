namespace KubernetesLearning.SandboxClient.Fakes.Scripts;

internal sealed record FakePod(string Id, string Name, string Node, string Ip, FakeReplicaSet ReplicaSet);
