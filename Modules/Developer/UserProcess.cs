using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static MultiKeyDashboard.Modules.Developer.DevNative;

namespace MultiKeyDashboard.Modules.Developer;

/// <summary>
/// A child process that always runs as the normal (unelevated) user, with stdout and stderr merged
/// into one pipe, inside its own Job Object (kill-on-close: it dies with the app; Stop kills the whole tree).
///
/// When the app is elevated it borrows the token of the user's Explorer (same session), duplicates it
/// as a primary token and calls CreateProcessWithTokenW, so dev servers, npm scripts and git hooks never
/// run as administrator. Without elevation it uses CreateProcess with an explicit inherited-handle list.
/// </summary>
internal sealed class UserProcess : IDisposable
{
    private static readonly object CreateLock = new();

    private readonly SafeFileHandle _job;
    private readonly SafeProcessHandle _process;
    private readonly SafeFileHandle _stdinWrite;
    private readonly FileStream _output;
    private int _disposed;

    public int Pid { get; }
    /// <summary>Raised once (background thread) when the main process exits, with its exit code.</summary>
    public event Action<int>? Exited;
    public Stream Output => _output;

    private UserProcess(SafeFileHandle job, SafeProcessHandle process, int pid, SafeFileHandle stdinWrite, SafeFileHandle outputRead)
    {
        _job = job;
        _process = process;
        Pid = pid;
        _stdinWrite = stdinWrite;
        _output = new FileStream(outputRead, FileAccess.Read, 4096, false);
        var waiter = new Thread(() =>
        {
            WaitForSingleObject(_process, 0xFFFFFFFF);
            int code = GetExitCodeProcess(_process, out uint c) ? unchecked((int)c) : -1;
            try { Exited?.Invoke(code); } catch { }
        }) { IsBackground = true, Name = "UserProcess wait " + pid };
        waiter.Start();
    }

