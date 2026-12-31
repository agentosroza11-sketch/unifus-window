using System.Diagnostics;
using System.Text;

namespace Unifus.Core.Engines;

public sealed record ProcessExecutionResult(int ExitCode, string StdOut, string StdErr);

public static class ProcessRunner
{
    public static async Task<ProcessExecutionResult> RunAsync(
        string fileName,
        string arguments,
        string? stdinInput = null,
        Action<string>? onOutputLine = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            throw new ArgumentException("Executable file name is required.", nameof(fileName));

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments ?? string.Empty,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdinInput is not null
        };

        using var proc = new Process { StartInfo = psi };
        var stdOut = new StringBuilder();
        var stdErr = new StringBuilder();
        var outLock = new object();
        var errLock = new object();
        var outComplete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errComplete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                outComplete.TrySetResult();
            }
            else
            {
                lock (outLock) stdOut.AppendLine(e.Data);
                onOutputLine?.Invoke(e.Data);
            }
        };
        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                errComplete.TrySetResult();
            }
            else
            {
                lock (errLock) stdErr.AppendLine(e.Data);
                onOutputLine?.Invoke(e.Data);
            }
        };

        if (!proc.Start())
            throw new InvalidOperationException($"Failed to launch '{fileName}'.");

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        if (stdinInput is not null)
        {
            await proc.StandardInput.WriteAsync(stdinInput.AsMemory(), ct);
            await proc.StandardInput.FlushAsync(ct);
            proc.StandardInput.Close();
        }

        try
        {
            await proc.WaitForExitAsync(ct);
            await Task.WhenAll(outComplete.Task, errComplete.Task);
        }
        catch (OperationCanceledException)
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            throw;
        }

        string outText;
        string errText;
        lock (outLock) outText = stdOut.ToString();
        lock (errLock) errText = stdErr.ToString();

        return new ProcessExecutionResult(proc.ExitCode, outText, errText);
    }

    public static string? FindToolOnPath(params string[] candidateNames)
    {
        if (candidateNames is null || candidateNames.Length == 0) return null;

        string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var dirs = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();

        // Also check common 7-Zip install locations on Windows
        dirs.Add(@"C:\Program Files\7-Zip");
        dirs.Add(@"C:\Program Files (x86)\7-Zip");
        dirs.Add(Path.Combine(AppContext.BaseDirectory, "Tools"));

        foreach (string name in candidateNames)
        {
            if (string.IsNullOrWhiteSpace(name)) continue;
            foreach (string dir in dirs)
            {
                try
                {
                    string full = Path.Combine(dir.Trim(), name);
                    if (File.Exists(full)) return full;
                }
                catch { }
            }
        }
        return null;
    }
}
