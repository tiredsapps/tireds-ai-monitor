using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace AIMonitor.Services.Workspace;

/// <summary>Starts programs AS THE RESTRICTED WINDOWS ACCOUNT (the Workspace account), never as the user AI Monitor runs as, so every wall
/// Windows puts around that account (the folders it may not open, the firewall rules that keep it off the home network)
/// applies to whatever the AI runs. The password is the one the workspace setup keeps, encrypted for the user's own Windows
/// account (DPAPI); it is decrypted only to start the process and never written anywhere.
/// Every process starts suspended, is put into a <see cref="Job"/> and only then resumed, so nothing it starts can get out
/// from under the job before the job holds it.</summary>
public static class AiAccount
{
    /// <summary>A started process: its standard streams (when asked for) and a way to wait for it.</summary>
    public sealed class Proc : IDisposable
    {
        public int Id { get; init; }
        public SafeProcessHandle Handle { get; init; } = null!;
        public StreamWriter? StdIn { get; init; }
        public StreamReader? StdOut { get; init; }
        public StreamReader? StdErr { get; init; }
        public Task<int> Exited => _exited ??= WaitAsync();
        Task<int>? _exited;

        async Task<int> WaitAsync()
        {
            await Task.Run(() => WaitForSingleObject(Handle, 0xFFFFFFFF));
            return GetExitCodeProcess(Handle, out var code) ? (int)code : -1;
        }

        public bool HasExited => WaitForSingleObject(Handle, 0) == 0;
        public void Dispose() { StdIn?.Dispose(); StdOut?.Dispose(); StdErr?.Dispose(); Handle.Dispose(); }
    }

