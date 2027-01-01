using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace PatBaumgartner.Clapper.Core.Runtime;

/// <summary>Outcome of running an external process.</summary>
/// <param name="ExitCode">Process exit code, or -1 when the process was killed.</param>
/// <param name="StdOut">Captured standard output.</param>
/// <param name="StdErr">Captured standard error.</param>
/// <param name="TimedOut">True when the process was killed because it exceeded its timeout.</param>
public readonly record struct ProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut)
{
    public bool Success => ExitCode == 0 && !TimedOut;
}

/// <summary>Runs external processes (ffmpeg, ffprobe, whisper) in a testable way.</summary>
public interface IProcessRunner
{
    /// <summary>Runs a process to completion.</summary>
    /// <param name="fileName">Executable name or path.</param>
    /// <param name="arguments">Arguments, passed without a shell.</param>
    /// <param name="timeout">Kills the process after this long; null waits forever.</param>
    /// <param name="workingDirectory">Working directory, or null for the current one.</param>
    /// <param name="onOutputLine">Called for every line on standard output while the process runs.</param>
    /// <param name="cancellationToken">Kills the process and throws <see cref="OperationCanceledException"/>.</param>
    ProcessResult Run(
        string fileName,
        IEnumerable<string> arguments,
        TimeSpan? timeout = null,
        string? workingDirectory = null,
        Action<string>? onOutputLine = null,
        CancellationToken cancellationToken = default);
}

/// <summary>Default <see cref="IProcessRunner"/> backed by <see cref="Process"/>.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    public ProcessResult Run(
        string fileName,
        IEnumerable<string> arguments,
        TimeSpan? timeout = null,
        string? workingDirectory = null,
        Action<string>? onOutputLine = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var process = new Process { StartInfo = CreateStartInfo(fileName, arguments, workingDirectory) };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null)
            {
                return;
            }

            stdout.AppendLine(e.Data);
            onOutputLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        StartOrExplain(process);
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var killOnCancel = cancellationToken.Register(() => KillTree(process));

        var timedOut = false;
        if (timeout is { } limit && !process.WaitForExit(limit))
        {
            timedOut = true;
            KillTree(process);
        }

        process.WaitForExit(); // flush the async output readers
        cancellationToken.ThrowIfCancellationRequested();
        return new ProcessResult(process.ExitCode, stdout.ToString(), stderr.ToString(), timedOut);
    }

    /// <summary>
    /// Start info for a hidden child process with every stream redirected. Standard input is
    /// redirected too, on purpose: a child that inherits it would eat the MCP server's own input.
    /// Output is UTF-8 because ffmpeg writes device names that way, whatever the console code page is.
    /// </summary>
    internal static ProcessStartInfo CreateStartInfo(string fileName, IEnumerable<string> arguments, string? workingDirectory = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory ?? string.Empty,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }

    /// <summary>Starts the process; a missing executable becomes a message that says how to fix it.</summary>
    internal static void StartOrExplain(Process process)
    {
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(ToolLocator.MissingToolMessage(process.StartInfo.FileName), ex);
        }
    }

    internal static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }
}
