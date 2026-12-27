using FinanceBuddy.Cli;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

try
{
    if (args is ["mcp"])
    {
        await Mcp.RunAsync(ApiClient.FromEnvironment(Environment.GetEnvironmentVariable), stop.Token);
        return 0;
    }

    return await Commands.RunAsync(
        args, () => ApiClient.FromEnvironment(Environment.GetEnvironmentVariable), Console.In, Console.Out, Console.Error, stop.Token);
}
catch (CliException error)
{
    await Console.Error.WriteLineAsync(error.Message);
    return 1;
}
catch (OperationCanceledException) when (stop.IsCancellationRequested)
{
    return 130;
}