    /// <summary>Decrypt the workspace account's stored password (PowerShell ConvertFrom-SecureString format: hex of a DPAPI blob of the
    /// UTF-16 password, readable only by the Windows user who made it).</summary>
    static string Password(string credFile)
    {
        // the one-click safe Workspace keeps it in Windows Credential Manager ("credman:<target>")
        if (CredStore.IsRef(credFile))
            return CredStore.Read(CredStore.Target(credFile)) ?? throw new InvalidOperationException("The Workspace password isn't in Windows Credential Manager any more. Set up the safe Workspace again (Settings › Workspace).");
        var hex = File.ReadAllText(credFile).Trim();
        var plain = ProtectedData.Unprotect(Convert.FromHexString(hex), null, DataProtectionScope.CurrentUser);
        try { return Encoding.Unicode.GetString(plain); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>Start <paramref name="commandLine"/> as <paramref name="account"/> in <paramref name="workDir"/>, inside
    /// <paramref name="jobs"/> (outermost first: the chat's job, then this turn's). Its environment is the account's own
    /// (built from its profile), never the caller's.</summary>
    public static Proc Start(string account, string credFile, string commandLine, string workDir, bool redirect, bool minimized, params Job[] jobs)
    {
        AnonymousPipeServerStream? inS = null, outS = null, errS = null;
        // never hidden: its console window is in the taskbar, titled with what it is, and can be looked at or closed by hand
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpTitle = $"Tired's AI Monitor workspace (as {account}): {Short(commandLine)}" };
        si.dwFlags |= STARTF_USESHOWWINDOW;
        si.wShowWindow = (short)(minimized ? 7 : 4);   // SW_SHOWMINNOACTIVE: minimized in the taskbar / SW_SHOWNOACTIVATE: shown; neither takes the user's focus
        AIMonitor.Commands.Cmd.Log($"as {account} in {workDir}: {commandLine}");
        if (redirect)
        {
            inS = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            outS = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            errS = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            si.dwFlags |= STARTF_USESTDHANDLES;
            si.hStdInput = inS.ClientSafePipeHandle.DangerousGetHandle();
            si.hStdOutput = outS.ClientSafePipeHandle.DangerousGetHandle();
            si.hStdError = errS.ClientSafePipeHandle.DangerousGetHandle();
        }
        var pwd = Password(credFile);
        PROCESS_INFORMATION pi;
        try
        {
            var cmd = new StringBuilder(commandLine);
            if (!CreateProcessWithLogonW(account, ".", pwd, LOGON_WITH_PROFILE, null, cmd, CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT | CREATE_NEW_CONSOLE,
                                         IntPtr.Zero, workDir, ref si, out pi))
            {
                var err = Marshal.GetLastWin32Error();
                inS?.Dispose(); outS?.Dispose(); errS?.Dispose();
                throw new Win32Exception(err, $"Couldn't start a program as {account}: {new Win32Exception(err).Message}");
            }
        }
        finally { pwd = null; }
        var handle = new SafeProcessHandle(pi.hProcess, ownsHandle: true);
        try
        {
            // into the jobs while it's still frozen: nothing it starts can be outside them
            foreach (var j in jobs) j.Add(handle);
        }
        catch
        {
            TerminateProcess(handle, 1); CloseHandle(pi.hThread); handle.Dispose();
            inS?.Dispose(); outS?.Dispose(); errS?.Dispose();
            throw;
        }
        ResumeThread(pi.hThread);
        CloseHandle(pi.hThread);
        inS?.DisposeLocalCopyOfClientHandle(); outS?.DisposeLocalCopyOfClientHandle(); errS?.DisposeLocalCopyOfClientHandle();
        var utf8 = new UTF8Encoding(false);
        return new Proc
        {
            Id = pi.dwProcessId, Handle = handle,
            StdIn = inS == null ? null : new StreamWriter(inS, utf8) { AutoFlush = true },
            StdOut = outS == null ? null : new StreamReader(outS, utf8),
            StdErr = errS == null ? null : new StreamReader(errS, utf8),
        };
    }

    static string Short(string c) => c.Length > 120 ? c[..117] + "…" : c;

    /// <summary>A Windows job: every process in it (and everything they start) ends when the job is ended, or when AI Monitor
    /// exits for any reason (kill-on-close). A chat keeps one per start in a <see cref="JobSet"/>.</summary>
    public sealed class Job : IDisposable
    {
        readonly SafeFileHandle _h;
        readonly bool _killOnClose;
        public string Name { get; }
        /// <param name="killOnClose">true: closing the job (or AI Monitor exiting) ends everything in it. A turn's job inside the
        /// chat's job is made without it, so a server a turn starts keeps running until the chat ends (or Stop ends the turn).</param>
        public Job(string name, bool killOnClose = true)
        {
            Name = name; _killOnClose = killOnClose;
            _h = CreateJobObject(IntPtr.Zero, null);
            if (_h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = killOnClose ? JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE : 0 } };
            var len = Marshal.SizeOf(info);
            var p = Marshal.AllocHGlobal(len);
            try
            {
                Marshal.StructureToPtr(info, p, false);
                if (!SetInformationJobObject(_h, 9 /* ExtendedLimitInformation */, p, (uint)len)) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        public void Add(SafeProcessHandle process)
        {
            if (!AssignProcessToJobObject(_h, process)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't put the program in its job: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }

        /// <summary>The ids of the processes still running in the job.</summary>
        public List<int> ProcessIds()
        {
            const int max = 512;
            var size = 8 + IntPtr.Size * max;
            var p = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryInformationJobObject(_h, 3 /* BasicProcessIdList */, p, (uint)size, IntPtr.Zero)) return new();
                var n = Marshal.ReadInt32(p, 4);
                var list = new List<int>(n);
                for (int i = 0; i < n && i < max; i++) list.Add((int)Marshal.ReadIntPtr(p, 8 + i * IntPtr.Size));
                return list;
            }
            finally { Marshal.FreeHGlobal(p); }
        }

        /// <summary>End every process in the job (and in jobs inside it).</summary>
        public void Kill() { try { TerminateJobObject(_h, 1); } catch { } }
        public void Dispose() { if (_killOnClose) Kill(); _h.Dispose(); }
    }

    /// <summary>Everything the AI started for one chat. Windows' logon service puts each program started as another account in
    /// a job of its own, and a job can only be joined to that while it's still empty, so every start gets a fresh job (a turn, an
    /// app check), and the chat keeps them all: ending the chat ends every one (and AI Monitor exiting does too: kill-on-close).</summary>
    public sealed class JobSet : IDisposable
    {
        readonly List<Job> _jobs = new();
        public string Name { get; }
        public JobSet(string name) => Name = name;
        public Job New(string what) { var j = new Job($"{Name}: {what}"); lock (_jobs) _jobs.Add(j); return j; }
        public List<int> ProcessIds() { lock (_jobs) return _jobs.SelectMany(j => { try { return j.ProcessIds(); } catch { return new List<int>(); } }).Distinct().ToList(); }
        public void Dispose() { lock (_jobs) { foreach (var j in _jobs) j.Dispose(); _jobs.Clear(); } }
    }

    // ---------- Win32 ----------
    const uint LOGON_WITH_PROFILE = 1, CREATE_SUSPENDED = 0x4, CREATE_UNICODE_ENVIRONMENT = 0x400, CREATE_NEW_CONSOLE = 0x10;
    const int STARTF_USESHOWWINDOW = 0x1, STARTF_USESTDHANDLES = 0x100;
    const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit; public uint LimitFlags; public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] struct IO_COUNTERS { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation; public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessWithLogonW(string user, string domain, string password, uint logonFlags, string? appName, StringBuilder cmdLine,
        uint flags, IntPtr env, string cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateJobObject(IntPtr sa, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(SafeFileHandle job, int cls, IntPtr info, uint len);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(SafeFileHandle job, int cls, IntPtr info, uint len, IntPtr ret);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateProcess(SafeProcessHandle p, uint code);
    [DllImport("kernel32.dll", SetLastError = true)] static extern uint WaitForSingleObject(SafeProcessHandle h, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetExitCodeProcess(SafeProcessHandle h, out uint code);
}
