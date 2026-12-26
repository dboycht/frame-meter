using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security;
using Microsoft.Win32;

internal static class DpiCompatibility
{
    private const string LayersPath = @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers";
    private const string SetupPath = @"Software\FrameMeterLite\DpiSetup";
    private const string ApplicationFlag = "HIGHDPIAWARE";
    internal const string RestartArgument = "--dpi-override-applied";

    internal static bool ApplyOnFirstRun(string executablePath)
    {
        bool changed = false;
        try {
            using (var setup = Registry.CurrentUser.CreateSubKey(SetupPath)) {
                if (setup == null || setup.GetValue(executablePath) != null) return false;
                using (var layers = Registry.CurrentUser.CreateSubKey(LayersPath)) {
                    if (layers == null) return false;
                    object value = layers.GetValue(executablePath, "", RegistryValueOptions.DoNotExpandEnvironmentNames);
                    string existing = value as string;
                    if (existing == null) return false;
                    string updated = WithApplicationScaling(existing);
                    if (updated != existing) {
                        layers.SetValue(executablePath, updated, RegistryValueKind.String);
                        changed = true;
                    }
                }
                // Remember the setup per path so later edits in Windows Properties remain the user's choice.
                setup.SetValue(executablePath, 1, RegistryValueKind.DWord);
            }
        } catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SecurityException) {
            Trace.TraceWarning("Could not initialize Frame Meter DPI compatibility: {0}", error.Message);
        }
        return changed;
    }

    internal static string WithApplicationScaling(string existing)
    {
        string text = existing.Trim();
        bool hasPrefix = text.StartsWith("~", StringComparison.Ordinal) || text.StartsWith("#", StringComparison.Ordinal);
        string prefix = hasPrefix ? text.Substring(0, 1) : "~";
        if (hasPrefix) text = text.Substring(1);
        string[] flags = text.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        var compare = StringComparer.OrdinalIgnoreCase;
        var conflicts = new HashSet<string>(compare) { "DPIUNAWARE", "GDIDPISCALING", "-" + ApplicationFlag };
        if (flags.Contains(ApplicationFlag, compare) && !flags.Any(conflicts.Contains)) return existing;

        var kept = flags.Where(flag => !conflicts.Contains(flag) && !compare.Equals(flag, ApplicationFlag)).ToList();
        kept.Insert(0, prefix);
        kept.Add(ApplicationFlag);
        return string.Join(" ", kept);
    }

    internal static bool TryRestart(string executablePath)
    {
        var start = new ProcessStartInfo(executablePath, RestartArgument) {
            UseShellExecute = false,
            WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
        };
        try {
            using (Process child = Process.Start(start)) return child != null;
        } catch (Exception error) when (error is Win32Exception || error is InvalidOperationException) {
            Trace.TraceWarning("Could not restart Frame Meter after DPI setup: {0}", error.Message);
            return false;
        }
    }
}
