using System.Diagnostics;
using System.Text;
using ClipboardPal.Platform.Ocr;

namespace ClipboardPal.Tests;

public sealed class OcrWorkerOutputTests
{
    private static readonly TimeSpan WorkerDeadline = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AssertionDeadline = TimeSpan.FromSeconds(15);

    /// <summary>Accepts exactly the UTF-16 limit on either pipe, even when its UTF-8 bytes exceed that limit.</summary>
    [Theory]
    [InlineData(false, OcrProcess.StandardOutputLimit)]
    [InlineData(true, OcrProcess.StandardErrorLimit)]
    public async Task OutputAtTheLimitIsReturned(bool standardError, int limit)
    {
        var result = await OcrProcess.RunAsync(CreateOutputWorker(standardError, limit, overflow: false),
            input: null, WorkerDeadline, default).WaitAsync(AssertionDeadline);

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        var output = standardError ? result.StdErr : result.StdOut;
        Assert.Equal(limit, output.Length);
        Assert.Equal('é', output[0]);
        Assert.Equal('é', output[^1]);
        Assert.Empty(standardError ? result.StdOut : result.StdErr);
    }

    /// <summary>Rejects one extra unit on either pipe while the child is still waiting for input.</summary>
    [Theory]
    [InlineData(false, OcrProcess.StandardOutputLimit)]
    [InlineData(true, OcrProcess.StandardErrorLimit)]
    public async Task OutputAboveTheLimitFailsBeforeTheWorkerDeadline(bool standardError, int limit)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => OcrProcess.RunAsync(
            CreateOutputWorker(standardError, limit, overflow: true), input: null, WorkerDeadline, default)
            .WaitAsync(AssertionDeadline));

        Assert.Equal("OCR worker output exceeded its limit.", error.Message);
    }

    /// <summary>Reports a local deadline as an empty timeout result while the child is blocked.</summary>
    [Fact]
    public async Task LocalDeadlineReturnsATimeout()
    {
        var worker = CreateWorker("printf partial; read -r line", "[Console]::Out.Write('partial'); [void][Console]::In.ReadLine()");
        var result = await OcrProcess.RunAsync(worker, input: null, TimeSpan.FromMilliseconds(500), default)
            .WaitAsync(AssertionDeadline);

        Assert.Equal(new OcrProcessResult(-1, string.Empty, string.Empty, true), result);
    }

    /// <summary>Propagates caller cancellation after the child has started and verifies process exit.</summary>
    [Fact]
    public async Task CallerCancellationStopsTheRunningWorker()
    {
        var directory = Directory.CreateTempSubdirectory("clipboardpal-ocr-worker-");
        var pidPath = Path.Combine(directory.FullName, "pid");
        var worker = CreateWorker(
            """printf '%s' "$$" > "$CLIPBOARDPAL_OCR_TEST_PID"; read -r line""",
            "[IO.File]::WriteAllText($env:CLIPBOARDPAL_OCR_TEST_PID, [string]$PID); [void][Console]::In.ReadLine()");
        worker.Environment["CLIPBOARDPAL_OCR_TEST_PID"] = pidPath;
        using var cancellation = new CancellationTokenSource();
        using var readiness = new CancellationTokenSource(AssertionDeadline);
        var run = OcrProcess.RunAsync(worker, input: null, WorkerDeadline, cancellation.Token);
        try
        {
            var pid = await ReadWorkerPidAsync(pidPath, readiness.Token);
            using var child = Process.GetProcessById(pid);
            cancellation.Cancel();
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(AssertionDeadline));

            Assert.Equal(cancellation.Token, error.CancellationToken);
            await child.WaitForExitAsync().WaitAsync(AssertionDeadline);
        }
        finally
        {
            cancellation.Cancel();
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Waits for the worker to write its process ID to the fixture's temporary file.</summary>
    private static async Task<int> ReadWorkerPidAsync(string path, CancellationToken token)
    {
        while (true)
        {
            if (File.Exists(path))
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(file);
                if (int.TryParse(await reader.ReadToEndAsync(token), out var pid))
                {
                    return pid;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(20), token);
        }
    }

    /// <summary>Builds a worker that writes the requested number of UTF-16 units in blocks of 4096.</summary>
    private static ProcessStartInfo CreateOutputWorker(bool standardError, int limit, bool overflow)
    {
        const int blockSize = 4096;
        var redirect = standardError ? " >&2" : string.Empty;
        var consoleStream = standardError ? "Error" : "Out";
        var shellTail = overflow ? $"printf x{redirect}; read -r line" : string.Empty;
        var powershellTail = overflow ? $"[Console]::{consoleStream}.Write('x'); [void][Console]::In.ReadLine()" : string.Empty;
        return CreateWorker($$"""
            block=$(printf '\303\251')
            n=0
            while [ "$n" -lt 12 ]; do
                block=$block$block
                n=$((n + 1))
            done
            n=0
            while [ "$n" -lt {{limit / blockSize}} ]; do
                printf '%s' "$block"{{redirect}}
                n=$((n + 1))
            done
            {{shellTail}}
            """, $$"""
            $block = ([string][char]0xE9) * {{blockSize}}
            for ($n = 0; $n -lt {{limit / blockSize}}; $n++) {
                [Console]::{{consoleStream}}.Write($block)
            }
            {{powershellTail}}
            """);
    }

    /// <summary>Starts a fixture through the operating system shell with UTF-8 redirected pipes.</summary>
    private static ProcessStartInfo CreateWorker(string shellScript, string powershellScript)
    {
        var start = new ProcessStartInfo
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (OperatingSystem.IsWindows())
        {
            start.FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            var script = "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)\n" + powershellScript;
            start.ArgumentList.Add("-NoProfile");
            start.ArgumentList.Add("-NonInteractive");
            start.ArgumentList.Add("-EncodedCommand");
            start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        }
        else
        {
            start.FileName = "/bin/sh";
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add(shellScript);
        }

        return start;
    }
}
