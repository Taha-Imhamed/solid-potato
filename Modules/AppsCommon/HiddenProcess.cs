using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.AppsCommon;

/// <summary>
/// Starts a background program (Syncthing) hidden, suspended until it sits in a kill-on-close Job Object, and as the normal
/// (non-admin) user when MultiKey runs elevated: such programs are per-user and must not inherit admin rights. The unelevated
/// token is the shell's (Explorer's). Copied from PhoneBoxNative (Modules/PhoneBox), which it mirrors.
/// </summary>
internal static class HiddenProcess
{
    /// <summary>Starts <paramref name="exePath"/> with <paramref name="arguments"/>. Returns the process id.</summary>
    public static int StartHidden(string exePath, string arguments, string workingDirectory, AppsJob job, bool unelevated)
    {
        var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), dwFlags = STARTF_USESHOWWINDOW, wShowWindow = SW_HIDE };
        var commandLine = new StringBuilder("\"" + exePath + "\"" + (arguments.Length > 0 ? " " + arguments : ""));
        const uint flags = CREATE_SUSPENDED | CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_NEW_PROCESS_GROUP;
        PROCESS_INFORMATION pi;

        if (unelevated)
        {
            using var token = ShellUserToken();
            IntPtr env = IntPtr.Zero;
            try
            {
                if (!CreateEnvironmentBlock(out env, token, false)) env = IntPtr.Zero;
                if (!CreateProcessWithTokenW(token, 0, exePath, commandLine, flags, env, workingDirectory, ref si, out pi))
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not start the program as the normal user");
                }
            }
            finally
            {
                if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            }
        }
        else if (!CreateProcessW(exePath, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, workingDirectory, ref si, out pi))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not start the program");
        }

        try
        {
            string? jobError = job.Add(pi.hProcess);
            if (jobError != null)
            {
                // Without the job the program would outlive MultiKey; do not leave it running half-managed.
                TerminateProcess(pi.hProcess, 1);
                throw new InvalidOperationException("Could not put the program in its job object: " + jobError);
            }
            ResumeThread(pi.hThread);
            return pi.dwProcessId;
        }
        finally
        {
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
        }
    }

    /// <summary>A primary token of the interactive user, taken from the shell (Explorer), which runs unelevated.</summary>
    private static SafeAccessTokenHandle ShellUserToken()
    {
        IntPtr shell = GetShellWindow();
        if (shell == IntPtr.Zero) throw new InvalidOperationException("No desktop shell is running, so the program can't start as the normal user.");
        GetWindowThreadProcessId(shell, out uint shellPid);
        using var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, shellPid);
        if (process.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the shell process");
        if (!OpenProcessToken(process, TOKEN_DUPLICATE | TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY, out var shellToken))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read the shell's token");
        }
        using (shellToken)
        {
            if (!DuplicateTokenEx(shellToken, TOKEN_ALL_ACCESS_P, IntPtr.Zero, SecurityImpersonation, TokenPrimary, out var primary))
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not copy the shell's token");
            }
            return primary;
        }
    }

    // ---------- P/Invoke ----------

    private const uint CREATE_SUSPENDED = 0x00000004;
    private const uint CREATE_NEW_PROCESS_GROUP = 0x00000200;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const int STARTF_USESHOWWINDOW = 0x00000001;
    private const short SW_HIDE = 0;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_ALL_ACCESS_P = 0x000F01FF;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;


    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
        public int dwFlags;
        public short wShowWindow;
        public short cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public int dwProcessId;
        public int dwThreadId;
    }



    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string applicationName, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint creationFlags, IntPtr environment,
        string currentDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessWithTokenW(SafeAccessTokenHandle token, uint logonFlags, string applicationName,
        StringBuilder commandLine, uint creationFlags, IntPtr environment, string currentDirectory,
        ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateEnvironmentBlock(out IntPtr environment, SafeAccessTokenHandle token, [MarshalAs(UnmanagedType.Bool)] bool inherit);

    [DllImport("userenv.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyEnvironmentBlock(IntPtr environment);

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DuplicateTokenEx(SafeAccessTokenHandle existing, uint access, IntPtr attributes,
        int impersonationLevel, int tokenType, out SafeAccessTokenHandle newToken);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

}

/// <summary>A kill-on-close Job Object: the program (and anything it starts) ends when MultiKey ends, or when the job is disposed.</summary>
internal sealed class AppsJob : IDisposable
{
    private readonly object _lock = new();
    private SafeFileHandle? _job;

    /// <summary>Adds a process by handle. Returns an error or null.</summary>
    public string? Add(IntPtr processHandle)
    {
        lock (_lock)
        {
            try
            {
                if (_job == null || _job.IsInvalid)
                {
                    var job = CreateJobObject(IntPtr.Zero, null);
                    if (job.IsInvalid) return "CreateJobObject failed.";
                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                    IntPtr ptr = Marshal.AllocHGlobal(size);
                    try
                    {
                        Marshal.StructureToPtr(info, ptr, false);
                        if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size))
                        {
                            job.Dispose();
                            return "SetInformationJobObject failed.";
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(ptr);
                    }
                    _job = job;
                }
                return AssignProcessToJobObject(_job, processHandle) ? null : new Win32Exception(Marshal.GetLastWin32Error()).Message;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _job?.Dispose();
            _job = null;
        }
    }

    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
}
