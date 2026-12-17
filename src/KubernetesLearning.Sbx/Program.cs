using KubernetesLearning.Sbx.Cli;

using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, press) =>
{
    press.Cancel = true;
    stopping.Cancel();
};

return await SbxCli.RunAsync(args, Console.Out, Console.Error, stopping.Token);
