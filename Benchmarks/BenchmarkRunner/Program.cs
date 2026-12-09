using System.ComponentModel;
using System.Globalization;
using BenchmarkRunner;
using BenchmarkRunner.Models;

const string UnexpectedArgumentMessage = "Unexpected argument: {0}";
const string DuplicateOptionMessage = "Option {0} can be configured once.";
const string MissingValueMessage = "Missing value for {0}.";
const string InvalidProfileMessage = "Profile must be small, medium or large.";
const string InvalidFrameworkMessage = "Framework must be xunit, nunit or mstest.";
const string InvalidModeMessage = "Mode must be skip, update or replace.";
const string InvalidTargetFrameworkMessage = "Target framework must be net8.0 or net10.0.";
const string MissingAlchemistMessage = "Unable to find alchemist, install kubuco.alchemist or input --alchemist <path>.";
const int DefaultTimeoutSeconds = 900;
const int MaxTimeoutSeconds = (int)(uint.MaxValue / 1_000);

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler cancelBenchmark = (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += cancelBenchmark;

try
{
    if (args is ["--help"] or ["-h"])
    {
        PrintUsage();

        return 0;
    }

    var options = ParseOptions(args);
    var engine = new BenchmarkEngine(options);
    
    return await engine.RunAsync(cancellation.Token);
}
catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
{
    Console.Error.WriteLine("Benchmark cancelled.");
    return 130;
}
catch (Win32Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}
catch (Exception exception) when (exception is ArgumentException or FileNotFoundException)
{
    Console.Error.WriteLine(exception.Message);
    Console.Error.WriteLine();
    
    PrintUsage();

    return 1;
}
finally
{
    Console.CancelKeyPress -= cancelBenchmark;
}

static BenchmarkOptions ParseOptions(string[] args)
{
    var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var keepFixtures = false;
    
    for (var index = 0; index < args.Length; index++)
    {
        var argument = args[index];
        
        if (!argument.StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException(string.Format(UnexpectedArgumentMessage, argument));
        }

        if (argument is "--keep-fixtures")
        {
            if (keepFixtures)
            {
                throw new ArgumentException(string.Format(DuplicateOptionMessage, "--keep-fixtures"));
            }

            keepFixtures = true;
            
            continue;
        }

        if (argument is not ("--profile" or "--alchemist" or "--framework" or "--mode"
            or "--target-framework" or "--timeout-seconds"))
        {
            throw new ArgumentException(string.Format(UnexpectedArgumentMessage, argument));
        }

        if (index + 1 >= args.Length)
        {
            throw new ArgumentException(string.Format(MissingValueMessage, argument));
        }

        if (values.ContainsKey(argument))
        {
            throw new ArgumentException(string.Format(DuplicateOptionMessage, argument));
        }

        var value = args[++index];

        if (value.StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException(string.Format(MissingValueMessage, argument));
        }

        values[argument] = value;
    }

    var profile = ParseProfile(Get(values, "--profile") ?? "small");
    var framework = ParseFramework(Get(values, "--framework") ?? "xunit");
    var mode = ParseMode(Get(values, "--mode") ?? "replace");
    var targetFramework = Get(values, "--target-framework") ?? "net8.0";
    if (targetFramework is not ("net8.0" or "net10.0"))
    {
        throw new ArgumentException(InvalidTargetFrameworkMessage);
    }

    var timeoutSeconds = DefaultTimeoutSeconds;
    var timeoutValue = Get(values, "--timeout-seconds");
    if (timeoutValue is not null &&
        (!int.TryParse(timeoutValue, NumberStyles.None, CultureInfo.InvariantCulture, out timeoutSeconds)
         || timeoutSeconds is < 1 or > MaxTimeoutSeconds))
    {
        throw new ArgumentException($"Timeout seconds must be a whole number between 1 and {MaxTimeoutSeconds}.");
    }

    var alchemist = Get(values, "--alchemist") ?? ResolveAlchemist();
    if (alchemist.Contains(Path.DirectorySeparatorChar) || alchemist.Contains(Path.AltDirectorySeparatorChar))
    {
        alchemist = Path.GetFullPath(alchemist);
    }

    return new BenchmarkOptions(profile,
        alchemist,
        framework,
        mode,
        targetFramework,
        timeoutSeconds,
        keepFixtures);
}

static string? Get(Dictionary<string, string> values, string key) =>
    values.GetValueOrDefault(key);

static BenchmarkProfile ParseProfile(string value) =>
    value.ToLowerInvariant() switch
    {
        "small" => BenchmarkProfile.Small,
        "medium" => BenchmarkProfile.Medium,
        "large" => BenchmarkProfile.Large,
        _ => throw new ArgumentException(InvalidProfileMessage)
    };

static UnitTestFramework ParseFramework(string value) =>
    value.ToLowerInvariant() switch
    {
        "xunit" => UnitTestFramework.XUnit,
        "nunit" => UnitTestFramework.NUnit,
        "mstest" => UnitTestFramework.MSTest,
        _ => throw new ArgumentException(InvalidFrameworkMessage)
    };

static RegenerationMode ParseMode(string value) =>
    value.ToLowerInvariant() switch
    {
        "skip" => RegenerationMode.Skip,
        "update" => RegenerationMode.Update,
        "replace" => RegenerationMode.Replace,
        _ => throw new ArgumentException(InvalidModeMessage)
    };

static string ResolveAlchemist()
{
    var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
    
    foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
    {
        var candidate = Path.Combine(directory, AlchemistFileName());
        
        if (File.Exists(candidate)) return candidate;
    }

    var globalTool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".dotnet",
        "tools",
        AlchemistFileName());
    
    return File.Exists(globalTool) 
        ? globalTool 
        : throw new FileNotFoundException(MissingAlchemistMessage);
}

static string AlchemistFileName() =>
    OperatingSystem.IsWindows() ? "alchemist.exe" : "alchemist";

static void PrintUsage()
{
    Console.WriteLine("""
        Usage:
          scripts/RunBenchmarks.sh [options]

        Options:
          --profile <small|medium|large>      Benchmark size, defaults to small.
          --framework <xunit|nunit|mstest>    Test framework, defaults to xunit.
          --mode <skip|update|replace>        Regeneration mode, defaults to replace.
          --target-framework <net8.0|net10.0> Target framework for the fixture, defaults to net8.0.
          --timeout-seconds <seconds>         Alchemist time limit, defaults to 900 seconds.
          --alchemist <path-or-command>       Alchemist executable, defaults to path lookup.
          --keep-fixtures                     Keep benchmark projects.
          --help                              Show this help text.

        """);
}
