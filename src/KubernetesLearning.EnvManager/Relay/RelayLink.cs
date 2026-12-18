using System.Threading.Channels;
using KubernetesLearning.V1;

namespace KubernetesLearning.EnvManager.Relay;

public sealed class RelayLink
{
    public const int ToHarnessCapacity = 256;
    public const int ToApiCapacity = 1024;

    private readonly Lock gate = new();
    private bool harnessAttached;
    private ApiAttachment? api;
    private bool apiSeen;
    private long dropped;

    public RelayLink(bool apiSeen)
    {
        this.apiSeen = apiSeen;
        ToHarness = Channel.CreateBounded<HarnessFrame>(
            new BoundedChannelOptions(ToHarnessCapacity) { FullMode = BoundedChannelFullMode.Wait });
        ToApi = Channel.CreateBounded<HarnessFrame>(
            new BoundedChannelOptions(ToApiCapacity) { FullMode = BoundedChannelFullMode.DropOldest },
            _ => Interlocked.Increment(ref dropped));
    }

    public Channel<HarnessFrame> ToHarness { get; }

    public Channel<HarnessFrame> ToApi { get; }

    public bool TryAttachHarness()
    {
        lock (gate)
        {
            if (harnessAttached)
            {
                return false;
            }

            harnessAttached = true;
            return true;
        }
    }

    public void DetachHarness()
    {
        lock (gate)
        {
            harnessAttached = false;
        }
    }

    public ApiAttachment AttachApi()
    {
        lock (gate)
        {
            var attachment = new ApiAttachment(api?.Stopped ?? Task.CompletedTask, apiSeen);
            api?.Replace();
            api = attachment;
            apiSeen = true;
            return attachment;
        }
    }

    public void DetachApi(ApiAttachment attachment)
    {
        lock (gate)
        {
            if (api == attachment)
            {
                api = null;
            }
        }
    }

    public long TakeDropped() => Interlocked.Exchange(ref dropped, 0);
}
