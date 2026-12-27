using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

public enum CaptureMode { Manual, Persistent, Pointer }

internal struct WindowTarget : IEquatable<WindowTarget>
{
    internal readonly IntPtr Handle;
    internal readonly uint Pid;

    internal WindowTarget(IntPtr handle, uint pid) { Handle = handle; Pid = pid; }
    internal bool IsEmpty { get { return Handle == IntPtr.Zero || Pid == 0; } }
    public bool Equals(WindowTarget target) { return Handle == target.Handle && Pid == target.Pid; }
}

internal sealed class CaptureSelection
{
    internal readonly CaptureMode Mode;
    internal WindowTarget Current { get; private set; }
    bool usePointerAfterClose;

    internal CaptureSelection(CaptureMode mode) { Mode = mode; }

    internal WindowTarget Probe(WindowTarget foreground, WindowTarget pointer, bool currentExists)
    {
        if (!Current.IsEmpty && !currentExists) {
            Current = default(WindowTarget);
            usePointerAfterClose = true;
        }
        if (Mode == CaptureMode.Pointer || usePointerAfterClose) return pointer;
        return Current.IsEmpty ? foreground : default(WindowTarget);
    }

    internal void Observe(WindowTarget candidate, bool hasFrames)
    {
        if (candidate.IsEmpty || !hasFrames) return;
        if (Mode == CaptureMode.Pointer || Current.IsEmpty) {
            Current = candidate;
            usePointerAfterClose = false;
        }
    }
}

internal sealed class WindowProcessMap
{
    static readonly uint OwnPid = (uint)Process.GetCurrentProcess().Id;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Dictionary<uint, List<uint>> children = new Dictionary<uint, List<uint>>();
    readonly Dictionary<uint, HashSet<uint>> scopes = new Dictionary<uint, HashSet<uint>>();
    long refreshAt;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flag);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr window);
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint process);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessEntry
    {
        internal uint Size, Usage, Pid;
        internal IntPtr Heap;
        internal uint Module, Threads, ParentPid;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Executable;
    }

    internal static WindowTarget Foreground() { return Resolve(GetForegroundWindow()); }
    internal static WindowTarget UnderPointer(Point point) { return Resolve(Native.WindowFromPoint(point)); }

    static WindowTarget Resolve(IntPtr handle)
    {
        IntPtr root = GetAncestor(handle, 2);
        if (root == IntPtr.Zero || root == GetShellWindow()) return default(WindowTarget);
        Native.GetWindowThreadProcessId(root, out uint pid);
        if (pid == 0 || pid == OwnPid) return default(WindowTarget);
        var buffer = new StringBuilder(64);
        GetClassName(root, buffer, buffer.Capacity);
        switch (buffer.ToString()) {
        case "Progman":
        case "WorkerW":
        case "Shell_TrayWnd":
        case "Shell_SecondaryTrayWnd":
            return default(WindowTarget);
        default:
            return new WindowTarget(root, pid);
        }
    }

    internal static bool Exists(WindowTarget target)
    {
        if (target.IsEmpty || !IsWindow(target.Handle)) return false;
        Native.GetWindowThreadProcessId(target.Handle, out uint pid);
        return pid == target.Pid;
    }

    internal static string Title(WindowTarget window)
    {
        return ReadTitle(window) ?? "PID " + window.Pid;
    }

    internal static string ReadTitle(WindowTarget window)
    {
        if (window.IsEmpty) return null;
        int length = GetWindowTextLength(window.Handle);
        if (length == 0) return null;

        var text = new StringBuilder(length + 1);
        return GetWindowText(window.Handle, text, text.Capacity) > 0 ? text.ToString() : null;
    }

    internal static string ExecutableName(uint pid)
    {
        if (pid == 0 || pid == OwnPid) return null;
        try {
            using (var process = Process.GetProcessById((int)pid)) return process.ProcessName + ".exe";
        } catch (ArgumentException) { return null; }
          catch (InvalidOperationException) { return null; }
          catch (System.ComponentModel.Win32Exception) { return null; }
    }

    internal HashSet<uint> Scope(WindowTarget window)
    {
        if (window.IsEmpty) return null;
        if (clock.ElapsedMilliseconds >= refreshAt) Refresh();
        if (!scopes.TryGetValue(window.Pid, out var scope))
            scopes[window.Pid] = scope = Descendants(window.Pid, children);
        return scope;
    }

    internal static HashSet<uint> Descendants(uint pid, Dictionary<uint, List<uint>> tree)
    {
        var result = new HashSet<uint> { pid };
        var pending = new Queue<uint>();
        pending.Enqueue(pid);
        while (pending.Count > 0) {
            if (!tree.TryGetValue(pending.Dequeue(), out var nodes)) continue;
            foreach (uint child in nodes) if (result.Add(child)) pending.Enqueue(child);
        }
        return result;
    }

    void Refresh()
    {
        refreshAt = clock.ElapsedMilliseconds + 1000;
        children.Clear();
        scopes.Clear();
        IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) return;
        try {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
            if (!Process32First(snapshot, ref entry)) return;
            do {
                if (!children.TryGetValue(entry.ParentPid, out var list))
                    children[entry.ParentPid] = list = new List<uint>();
                list.Add(entry.Pid);
            } while (Process32Next(snapshot, ref entry));
        } finally { CloseHandle(snapshot); }
    }
}
