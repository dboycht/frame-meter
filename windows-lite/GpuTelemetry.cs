using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Threading.Tasks;

sealed class GpuSample
{
    public double? Load;
    public ulong? Dedicated, Shared;
}

sealed class GpuTelemetry
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    long nextPoll;
    Task<GpuSample> pending;
    GpuSample sample = new GpuSample();

    // WMI can take longer than the overlay refresh interval, so keep it off the UI thread.
    public GpuSample Read()
    {
        if (pending != null && pending.IsCompleted) {
            sample = pending.Status == TaskStatus.RanToCompletion ? pending.Result : new GpuSample();
            pending = null;
        }
        if (pending == null && clock.ElapsedMilliseconds >= nextPoll) {
            nextPoll = clock.ElapsedMilliseconds + 1500;
            pending = Task.Run((Func<GpuSample>)Sample);
        }
        return sample;
    }

    static void Query(string query, Action<ManagementBaseObject> read)
    {
        try {
            using (var searcher = new ManagementObjectSearcher("root\\CIMV2", query,
                new EnumerationOptions { ReturnImmediately = true, Rewindable = false, Timeout = TimeSpan.FromSeconds(2) }))
            using (var results = searcher.Get()) {
                foreach (ManagementBaseObject result in results)
                    using (result) read(result);
            }
        } catch (ManagementException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        catch (UnauthorizedAccessException) { }
    }

    static GpuSample Sample()
    {
        var output = new GpuSample();
        var engines = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        Query("SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine", row => {
            string name = row["Name"] as string;
            if (name == null || row["UtilizationPercentage"] == null) return;
            int luid = name.IndexOf("luid_", StringComparison.OrdinalIgnoreCase);
            int type = name.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
            if (luid < 0 || type <= luid) return;
            // Sum per-process activity on each physical engine, then choose the busiest engine.
            string engine = name.Substring(luid, type - luid);
            double previous;
            engines.TryGetValue(engine, out previous);
            engines[engine] = previous + Convert.ToDouble(row["UtilizationPercentage"]);
        });
        if (engines.Count > 0) output.Load = Math.Min(100, Math.Max(0, engines.Values.Max()));

        ulong dedicated = 0, shared = 0;
        int adapters = 0;
        Query("SELECT Name, DedicatedUsage, SharedUsage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUAdapterMemory", row => {
            string name = row["Name"] as string;
            if (name == null || !name.StartsWith("luid_", StringComparison.OrdinalIgnoreCase) ||
                row["DedicatedUsage"] == null || row["SharedUsage"] == null) return;
            dedicated += Convert.ToUInt64(row["DedicatedUsage"]);
            shared += Convert.ToUInt64(row["SharedUsage"]);
            adapters++;
        });
        if (adapters > 0) {
            output.Dedicated = dedicated;
            output.Shared = shared;
        }
        return output;
    }
}
