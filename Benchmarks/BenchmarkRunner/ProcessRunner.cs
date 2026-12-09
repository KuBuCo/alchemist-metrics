using System.Diagnostics;

namespace BenchmarkRunner;

internal static class ProcessRunner
{
    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        int timeoutSeconds,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        using var process = new Process { StartInfo = startInfo };
        deadline.Token.ThrowIfCancellationRequested();
        var stopwatch = Stopwatch.StartNew();
        process.Start();

        try
        {
            var standardOutputTask = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var standardErrorTask = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            stopwatch.Stop();

            await Task.WhenAll(standardOutputTask, standardErrorTask).WaitAsync(deadline.Token);

            return new ProcessResult(process.ExitCode,
                stopwatch.Elapsed,
                await standardOutputTask,
                await standardErrorTask,
                TimedOut: false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProcessResult(124, stopwatch.Elapsed, string.Empty, string.Empty, TimedOut: true);
        }
        finally
        {
            if (!process.HasExited)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The process exited before it could be stopped.
                }
            }
        }
    }
}

internal sealed record ProcessResult(
    int ExitCode,
    TimeSpan Elapsed,
    string StandardOutput,
    string StandardError,
    bool TimedOut);
