using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using KubernetesLearning.Harness.Diagnostics;
using KubernetesLearning.Shared;

namespace KubernetesLearning.Harness.Watch;

public sealed class KubeWatcher<T>(string path, JsonTypeInfo<T> type, IKubeSink<T> sink, HttpClient api, TimeProvider time)
    where T : class, IKubeObject
{
    private const string Query =
        "?watch=true&sendInitialEvents=true&resourceVersionMatch=NotOlderThan&allowWatchBookmarks=true";

    private static readonly TimeSpan retryPause = TimeSpan.FromSeconds(2);

    private readonly TaskCompletionSource synced = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? lastProblem;

    public Task Synced => synced.Task;

    public async Task RunAsync(CancellationToken cancellationToken) =>
        await Attempt.UnlessCancelledAsync(
            async () =>
            {
                while (true)
                {
                    await WatchAsync(cancellationToken);
                    await Task.Delay(retryPause, time, cancellationToken);
                }
            },
            cancellationToken);

    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        string? problem = null;
        var failure = await Attempt.RunAsync<HttpRequestException, IOException, JsonException>(
            async () => problem = await ReadAsync(cancellationToken));
        if ((failure?.Message ?? problem) is { } reason && reason != lastProblem)
        {
            lastProblem = reason;
            Log.Warn($"watching {path} failed, trying again: {reason}");
        }
    }

    private async Task<string?> ReadAsync(CancellationToken cancellationToken)
    {
        using var response = await api.GetAsync($"{path}{Query}", HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return $"the API server answered {(int)response.StatusCode}";
        }

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        var changes = JsonSerializer.DeserializeAsyncEnumerable(
            body, KubeJson.Default.KubeChange, topLevelValues: true, cancellationToken);
        var initial = new Dictionary<string, T>(StringComparer.Ordinal);
        var listed = false;
        await foreach (var change in changes)
        {
            switch (change?.Type)
            {
                case "BOOKMARK" when !listed && change.Item.Deserialize(KubeJson.Default.KubeBookmark) is { EndsInitialList: true }:
                    listed = true;
                    lastProblem = null;
                    sink.Replace(initial.Values);
                    synced.TrySetResult();
                    break;
                case "ADDED" or "MODIFIED" when Read(change.Item) is { } item:
                    if (listed)
                    {
                        sink.Put(item);
                    }
                    else
                    {
                        initial[item.Metadata.Uid] = item;
                    }

                    break;
                case "DELETED" when Read(change.Item) is { } item:
                    if (listed)
                    {
                        sink.Remove(item);
                    }
                    else
                    {
                        initial.Remove(item.Metadata.Uid);
                    }

                    break;
                case "ERROR":
                    var error = change.Item.Deserialize(KubeJson.Default.KubeFailure);
                    return $"{error?.Reason}: {error?.Message}";
                default:
                    break;
            }
        }

        return listed ? null : "the stream ended before the first list did";
    }

    private T? Read(JsonElement element) =>
        element.Deserialize(type) is { Metadata: { Uid.Length: > 0, Name.Length: > 0 } } item ? item : null;
}
