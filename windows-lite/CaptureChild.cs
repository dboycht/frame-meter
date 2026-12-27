using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal delegate ICaptureChild StartCapture(string target, Action<string> line, Action<string> error);

internal interface ICaptureChild
{
    bool HasExited { get; }
    bool Stop();
}

internal sealed class CaptureChild : ICaptureChild
{
    readonly Process process;
    readonly string session;
    readonly string binary;

    CaptureChild(Process process, string session, string binary)
    {
        this.process = process;
        this.session = session;
        this.binary = binary;
    }

    internal static bool TargetExists(string target)
    {
        try {
            Process[] matches = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target));
            try { return matches.Length > 0; }
            finally { foreach (var match in matches) match.Dispose(); }
        } catch (Win32Exception) {
            // If enumeration is unavailable, let PresentMon attempt the capture.
            return true;
        }
    }

    internal static bool ProcessError(Exception error)
    {
        return error is Win32Exception || error is InvalidOperationException || error is IOException ||
            error is UnauthorizedAccessException || error is System.Security.SecurityException;
    }

    static ProcessStartInfo Command(string binary, string arguments, bool redirect)
    {
        return new ProcessStartInfo(binary, arguments) {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardOutput = redirect, RedirectStandardError = redirect
        };
    }

    internal static ICaptureChild Start(string binary, string target, Action<string> line, Action<string> error)
    {
        if (target != null && !FrameCapture.ValidTarget(target)) throw new InvalidOperationException("无效的采集目标。");
        string session = "FrameMeterLite-" + Guid.NewGuid().ToString("N");
        string filter = target == null ? "" : " --process_name \"" + target + "\"";
        var process = new Process {
            StartInfo = Command(binary, "--session_name " + session + filter +
                " --output_stdout --no_console_stats --no_track_input --no_track_gpu --exclude_dropped --v1_metrics", true)
        };
        var child = new CaptureChild(process, session, binary);
        process.ErrorDataReceived += (sender, args) => error(args.Data);
        bool started = false;
        try {
            started = process.Start();
            if (!started) throw new InvalidOperationException("无法启动 PresentMon。");
            Stream output = process.StandardOutput.BaseStream;
            process.BeginErrorReadLine();
            Task.Run(() => Read(output, line));
            return child;
        } catch (Exception ex) when (ProcessError(ex)) {
            if (!started) process.Dispose();
            else if (!child.Stop()) {
                // Keep the process handle until the controller confirms the child has exited.
                error(ex.Message);
                line(null);
                return child;
            }
            throw;
        }
    }

    static void Read(Stream stream, Action<string> line)
    {
        try {
            using (var input = new StreamReader(stream, Encoding.UTF8, true)) {
                string value;
                while ((value = input.ReadLine()) != null) line(value);
            }
        } catch (IOException) { }
          catch (ObjectDisposedException) { }
        finally { line(null); }
    }

    public bool HasExited {
        get {
            try { return process.HasExited; }
            catch (InvalidOperationException) { return true; }
            catch (Win32Exception) { return false; }
        }
    }

    public bool Stop()
    {
        // This name is minted for this handle. Never enumerate or stop other ETW sessions.
        StopSession();
        try {
            if (!process.WaitForExit(500)) {
                process.Kill();
                if (!process.WaitForExit(500)) return false;
                StopSession();
            }
        } catch (Exception error) when (ProcessError(error)) {
            if (!HasExited) return false;
        }
        process.Dispose();
        return true;
    }

    void StopSession()
    {
        try {
            using (Process stop = Process.Start(Command(binary, "--session_name " + session + " --terminate_existing_session", false))) {
                if (stop != null && !stop.WaitForExit(750)) {
                    stop.Kill();
                    stop.WaitForExit(250);
                }
            }
        } catch (Exception error) when (ProcessError(error)) { }
    }
}

internal static class CaptureInstance
{
    internal static bool TryAcquire(Mutex mutex, int timeout)
    {
        try { return mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }
}
