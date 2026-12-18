using System.Diagnostics;
using Microsoft.Win32;

namespace AIMonitor.Services;

/// <summary>A graphics card the app can read. Every reading is optional: a missing one hides its dial.</summary>
public interface IGpuSource : IDisposable
{
    string Name { get; }
    string Vendor { get; }
    string Driver { get; }
    string SourceName { get; }          // "NVIDIA NVML" / "Windows performance counters"
    long? VramTotal { get; }
    double? Util { get; }
    long? VramUsed { get; }
    double? CoreTemp { get; }
    double? Power { get; }
    double? PowerLimit { get; }
    double? CoreClock { get; }
    double? MaxCoreClock { get; }
    double? MemClock { get; }
    double? FanPct { get; }
    void Update();
}

/// <summary>NVIDIA through NVML (read-only).</summary>
public sealed class NvmlGpu : IGpuSource
{
    readonly GpuSensors _s;
    public NvmlGpu(GpuSensors s) { _s = s; }
    public string Name => _s.Name;
    public string Vendor => "NVIDIA";
    public string Driver => _s.Driver;
    public string SourceName => "NVIDIA NVML";
    public long? VramTotal => _s.MemTotal > 0 ? _s.MemTotal : null;
    public double? Util => _s.Util;
    public long? VramUsed => _s.MemTotal > 0 ? _s.MemUsed : null;
    public double? CoreTemp => _s.CoreTemp;
    public double? Power => _s.Power;
    public double? PowerLimit => _s.PowerLimit;
    public double? CoreClock => _s.CoreClock;
    public double? MaxCoreClock => _s.MaxCoreClock;
    public double? MemClock => _s.MemClock;
    public double? FanPct => _s.FanPct;
    public void Update() => _s.Update();
    public void Dispose() => _s.Dispose();
}

/// <summary>Any vendor (AMD, Intel, NVIDIA) through what Windows itself reports: the display adapter's registry entry
/// (name, driver version, dedicated memory) and the "GPU Engine" / "GPU Adapter Memory" performance counters (load and
/// memory in use). No temperature, power or clocks: Windows doesn't report those without a vendor library.</summary>
public sealed class WindowsGpu : IGpuSource
{
    public string Name { get; private set; } = "";
    public string Vendor { get; private set; } = "";
    public string Driver { get; private set; } = "";
    public string SourceName => "Windows performance counters";
    public long? VramTotal { get; private set; }
    public double? Util { get; private set; }
    public long? VramUsed { get; private set; }
    public double? CoreTemp => null;
    public double? Power => null;
    public double? PowerLimit => null;
    public double? CoreClock => null;
    public double? MaxCoreClock => null;
    public double? MemClock => null;
    public double? FanPct => null;

    readonly PerformanceCounterCategory? _engine, _memory;
    Dictionary<string, CounterSample> _prev = new();
    string? _luid;                         // the adapter we follow: the one with the most dedicated memory in use

    WindowsGpu()
    {
        try { _engine = new PerformanceCounterCategory("GPU Engine"); _memory = new PerformanceCounterCategory("GPU Adapter Memory"); } catch { }
    }

    /// <summary>The discrete card if there is one (largest dedicated memory), else the first real adapter; null if none.</summary>
    public static WindowsGpu? Open()
    {
        const string cls = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        using var root = Registry.LocalMachine.OpenSubKey(cls);
        if (root == null) return null;
        (string name, string vendor, string driver, long vram)? best = null;
        foreach (var sub in root.GetSubKeyNames().Where(n => n.All(char.IsDigit)))
        {
            using var k = root.OpenSubKey(sub);
            if (k == null) continue;
            var name = k.GetValue("DriverDesc") as string ?? "";
            if (name.Length == 0 || name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase) || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)) continue;
            long vram = k.GetValue("HardwareInformation.qwMemorySize") switch
            {
                long l => l, byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0), _ => 0,
            };
            if (vram == 0) vram = k.GetValue("HardwareInformation.MemorySize") switch { int i => (uint)i, byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0), _ => 0 };
            var vendor = k.GetValue("ProviderName") as string ?? "";
            var driver = k.GetValue("DriverVersion") as string ?? "";
            if (best == null || vram > best.Value.vram) best = (name, vendor, driver, vram);
        }
        if (best == null) return null;
        var g = new WindowsGpu { Name = best.Value.name, Vendor = VendorName(best.Value.vendor, best.Value.name), Driver = best.Value.driver, VramTotal = best.Value.vram > 0 ? best.Value.vram : null };
        g.Update();
        return g;
    }

    static string VendorName(string provider, string name)
    {
        var s = (provider + " " + name).ToUpperInvariant();
        return s.Contains("NVIDIA") ? "NVIDIA" : s.Contains("AMD") || s.Contains("ADVANCED MICRO") || s.Contains("RADEON") ? "AMD" : s.Contains("INTEL") ? "Intel" : provider;
    }

    static string? Luid(string instance)
    {
        var i = instance.IndexOf("luid_", StringComparison.Ordinal);
        if (i < 0) return null;
        var parts = instance[i..].Split('_');
        return parts.Length >= 3 ? $"{parts[1]}_{parts[2]}" : null;
    }

    public void Update()
    {
        try
        {
            // memory: dedicated usage per adapter; follow the adapter using the most (the card doing the AI work)
            if (_memory != null)
            {
                var mem = _memory.ReadCategory()["Dedicated Usage"];
                var byLuid = new Dictionary<string, long>();
                foreach (InstanceData d in mem.Values) if (Luid(d.InstanceName) is { } l) byLuid[l] = byLuid.GetValueOrDefault(l) + d.RawValue;
                if (byLuid.Count > 0)
                {
                    _luid ??= byLuid.MaxBy(kv => kv.Value).Key;
                    VramUsed = byLuid.GetValueOrDefault(_luid);
                }
            }
            // load: per engine type, sum all processes; the busiest engine type is the card's load (as Task Manager shows it)
            if (_engine != null && _luid != null)
            {
                var util = _engine.ReadCategory()["Utilization Percentage"];
                var now = new Dictionary<string, CounterSample>();
                var byType = new Dictionary<string, double>();
                foreach (InstanceData d in util.Values)
                {
                    if (Luid(d.InstanceName) != _luid) continue;
                    now[d.InstanceName] = d.Sample;
                    if (!_prev.TryGetValue(d.InstanceName, out var old)) continue;
                    var v = CounterSample.Calculate(old, d.Sample);
                    var t = d.InstanceName[(d.InstanceName.LastIndexOf("engtype_", StringComparison.Ordinal) + 8)..];
                    byType[t] = byType.GetValueOrDefault(t) + v;
                }
                _prev = now;
                if (byType.Count > 0) Util = Math.Clamp(byType.Values.Max(), 0, 100);
            }
        }
        catch { }
    }

    public void Dispose() { }
}

public static class GpuDetect
{
    /// <summary>setting: auto | nvml | windows | none. auto = NVML when an NVIDIA driver is there, else Windows counters,
    /// else no GPU (CPU and RAM dials only).</summary>
    public static IGpuSource? Open(string setting)
    {
        setting = (setting ?? "auto").ToLowerInvariant();
        if (setting == "none") return null;
        if (setting is "auto" or "nvml")
        {
            var s = new GpuSensors();
            s.Open();
            if (s.Ok) return new NvmlGpu(s);
            s.Dispose();
            if (setting == "nvml") return null;
        }
        return WindowsGpu.Open();
    }
}