    /// <summary>Starts a command line. Throws with a readable message on failure.</summary>
    public static UserProcess Start(string commandLine, string? workingDirectory, IReadOnlyDictionary<string, string>? extraEnv)
    {
        if (workingDirectory != null && !Directory.Exists(workingDirectory))
            throw new DirectoryNotFoundException("The working folder does not exist: " + workingDirectory);

        SafeFileHandle? job = null, outRead = null, outWrite = null, inRead = null, inWrite = null;
        SafeAccessTokenHandleEx? token = null;
        IntPtr envBlock = IntPtr.Zero;
        try
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) throw new InvalidOperationException("CreateJobObject failed: " + Marshal.GetLastWin32Error());
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref limits, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()))
                throw new InvalidOperationException("SetInformationJobObject failed: " + Marshal.GetLastWin32Error());

            if (!CreatePipe(out outRead, out outWrite, IntPtr.Zero, 64 * 1024)) throw new InvalidOperationException("CreatePipe failed.");
            if (!CreatePipe(out inRead, out inWrite, IntPtr.Zero, 0)) throw new InvalidOperationException("CreatePipe failed.");
            SetHandleInformation(outWrite, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT);
            SetHandleInformation(inRead, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT);

            bool elevated = ModuleHost.Elevated;
            Dictionary<string, string> env;
            if (elevated)
            {
                token = GetUserToken();
                env = ReadEnvironmentBlock(token);
            }
            else
            {
                env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
                    env[(string)e.Key] = (string?)e.Value ?? "";
                // Test copies set these for themselves; they must not leak into user tools.
                env.Remove("MKD_DATA_DIR");
                env.Remove("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS");
            }
            if (extraEnv != null) foreach (var kv in extraEnv) env[kv.Key] = kv.Value;
            envBlock = BuildEnvironmentBlock(env);

            char[] cmd = (commandLine + "\0").ToCharArray();
            uint flags = CREATE_SUSPENDED | CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT | CREATE_NEW_PROCESS_GROUP;
            PROCESS_INFORMATION pi;
            lock (CreateLock)
            {
                if (elevated)
                {
                    var si = new STARTUPINFO
                    {
                        cb = Marshal.SizeOf<STARTUPINFO>(),
                        dwFlags = STARTF_USESTDHANDLES,
                        hStdInput = inRead.DangerousGetHandle(),
                        hStdOutput = outWrite.DangerousGetHandle(),
                        hStdError = outWrite.DangerousGetHandle()
                    };
                    if (!CreateProcessWithTokenW(token!, 0, null, cmd, flags, envBlock, workingDirectory, ref si, out pi))
                        throw new InvalidOperationException("Could not start the command as your user (CreateProcessWithTokenW error " + Marshal.GetLastWin32Error() + ").");
                }
                else
                {
                    pi = CreateWithHandleList(cmd, flags, envBlock, workingDirectory, inRead, outWrite);
                }
            }

            var process = new SafeProcessHandle(pi.hProcess, true);
            if (!AssignProcessToJobObject(job, pi.hProcess))
            {
                int err = Marshal.GetLastWin32Error();
                try { TerminateProcessHandle(pi.hProcess); } catch { }
                CloseHandle(pi.hThread);
                process.Dispose();
                throw new InvalidOperationException("Could not put the process in a job object (error " + err + ").");
            }
            ResumeThread(pi.hThread);
            CloseHandle(pi.hThread);

            // Our copies of the child's ends: closing them lets the read side see EOF when the tree exits.
            outWrite.Dispose();
            inRead.Dispose();
            var result = new UserProcess(job, process, pi.dwProcessId, inWrite, outRead);
            job = null; outRead = null; inWrite = null;
            return result;
        }
        finally
        {
            job?.Dispose();
            outRead?.Dispose();
            outWrite?.Dispose();
            inRead?.Dispose();
            inWrite?.Dispose();
            token?.Dispose();
            if (envBlock != IntPtr.Zero) Marshal.FreeHGlobal(envBlock);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr process, uint code);

    private static void TerminateProcessHandle(IntPtr process) => TerminateProcess(process, 1);

    private static PROCESS_INFORMATION CreateWithHandleList(char[] cmd, uint flags, IntPtr env, string? cwd, SafeFileHandle stdin, SafeFileHandle stdout)
    {
        IntPtr size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        IntPtr list = Marshal.AllocHGlobal(size);
        IntPtr handles = Marshal.AllocHGlobal(IntPtr.Size * 2);
        try
        {
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) throw new InvalidOperationException("InitializeProcThreadAttributeList failed.");
            Marshal.WriteIntPtr(handles, 0, stdin.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, stdout.DangerousGetHandle());
            if (!UpdateProcThreadAttribute(list, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles, (IntPtr)(IntPtr.Size * 2), IntPtr.Zero, IntPtr.Zero))
                throw new InvalidOperationException("UpdateProcThreadAttribute failed.");
            var si = new STARTUPINFOEX
            {
                StartupInfo = new STARTUPINFO
                {
                    cb = Marshal.SizeOf<STARTUPINFOEX>(),
                    dwFlags = STARTF_USESTDHANDLES,
                    hStdInput = stdin.DangerousGetHandle(),
                    hStdOutput = stdout.DangerousGetHandle(),
                    hStdError = stdout.DangerousGetHandle()
                },
                lpAttributeList = list
            };
            if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, true, flags | EXTENDED_STARTUPINFO_PRESENT, env, cwd, ref si, out var pi))
            {
                int err = Marshal.GetLastWin32Error();
                throw new InvalidOperationException(err == 2 ? "Program not found." : "Could not start the command (error " + err + ").");
            }
            return pi;
        }
        finally
        {
            DeleteProcThreadAttributeList(list);
            Marshal.FreeHGlobal(list);
            Marshal.FreeHGlobal(handles);
        }
    }

    /// <summary>The token of Explorer in this session, duplicated as a primary token.</summary>
    private static SafeAccessTokenHandleEx GetUserToken()
    {
        ProcessIdToSessionId(Environment.ProcessId, out int mySession);
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            using (p)
            {
                if (!ProcessIdToSessionId(p.Id, out int session) || session != mySession) continue;
                using var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                if (handle.IsInvalid) continue;
                if (!OpenProcessToken(handle, TOKEN_DUPLICATE | TOKEN_QUERY, out var shellToken)) continue;
                using (shellToken)
                {
                    // SecurityImpersonation = 2, TokenPrimary = 1.
                    if (DuplicateTokenEx(shellToken, TOKEN_QUERY | TOKEN_DUPLICATE | TOKEN_ASSIGN_PRIMARY | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID,
                            IntPtr.Zero, 2, 1, out var primary))
                        return primary;
                }
            }
        }
        throw new InvalidOperationException("Explorer is not running, so there is no normal-user token to start the command with.");
    }

    private static Dictionary<string, string> ReadEnvironmentBlock(SafeAccessTokenHandleEx token)
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!CreateEnvironmentBlock(out IntPtr block, token, false)) return env;
        try
        {
            IntPtr p = block;
            while (true)
            {
                string? entry = Marshal.PtrToStringUni(p);
                if (string.IsNullOrEmpty(entry)) break;
                int eq = entry.IndexOf('=', 1);
                if (eq > 0) env[entry[..eq]] = entry[(eq + 1)..];
                p += (entry.Length + 1) * 2;
            }
        }
        finally
        {
            DestroyEnvironmentBlock(block);
        }
        return env;
    }

    private static IntPtr BuildEnvironmentBlock(Dictionary<string, string> env)
    {
        var sb = new StringBuilder();
        foreach (var kv in env.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (kv.Key.Length == 0 || kv.Key.Contains('\0') || kv.Value.Contains('\0')) continue;
            sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\0');
        }
        sb.Append('\0');
        return Marshal.StringToHGlobalUni(sb.ToString());
    }

    /// <summary>Process ids currently in the job (the whole tree).</summary>
    public int[] ProcessIds()
    {
        const int max = 512;
        int size = 8 + IntPtr.Size * max;
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!QueryInformationJobObject(_job, JobObjectBasicProcessIdList, buffer, size, out _)) return new[] { Pid };
            int count = Marshal.ReadInt32(buffer, 4);
            var ids = new int[Math.Min(count, max)];
            for (int i = 0; i < ids.Length; i++) ids[i] = (int)Marshal.ReadIntPtr(buffer, 8 + i * IntPtr.Size);
            return ids;
        }
        catch
        {
            return new[] { Pid };
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Kills every process in the job.</summary>
    public void Kill()
    {
        try { TerminateJobObject(_job, 1); } catch { }
    }

    public bool HasExited => WaitForSingleObject(_process, 0) == 0;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        Kill();
        try { _stdinWrite.Dispose(); } catch { }
        try { _output.Dispose(); } catch { }
        try { _job.Dispose(); } catch { }
        try { _process.Dispose(); } catch { }
    }

    // ---------- Captured runs (git) ----------

    /// <summary>Runs a program to completion as the user and returns (exit code, output). Kills it on timeout.</summary>
    public static async Task<(int Code, string Output)> RunAsync(string exe, string arguments, string? cwd, TimeSpan timeout,
        IReadOnlyDictionary<string, string>? env = null, int maxBytes = 4 * 1024 * 1024)
    {
        using var proc = Start(Quote(exe) + " " + arguments, cwd, env);
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        proc.Exited += code => exited.TrySetResult(code);
        if (proc.HasExited) exited.TrySetResult(GetExitCodeProcess(proc._process, out uint c) ? unchecked((int)c) : -1);

        var reader = Task.Run(() =>
        {
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            try
            {
                int n;
                while ((n = proc.Output.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (ms.Length < maxBytes) ms.Write(buffer, 0, (int)Math.Min(n, maxBytes - ms.Length));
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        });

        if (await Task.WhenAny(exited.Task, Task.Delay(timeout)) != exited.Task)
        {
            proc.Kill();
            throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0} s.");
        }
        // A leftover child holding the pipe open would keep the reader waiting: end the tree.
        if (await Task.WhenAny(reader, Task.Delay(2000)) != reader) proc.Kill();
        return (await exited.Task, await reader);
    }

    public static string Quote(string arg) =>
        arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? arg : "\"" + arg.Replace("\"", "\\\"") + "\"";
}
