namespace KubernetesLearning.Shared;

internal static class Attempt
{
    public static Exception? Run<T>(Action work)
        where T : Exception =>
        Run(work, failure => failure is T);

    public static Exception? Run<T1, T2>(Action work)
        where T1 : Exception
        where T2 : Exception =>
        Run(work, failure => failure is T1 or T2);

    public static Exception? Run<T1, T2, T3>(Action work)
        where T1 : Exception
        where T2 : Exception
        where T3 : Exception =>
        Run(work, failure => failure is T1 or T2 or T3);

    public static Task<Exception?> RunAsync<T>(Func<Task> work)
        where T : Exception =>
        RunAsync(work, failure => failure is T);

    public static Task<Exception?> RunAsync<T1, T2>(Func<Task> work)
        where T1 : Exception
        where T2 : Exception =>
        RunAsync(work, failure => failure is T1 or T2);

    public static Task<Exception?> RunAsync<T1, T2, T3>(Func<Task> work)
        where T1 : Exception
        where T2 : Exception
        where T3 : Exception =>
        RunAsync(work, failure => failure is T1 or T2 or T3);

    public static Task<Exception?> RunAsync<T1, T2, T3, T4>(Func<Task> work)
        where T1 : Exception
        where T2 : Exception
        where T3 : Exception
        where T4 : Exception =>
        RunAsync(work, failure => failure is T1 or T2 or T3 or T4);

    public static async Task<bool> UnlessCancelledAsync(Func<Task> work, CancellationToken cancellationToken) =>
        await RunAsync(
            work,
            failure => failure is OperationCanceledException && cancellationToken.IsCancellationRequested)
            .ConfigureAwait(false) is null;

    private static Exception? Run(Action work, Func<Exception, bool> expected)
    {
        try
        {
            work();
            return null;
        }
        catch (Exception failure) when (expected(failure))
        {
            return failure;
        }
    }

    private static async Task<Exception?> RunAsync(Func<Task> work, Func<Exception, bool> expected)
    {
        try
        {
            await work().ConfigureAwait(false);
            return null;
        }
        catch (Exception failure) when (expected(failure))
        {
            return failure;
        }
    }
}
