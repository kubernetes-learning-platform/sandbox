using Google.Protobuf;

namespace KubernetesLearning.SandboxClient.Real;

internal sealed class EarlyOutput
{
    public const int Capacity = 256 * 1024;

    private readonly List<(string TerminalId, ByteString Data)> chunks = [];
    private int length;

    public void Add(string terminalId, ByteString data)
    {
        chunks.Add((terminalId, data));
        length += data.Length;
        while (length > Capacity)
        {
            length -= chunks[0].Data.Length;
            chunks.RemoveAt(0);
        }
    }

    public void MoveTo(SandboxTerminal terminal)
    {
        foreach (var (_, data) in chunks.Where(chunk => chunk.TerminalId == terminal.Id))
        {
            terminal.Append(data);
            length -= data.Length;
        }

        chunks.RemoveAll(chunk => chunk.TerminalId == terminal.Id);
    }
}
