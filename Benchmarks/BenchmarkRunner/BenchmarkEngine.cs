using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BenchmarkRunner.Models;

namespace BenchmarkRunner;

internal sealed class BenchmarkEngine(BenchmarkOptions options)
{
    private const int VersionTimeoutSeconds = 30;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var fixtureRoot = Directory.CreateTempSubdirectory("alchemist-benchmarks-").FullName;

        try
        {
            var startedAt = DateTimeOffset.UtcNow;
            var workload = CreateWorkload(options, startedAt);
            Console.WriteLine(workload.Scenario);

            var workingDirectory = Path.Combine(fixtureRoot, workload.Scenario);
            var solution = FixtureGenerator.Create(workingDirectory,
                workload.ProjectCount,
                workload.MethodCount,
                options.TargetFramework);

            var report = new BenchmarkReport
            {
                StartedAt = startedAt,
                CompletedAt = startedAt,
                Profile = options.Profile,
                TargetFramework = options.TargetFramework,
                AlchemistVersion = await ReadVersionAsync(options.AlchemistCommand, workingDirectory, cancellationToken),
                DotnetVersion = await ReadVersionAsync("dotnet", workingDirectory, cancellationToken),
                RunnerRuntime = RuntimeInformation.FrameworkDescription,
                Results = []
            };

            var process = await RunAlchemistAsync(solution,
                workload.Framework,
                workload.Mode,
                workload.Labels,
                cancellationToken);

            if (process.TimedOut)
            {
                Console.Error.WriteLine($"Alchemist exceeded the {options.TimeoutSeconds}-second time limit.");
            }
            else if (process.ExitCode != 0)
            {
                Console.Error.WriteLine($"Alchemist exited with code {process.ExitCode}.");
                if (!string.IsNullOrWhiteSpace(process.StandardOutput)) Console.Error.WriteLine(process.StandardOutput.TrimEnd());
                if (!string.IsNullOrWhiteSpace(process.StandardError)) Console.Error.WriteLine(process.StandardError.TrimEnd());
            }

            report.Results.Add(CreateResult(workload, process));
            report.CompletedAt = DateTimeOffset.UtcNow;
            await WriteReportAsync(report, cancellationToken);

            return process.ExitCode;
        }
        finally
        {
            if (options.KeepFixtures) Console.WriteLine($"Fixtures retained at {fixtureRoot}.");
            else if (Directory.Exists(fixtureRoot)) Directory.Delete(fixtureRoot, recursive: true);
        }
    }

    private Task<ProcessResult> RunAlchemistAsync(string solution,
        UnitTestFramework framework,
        RegenerationMode mode,
        bool labels,
        CancellationToken cancellationToken) =>
            ProcessRunner.RunAsync(options.AlchemistCommand,
                [
                    "--solution", solution,
                    "--framework", FormatFramework(framework),
                    "--regeneration.mode", FormatMode(mode),
                    "--regeneration.labels", labels.ToString().ToLowerInvariant()
                ],
                Path.GetDirectoryName(solution)!,
                options.TimeoutSeconds,
                cancellationToken);

    private static BenchmarkResult CreateResult(Workload workload, ProcessResult process)
            => new()
            {
                Scenario = workload.Scenario,
                Framework = workload.Framework,
                Mode = workload.Mode,
                Labels = workload.Labels,
                ProjectCount = workload.ProjectCount,
                MethodCount = workload.MethodCount,
                ElapsedMilliseconds = process.Elapsed.TotalMilliseconds,
                MethodsPerSecond = process.ExitCode != 0 || process.Elapsed <= TimeSpan.Zero
                    ? 0 
                    : workload.MethodCount / process.Elapsed.TotalSeconds,
                ExitCode = process.ExitCode,
                TimedOut = process.TimedOut
            };

    private async Task WriteReportAsync(BenchmarkReport report, CancellationToken cancellationToken)
    {
        var date = FormatDate(report.StartedAt);
        var outputDirectory = Path.GetFullPath(Path.Combine("Benchmarks", 
            "Results", 
            date));
        
        var stem = $"benchmark-{report.Results[0].Scenario}";
        var jsonPath = Path.Combine(outputDirectory, $"{stem}.json");
        var csvPath = Path.Combine(outputDirectory, $"{stem}.csv");

        Directory.CreateDirectory(outputDirectory);
        
        await File.WriteAllTextAsync(jsonPath, 
            JsonSerializer.Serialize(report, JsonOptions), 
            cancellationToken);
        
        await File.WriteAllTextAsync(csvPath, CreateCsv(report), cancellationToken);

        Console.WriteLine();
        Console.WriteLine($"Results: {outputDirectory}");
        Console.WriteLine($"JSON: {jsonPath}");
        Console.WriteLine($"CSV:  {csvPath}");
        Console.WriteLine($"Completed {report.Results.Count} workloads.");
    }

    private static string CreateCsv(BenchmarkReport report)
    {
        var csv = new StringBuilder();
        
        csv.AppendLine("scenario,framework,mode,labels,projects,methods,elapsedMilliseconds,methodsPerSecond,exitCode," +
            "targetFramework,dotnetVersion,runnerRuntime,alchemistVersion,timedOut");

        foreach (var result in report.Results)
        {
            csv.AppendLine(string.Join(",",
                Escape(result.Scenario),
                Escape(FormatFramework(result.Framework)),
                Escape(FormatMode(result.Mode)),
                result.Labels,
                result.ProjectCount,
                result.MethodCount,
                Format(result.ElapsedMilliseconds),
                Format(result.MethodsPerSecond),
                result.ExitCode,
                Escape(report.TargetFramework),
                Escape(report.DotnetVersion),
                Escape(report.RunnerRuntime),
                Escape(report.AlchemistVersion),
                result.TimedOut));
        }

        return csv.ToString();
    }

    private static Workload CreateWorkload(BenchmarkOptions options, DateTimeOffset startedAt)
    {
        var (projects, methods) = ProfileSize(options.Profile);
        var scenario = $"{FormatProfile(options.Profile)}-{options.TargetFramework}-{FormatTimestamp(startedAt)}-{Environment.ProcessId}";

        return new Workload(scenario,
            options.Framework,
            options.Mode,
            true,
            projects,
            methods);
    }

    private static (int Projects, int Methods) ProfileSize(BenchmarkProfile profile) =>
        profile switch
        {
            BenchmarkProfile.Small => (1, 100),
            BenchmarkProfile.Medium => (10, 1_000),
            BenchmarkProfile.Large => (100, 10_000),
            _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Unknown benchmark profile.")
        };

    private static async Task<string> ReadVersionAsync(string command,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await ProcessRunner.RunAsync(command, 
                ["--version"], 
                workingDirectory,
                VersionTimeoutSeconds,
                cancellationToken);
            if (result.TimedOut) return "Unavailable: version command timed out.";

            var version = result.StandardOutput.Trim();

            if (version.Length == 0) version = result.StandardError.Trim();

            return result.ExitCode == 0 
                ? version 
                : $"Unavailable: {Trim(version)}";
        }
        
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return $"Unavailable: {exception.Message}";
        }
    }

    private static string Escape(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;

    private static string Format(double value) =>
        value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string FormatProfile(BenchmarkProfile profile) =>
        profile.ToString().ToLowerInvariant();

    private static string FormatTimestamp(DateTimeOffset value) =>
        value.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);

    private static string FormatDate(DateTimeOffset value) =>
        value.ToString("ddMMyyyy", CultureInfo.InvariantCulture);

    private static string FormatFramework(UnitTestFramework framework) =>
        framework switch
        {
            UnitTestFramework.XUnit => "xUnit",
            UnitTestFramework.NUnit => "NUnit",
            UnitTestFramework.MSTest => "MSTest",
            _ => throw new ArgumentOutOfRangeException(nameof(framework), framework, "Unknown test framework.")
        };

    private static string FormatMode(RegenerationMode mode) =>
        mode switch
        {
            RegenerationMode.Skip => "Skip",
            RegenerationMode.Update => "Update",
            RegenerationMode.Replace => "Replace",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown regeneration mode.")
        };

    private static string Trim(string value) =>
        value.Length <= 4_000 ? value : value[..4_000];

    private sealed record Workload(string Scenario,
        UnitTestFramework Framework,
        RegenerationMode Mode,
        bool Labels,
        int ProjectCount,
        int MethodCount);
}
