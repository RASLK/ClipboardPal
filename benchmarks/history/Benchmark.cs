using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Benchmarks.History;

internal sealed class BenchmarkFailure : Exception
{
    /// <summary>Creates a benchmark error with a message that cannot expose fixture paths or data.</summary>
    public BenchmarkFailure(string message) : base(message) { }
}

internal static class Benchmark
{
    private const int WriteSamples = 7;
    private const int ColdSamples = 5;
    private const string RootVariable = "CLIPBOARDPAL_HISTORY_BENCH_ROOT";
    private const string Marker = ".clipboardpal-history-benchmark";
    private const string DatabaseName = "history.sqlite";

    /// <summary>Runs a benchmark of 10,000 to 100,000 clips or serves an internal cold-reader child.</summary>
    public static async Task<int> Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            if (args is ["cold", var backend, var expectedCount])
            {
                await ReadInChild(backend, int.Parse(expectedCount, CultureInfo.InvariantCulture));
                return 0;
            }

            var count = 10_000;
            Require(args.Length == 0 || (args.Length == 1 && int.TryParse(args[0], out count) &&
                count is >= 10_000 and <= 100_000), "Supply one integer between 10000 and 100000.");

            var root = Directory.CreateTempSubdirectory("clipboardpal-history-");
            try
            {
                File.WriteAllText(Path.Combine(root.FullName, Marker), "");
                SetProfile(root.FullName);
                await Run(root.FullName, count);
            }
            finally
            {
                root.Delete(recursive: true);
                Require(!Directory.Exists(root.FullName), "Temporary fixture removal failed.");
            }
            return 0;
        }
        catch (BenchmarkFailure error)
        {
            Console.Error.WriteLine(error.Message);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Benchmark failed ({error.GetType().Name}).");
        }
        return 1;
    }

    /// <summary>Uses the synthetic subdirectory before any access to the application's static path configuration.</summary>
    private static void SetProfile(string root)
    {
        var profile = Path.Combine(root, "json");
        Environment.SetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR", profile);
        Require(AppDataPaths.Root == profile, "Synthetic history profile was not selected.");
    }

    /// <summary>Seeds both stores, measures paired operations and validates their final states after reopening.</summary>
    private static async Task Run(string root, int count)
    {
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription}; {RuntimeInformation.OSArchitecture}; " +
            $"SQLite {SqliteHistory.Version}; {count} clips.");
        var json = new HistoryStore();
        Require((await json.LoadAsync()).Count == 0, "The synthetic profile was not empty.");
        var items = Fixture.Create(count, json.ImagesDirectory);
        var database = Path.Combine(root, DatabaseName);
        var position = count / 2 + 1;
        var changed = items[position];
        await json.SaveAsync(items);

        var walBytes = 0L;
        using (var sqlite = new SqliteHistory(database))
        {
            sqlite.Replace(items);
            await MeasureWrites("Full snapshot", "Snapshot marker", json, items, changed,
                () => sqlite.Replace(items), () => walBytes = Math.Max(walBytes, FileBytes(database + "-wal")));
            Fixture.Verify(items, await new HistoryStore().LoadAsync());
            Fixture.Verify(items, sqlite.Load());

            await MeasureWrites("One title edit", "Single edit marker", json, items, changed,
                () => sqlite.Update(changed), () => walBytes = Math.Max(walBytes, FileBytes(database + "-wal")));
        }

        using (var reopened = new SqliteHistory(database, readOnly: true))
        {
            reopened.VerifyIntegrity();
            var reopenedJson = await new HistoryStore().LoadAsync();
            Fixture.Verify(items, reopenedJson);
            Fixture.Verify(items, reopened.Load());
            var queryCount = Fixture.VerifySearch(reopenedJson, reopened, position);
            Console.WriteLine($"Round-trip verified after both workloads; {queryCount} literal search cases passed.");
        }

        var primary = AppDataPaths.HistoryFile;
        var backup = Path.Combine(AppDataPaths.BackupsDirectory, "history-last-good.json");
        using (var primaryStream = File.OpenRead(primary))
        using (var backupStream = File.OpenRead(backup))
        {
            Require(SHA256.HashData(primaryStream).AsSpan().SequenceEqual(SHA256.HashData(backupStream)),
                "JSON recovery copy differs from the primary.");
        }
        Console.WriteLine($"Bytes: JSON {FileBytes(primary)}, recovery {FileBytes(backup)}, " +
            $"SQLite {FileBytes(database)}, largest sampled WAL {walBytes}.");

        var jsonCold = new double[ColdSamples];
        var sqliteCold = new double[ColdSamples];
        for (var iteration = 0; iteration < ColdSamples; iteration++)
        {
            if (iteration % 2 == 0)
            {
                jsonCold[iteration] = await StartColdReader(root, "json", count);
                sqliteCold[iteration] = await StartColdReader(root, "sqlite", count);
            }
            else
            {
                sqliteCold[iteration] = await StartColdReader(root, "sqlite", count);
                jsonCold[iteration] = await StartColdReader(root, "json", count);
            }
        }
        PrintSamples("Cold full load", jsonCold, sqliteCold);
    }

    /// <summary>Alternates backend order and records seven writes after a discarded warm-up per backend.</summary>
    private static async Task MeasureWrites(string operation, string titlePrefix, HistoryStore json,
        IReadOnlyList<ClipItem> items, ClipItem changed, Action sqliteWrite, Action afterSqlite)
    {
        var jsonTimes = new double[WriteSamples];
        var sqliteTimes = new double[WriteSamples];
        for (var iteration = 0; iteration <= WriteSamples; iteration++)
        {
            changed.Title = $"{titlePrefix} {iteration}";
            double jsonTime;
            double sqliteTime;
            if (iteration % 2 == 0)
            {
                jsonTime = await TimeJsonWrite(json, items);
                sqliteTime = TimeSqliteWrite(sqliteWrite, afterSqlite);
            }
            else
            {
                sqliteTime = TimeSqliteWrite(sqliteWrite, afterSqlite);
                jsonTime = await TimeJsonWrite(json, items);
            }
            if (iteration > 0)
            {
                jsonTimes[iteration - 1] = jsonTime;
                sqliteTimes[iteration - 1] = sqliteTime;
            }
        }
        PrintSamples(operation, jsonTimes, sqliteTimes);
    }

    /// <summary>Measures the actual JSON store's acknowledged save duration.</summary>
    private static async Task<double> TimeJsonWrite(HistoryStore json, IReadOnlyList<ClipItem> items)
    {
        var start = Stopwatch.GetTimestamp();
        await json.SaveAsync(items);
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }

    /// <summary>Measures one synchronous SQLite commit and collects the WAL size outside the timed interval.</summary>
    private static double TimeSqliteWrite(Action write, Action after)
    {
        var start = Stopwatch.GetTimestamp();
        write();
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        after();
        return elapsed;
    }

    /// <summary>Starts a fresh runtime and bounds the lifetime of the read-only subprocess.</summary>
    private static async Task<double> StartColdReader(string root, string backend, int count)
    {
        var executable = Environment.ProcessPath ?? throw new BenchmarkFailure("Missing .NET process path.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(typeof(Benchmark).Assembly.Location);
        start.ArgumentList.Add("cold");
        start.ArgumentList.Add(backend);
        start.ArgumentList.Add(count.ToString(CultureInfo.InvariantCulture));
        start.Environment[RootVariable] = root;
        using var child = Process.Start(start) ?? throw new BenchmarkFailure("Could not start the cold reader.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var output = child.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = child.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await child.WaitForExitAsync(timeout.Token);
            var result = await output;
            var error = await errors;
            var elapsed = 0d;
            Require(child.ExitCode == 0 && error.Length == 0 &&
                double.TryParse(result, NumberStyles.Float, CultureInfo.InvariantCulture, out elapsed) &&
                double.IsFinite(elapsed) && elapsed > 0, "Cold reader failed.");
            return elapsed;
        }
        catch (OperationCanceledException)
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync();
            }
            throw new BenchmarkFailure("Cold reader exceeded 60 seconds.");
        }
    }

    /// <summary>Times the first open and full materialization in a new process with a private fixture.</summary>
    private static async Task ReadInChild(string backend, int count)
    {
        var root = Environment.GetEnvironmentVariable(RootVariable);
        if (root is null || !File.Exists(Path.Combine(root, Marker)))
        {
            throw new BenchmarkFailure("Cold reader requires an active temporary fixture.");
        }
        SetProfile(root);
        IReadOnlyList<ClipItem> items;
        var start = Stopwatch.GetTimestamp();
        switch (backend)
        {
            case "json":
                items = await new HistoryStore().LoadAsync();
                break;
            case "sqlite":
                using (var sqlite = new SqliteHistory(Path.Combine(root, DatabaseName), readOnly: true))
                {
                    items = sqlite.Load();
                }
                break;
            default:
                throw new BenchmarkFailure("Unknown cold reader backend.");
        }
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Require(items.Count == count, "Cold reader lost clips.");
        Console.WriteLine(elapsed.ToString("R", CultureInfo.InvariantCulture));
    }

    /// <summary>Returns the current length of a synthetic file, or zero when no sidecar exists.</summary>
    private static long FileBytes(string path)
    {
        var file = new FileInfo(path);
        return file.Exists ? file.Length : 0;
    }

    /// <summary>Reports medians and observed ranges without overstating tail estimates from small samples.</summary>
    private static void PrintSamples(string label, double[] json, double[] sqlite)
    {
        Array.Sort(json);
        Array.Sort(sqlite);
        Console.WriteLine($"{label} (n={json.Length}) ms: " +
            $"JSON {json[json.Length / 2]:F3} [{json[0]:F3}, {json[^1]:F3}]; " +
            $"SQLite {sqlite[sqlite.Length / 2]:F3} [{sqlite[0]:F3}, {sqlite[^1]:F3}].");
    }

    /// <summary>Reports a failed fixture or measurement invariant without emitting underlying data.</summary>
    public static void Require(bool expected, string message)
    {
        if (!expected)
        {
            throw new BenchmarkFailure(message);
        }
    }
}
