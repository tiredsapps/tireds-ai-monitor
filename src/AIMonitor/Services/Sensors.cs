using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AIMonitor.Services;

/// <summary>GPU readings from NVML (nvml.dll, installed with the NVIDIA driver).
/// Read-only queries: nothing here sets clocks, power or fans.</summary>
public sealed class GpuSensors : IDisposable
{
    IntPtr _dev;
    readonly object _lock = new();
    public bool Ok;
    public string Name = "", Driver = "";
    public double? CoreTemp, CoreClock, MaxCoreClock, MemClock, FanPct, Power, PowerLimit, Util;
    public long MemUsed, MemTotal;

    public void Open()
    {
        try
        {
            if (nvmlInit_v2() != 0) return;
            if (nvmlDeviceGetHandleByIndex_v2(0, out _dev) != 0) return;
            var sb = new StringBuilder(96);
            if (nvmlDeviceGetName(_dev, sb, (uint)sb.Capacity) == 0) Name = sb.ToString();
            sb.Clear();
            if (nvmlSystemGetDriverVersion(sb, (uint)sb.Capacity) == 0) Driver = sb.ToString();
            if (nvmlDeviceGetMaxClockInfo(_dev, 0, out var mx) == 0) MaxCoreClock = mx;
            Ok = true;
        }
        catch (DllNotFoundException) { Ok = false; }
        catch (EntryPointNotFoundException) { Ok = false; }
    }

    /// <summary>Reads all values; each call takes well under a millisecond.</summary>
    public void Update()
    {
        if (!Ok) return;
        lock (_lock)
        {
            CoreTemp = nvmlDeviceGetTemperature(_dev, 0, out var t) == 0 ? t : null;
            CoreClock = nvmlDeviceGetClockInfo(_dev, 0, out var c) == 0 ? c : null;      // NVML_CLOCK_GRAPHICS
            MemClock = nvmlDeviceGetClockInfo(_dev, 2, out var m) == 0 ? m : null;       // NVML_CLOCK_MEM
            FanPct = nvmlDeviceGetFanSpeed(_dev, out var f) == 0 ? f : null;
            Power = nvmlDeviceGetPowerUsage(_dev, out var p) == 0 ? p / 1000.0 : null;
            PowerLimit = nvmlDeviceGetEnforcedPowerLimit(_dev, out var pl) == 0 ? pl / 1000.0 : null;
            Util = nvmlDeviceGetUtilizationRates(_dev, out var u) == 0 ? u.gpu : null;
            if (nvmlDeviceGetMemoryInfo(_dev, out var mem) == 0) { MemUsed = (long)mem.used; MemTotal = (long)mem.total; }
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct NvmlMemory { public ulong total, free, used; }
    [StructLayout(LayoutKind.Sequential)] struct NvmlUtil { public uint gpu, memory; }
    const string Nvml = "nvml.dll";
    [DllImport(Nvml)] static extern int nvmlInit_v2();
    [DllImport(Nvml)] static extern int nvmlShutdown();
    [DllImport(Nvml)] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Nvml, CharSet = CharSet.Ansi)] static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
    [DllImport(Nvml, CharSet = CharSet.Ansi)] static extern int nvmlSystemGetDriverVersion(StringBuilder version, uint length);
    [DllImport(Nvml)] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport(Nvml)] static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport(Nvml)] static extern int nvmlDeviceGetMaxClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport(Nvml)] static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    [DllImport(Nvml)] static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport(Nvml)] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr device, out uint milliwatts);
    [DllImport(Nvml)] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);
    [DllImport(Nvml)] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtil util);

    public void Dispose() { if (Ok) try { nvmlShutdown(); } catch { } }
}

/// <summary>CPU and RAM from Windows, plus the monitor's own resource use.</summary>
public sealed class SystemStats : IDisposable
{
    PerformanceCounter? _cpu;
    readonly Process _self = Process.GetCurrentProcess();
    TimeSpan _lastCpu; DateTime _lastAt;
    PerformanceCounterCategory? _gpuCat;
    public double CpuPct, RamUsedGb, RamTotalGb, SelfCpuPct, SelfGpuPct, SelfMemMb;

    public void Open()
    {
        try { _cpu = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total"); _cpu.NextValue(); }
        catch { try { _cpu = new PerformanceCounter("Processor", "% Processor Time", "_Total"); _cpu.NextValue(); } catch { _cpu = null; } }
        _lastCpu = _self.TotalProcessorTime; _lastAt = DateTime.UtcNow;
        try { _gpuCat = new PerformanceCounterCategory("GPU Engine"); } catch { }
    }

    public void Update()
    {
        try { CpuPct = Math.Clamp(_cpu?.NextValue() ?? 0, 0, 100); } catch { }
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref m))
        {
            RamTotalGb = m.ullTotalPhys / 1073741824.0;
            RamUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
        }
        // own CPU averaged over all cores, as Task Manager shows it
        _self.Refresh();
        var now = DateTime.UtcNow; var cpu = _self.TotalProcessorTime;
        var wall = (now - _lastAt).TotalMilliseconds;
        if (wall > 0) SelfCpuPct = (cpu - _lastCpu).TotalMilliseconds / wall / Environment.ProcessorCount * 100;
        _lastCpu = cpu; _lastAt = now;
        SelfMemMb = _self.WorkingSet64 / 1048576.0;
    }

    /// <summary>This process's own 3D GPU utilization from the "GPU Engine" performance counter.</summary>
    public void UpdateSelfGpu()
    {
        if (_gpuCat == null) return;
        try
        {
            var tag = $"pid_{Environment.ProcessId}_";
            double sum = 0;
            foreach (var inst in _gpuCat.GetInstanceNames().Where(n => n.Contains(tag) && n.Contains("engtype_3D")))
            {
                using var c = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                c.NextValue(); Thread.Sleep(200); sum += c.NextValue();
            }
            SelfGpuPct = sum;
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    public void Dispose() { _cpu?.Dispose(); }
}
