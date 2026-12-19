using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace MultiKeyDashboard.Modules.Argus;

/// <summary>
/// Runs a console tool (python, pip, argus) hidden, with stdout and stderr merged into one pipe that is read
/// line by line, inside its own kill-on-close Job Object (so every child it starts, such as an npx MCP server
/// or the labrat, dies on Cancel or when the app exits).
/// When the app runs as administrator the process is started with a standard-user token
/// (Safer "Normal user" level, medium integrity), never elevated: if that fails, it is not started at all.
/// </summary>
internal sealed class ArgusProcess : IDisposable
{
    private readonly SafeFileHandle _job;
    private readonly IntPtr _process;
    private readonly Thread _reader;
    private int _disposed;

    /// <summary>Completes with the exit code when the process has exited and its output is read.</summary>
    public Task<int> Exited { get; }

    /// <summary>True when the process was started with a reduced (standard-user) token.</summary>
    public bool Unelevated { get; }

    private ArgusProcess(SafeFileHandle job, IntPtr process, SafeFileHandle readPipe, Action<string> onLine, bool unelevated)
    {
        _job = job;
        _process = process;
        Unelevated = unelevated;
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Exited = done.Task;

        _reader = new Thread(() =>
        {
            try
            {
                using var stream = new FileStream(readPipe, FileAccess.Read, 4096, false);
                using var reader = new StreamReader(stream, new UTF8Encoding(false), false);
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    try { onLine(line); } catch { }
                }
            }
            catch
            {
                // Pipe closed: the process tree is gone.
            }
        }) { IsBackground = true, Name = "ARGUS output" };
        _reader.Start();

        _ = Task.Run(() =>
        {
            int code = -1;
            try
            {
                WaitForSingleObject(_process, Infinite);
                if (GetExitCodeProcess(_process, out uint exit)) code = unchecked((int)exit);
                // The main process is done: end anything it left behind (they also hold the pipe open).
                TerminateJobObject(_job, 1);
                _reader.Join(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // Report -1.
            }
            done.TrySetResult(code);
        });
    }

