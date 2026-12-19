namespace KubernetesLearning.SandboxClient.Fakes.Terminals;

internal enum EscapeState
{
    None,

    Started,

    ControlSequence,

    FunctionKey,
}
