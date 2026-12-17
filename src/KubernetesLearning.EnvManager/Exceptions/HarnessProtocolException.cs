using System.Net.WebSockets;

namespace KubernetesLearning.EnvManager.Relay;

public sealed class HarnessProtocolException : Exception
{
    public HarnessProtocolException()
    {
    }

    public HarnessProtocolException(string message)
        : base(message)
    {
    }

    public HarnessProtocolException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public HarnessProtocolException(WebSocketCloseStatus status, string message)
        : base(message)
    {
        Status = status;
    }

    public WebSocketCloseStatus Status { get; } = WebSocketCloseStatus.PolicyViolation;
}