    /// <summary>
    /// Starts <paramref name="exe"/> with <paramref name="args"/> (each quoted as one argument).
    /// <paramref name="environment"/> is the complete environment of the new process.
    /// </summary>
    public static ArgusProcess Start(string exe, IReadOnlyList<string> args, string workingDirectory,
        IDictionary<string, string> environment, Action<string> onLine)
    {
        bool reduce = ModuleHost.Elevated || Environment.GetEnvironmentVariable("MKD_ARGUS_FORCE_SAFER") == "1";
        string commandLine = BuildCommandLine(exe, args);

        var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = true };
        if (!CreatePipe(out var readPipe, out var writePipe, ref sa, 0)) throw new Win32Exception();
        IntPtr token = IntPtr.Zero;
        IntPtr env = IntPtr.Zero;
        SafeFileHandle? nul = null;
        SafeFileHandle? job = null;
        try
        {
            SetHandleInformation(readPipe, HandleFlagInherit, 0);
            nul = CreateFile("NUL", GenericRead, FileShareRead | FileShareWrite, ref sa, OpenExisting, 0, IntPtr.Zero);
            if (nul.IsInvalid) throw new Win32Exception();

            job = CreateKillOnCloseJob();

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                dwFlags = StartfUseStdHandles | StartfUseShowWindow,
                wShowWindow = 0, // SW_HIDE
                hStdInput = nul.DangerousGetHandle(),
                hStdOutput = writePipe.DangerousGetHandle(),
                hStdError = writePipe.DangerousGetHandle()
            };
            env = BuildEnvironmentBlock(environment);
            uint flags = CreateSuspended | CreateNoWindow | CreateUnicodeEnvironment;
            var cmd = new StringBuilder(commandLine, commandLine.Length + 1);
            PROCESS_INFORMATION pi;
            bool ok;
            if (reduce)
            {
                token = CreateStandardUserToken();
                ok = CreateProcessAsUser(token, null, cmd, IntPtr.Zero, IntPtr.Zero, true, flags, env, workingDirectory, ref si, out pi);
                if (!ok)
                {
                    throw new InvalidOperationException("Could not start it without administrator rights (" +
                        new Win32Exception(Marshal.GetLastWin32Error()).Message + "). It was not started.");
                }
            }
            else
            {
                ok = CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, true, flags, env, workingDirectory, ref si, out pi);
                if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error());
            }

            if (!AssignProcessToJobObject(job, pi.hProcess))
            {
                int error = Marshal.GetLastWin32Error();
                TerminateProcess(pi.hProcess, 1);
                CloseHandle(pi.hThread);
                CloseHandle(pi.hProcess);
                throw new Win32Exception(error, "Could not put the process in a job object");
            }
            ResumeThread(pi.hThread);
            CloseHandle(pi.hThread);

            // The child has its copies now; closing ours lets the reader see the end of the output.
            writePipe.Dispose();
            nul.Dispose();
            var result = new ArgusProcess(job, pi.hProcess, readPipe, onLine, reduce);
            job = null;
            return result;
        }
        catch
        {
            readPipe.Dispose();
            job?.Dispose();
            throw;
        }
        finally
        {
            if (!writePipe.IsClosed) writePipe.Dispose();
            nul?.Dispose();
            if (token != IntPtr.Zero) CloseHandle(token);
            if (env != IntPtr.Zero) Marshal.FreeHGlobal(env);
        }
    }

    /// <summary>Ends the process and every child it started.</summary>
    public void Kill()
    {
        try { if (!_job.IsClosed) TerminateJobObject(_job, 1); } catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        Kill();
        _job.Dispose();
        // The waiter task may still use the handle: close it once it has finished.
        Exited.ContinueWith(_ => CloseHandle(_process), TaskScheduler.Default);
    }

    // ---------- Helpers ----------

    /// <summary>Windows command-line quoting (the rules CommandLineToArgvW and the MSVC runtime use).</summary>
    internal static string BuildCommandLine(string exe, IReadOnlyList<string> args)
    {
        var sb = new StringBuilder();
        AppendArgument(sb, exe);
        foreach (string arg in args)
        {
            sb.Append(' ');
            AppendArgument(sb, arg);
        }
        return sb.ToString();
    }

    private static void AppendArgument(StringBuilder sb, string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
        {
            sb.Append(arg);
            return;
        }
        sb.Append('"');
        int backslashes = 0;
        foreach (char c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1);
                sb.Append('"');
            }
            else
            {
                sb.Append('\\', backslashes);
                sb.Append(c);
            }
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2);
        sb.Append('"');
    }

    private static IntPtr BuildEnvironmentBlock(IDictionary<string, string> environment)
    {
        var sb = new StringBuilder();
        foreach (var pair in environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (pair.Key.Length == 0 || pair.Key.Contains('=') || pair.Key.Contains('\0') || pair.Value.Contains('\0')) continue;
            sb.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
        }
        sb.Append('\0');
        return Marshal.StringToHGlobalUni(sb.ToString());
    }

    private static SafeFileHandle CreateKillOnCloseJob()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception();
        var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
        info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
        int size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ptr, (uint)size))
            {
                int error = Marshal.GetLastWin32Error();
                job.Dispose();
                throw new Win32Exception(error);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
        return job;
    }

    /// <summary>A standard-user version of this process's token (what runas /trustlevel:0x20000 uses), at medium integrity.</summary>
    private static IntPtr CreateStandardUserToken()
    {
        if (!SaferCreateLevel(SaferScopeIdUser, SaferLevelIdNormalUser, SaferLevelOpen, out IntPtr level, IntPtr.Zero))
        {
            throw new InvalidOperationException("Could not create a standard-user token: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
        IntPtr token;
        try
        {
            if (!SaferComputeTokenFromLevel(level, IntPtr.Zero, out token, 0, IntPtr.Zero))
            {
                throw new InvalidOperationException("Could not create a standard-user token: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
        }
        finally
        {
            SaferCloseLevel(level);
        }

        // The Safer token keeps the high integrity label of an elevated process: lower it to medium.
        if (ConvertStringSidToSid("S-1-16-8192", out IntPtr sid))
        {
            try
            {
                var label = new TOKEN_MANDATORY_LABEL { Label = new SID_AND_ATTRIBUTES { Sid = sid, Attributes = SeGroupIntegrity } };
                int size = Marshal.SizeOf<TOKEN_MANDATORY_LABEL>() + GetLengthSid(sid);
                SetTokenInformation(token, TokenIntegrityLevel, ref label, size);
            }
            finally
            {
                LocalFree(sid);
            }
        }
        return token;
    }

    // ---------- Native ----------

    private const uint Infinite = 0xFFFFFFFF;
    private const uint HandleFlagInherit = 1;
    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 1, FileShareWrite = 2, OpenExisting = 3;
    private const int StartfUseStdHandles = 0x100, StartfUseShowWindow = 0x1;
    private const uint CreateSuspended = 0x4, CreateNoWindow = 0x08000000, CreateUnicodeEnvironment = 0x400;
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private const uint SaferScopeIdUser = 2, SaferLevelIdNormalUser = 0x20000, SaferLevelOpen = 1;
    private const int TokenIntegrityLevel = 25;
    private const uint SeGroupIntegrity = 0x20;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        [MarshalAs(UnmanagedType.Bool)] public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct SID_AND_ATTRIBUTES
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_MANDATORY_LABEL
    {
        public SID_AND_ATTRIBUTES Label;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SECURITY_ATTRIBUTES sa, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, ref SECURITY_ATTRIBUTES sa, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcess(string? application, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string currentDirectory,
        ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUser(IntPtr token, string? application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment,
        string currentDirectory, ref STARTUPINFO startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SaferCreateLevel(uint scopeId, uint levelId, uint openFlags, out IntPtr levelHandle, IntPtr reserved);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SaferComputeTokenFromLevel(IntPtr levelHandle, IntPtr inToken, out IntPtr outToken, uint flags, IntPtr reserved);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SaferCloseLevel(IntPtr levelHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSidToSid(string sid, out IntPtr psid);

    [DllImport("advapi32.dll")]
    private static extern int GetLengthSid(IntPtr sid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetTokenInformation(IntPtr token, int infoClass, ref TOKEN_MANDATORY_LABEL info, int length);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
