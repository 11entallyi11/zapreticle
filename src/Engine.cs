using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;

namespace ZapretTrayManager
{
    public sealed class Settings
    {
        public Settings() { terminal_effects = true; close_to_tray = true; }
        public string selected { get; set; }
        public bool auto_start { get; set; }
        public bool auto_enable { get; set; }
        public string theme { get; set; }
        public bool terminal_effects { get; set; }
        public bool close_to_tray { get; set; }
        public string[] vpn_exclude { get; set; }

        internal static Settings Load(string state)
        {
            string path = Path.Combine(state, "settings.json");
            return File.Exists(path) ? new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path)) :
                new Settings { selected = "general.bat" };
        }

        internal static Settings LoadForStartup(string state, out bool recovered)
        {
            recovered = false;
            try { return Load(state) ?? new Settings { selected = "general.bat" }; }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            string path = Path.Combine(state, "settings.json");
            File.Move(path, Path.Combine(state, "settings.corrupt-" + Guid.NewGuid().ToString("N") + ".json"));
            recovered = true;
            return new Settings { selected = "general.bat" };
        }

        internal void Save(string state)
        {
            Package.WriteText(Path.Combine(state, "settings.json"), new JavaScriptSerializer().Serialize(this));
        }
    }

    internal sealed class Engine : IDisposable
    {
        readonly Package package;
        SafeFileHandle job;
        Process launcher;
        DateTime launchTime;
        internal string Log { get { return Path.Combine(package.State, "last-winws-error.txt"); } }
        internal bool Running { get { return launcher != null && !launcher.HasExited; } }
        internal bool StartFailed { get { return launcher != null && launcher.HasExited; } }
        internal bool Ready { get { return Running && DateTime.UtcNow - launchTime > TimeSpan.FromSeconds(1); } }
        internal static bool IsAdmin
        {
            get
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        internal Engine(Package package)
        {
            this.package = package;
        }

        internal static bool OtherEngineRunning()
        {
            foreach (string name in new[] { "winws", "winws2" })
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    if (processes.Any(IsAlive)) return true;
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            return false;
        }

        static bool IsAlive(Process process)
        {
            try { return !process.HasExited; }
            catch (InvalidOperationException) { return false; }
            catch (Win32Exception error)
            {
                if (error.NativeErrorCode == 87) return false;
                if (error.NativeErrorCode == 5) return true;
                throw;
            }
        }

        internal string Prepare(string strategy, Settings settings)
        {
            if (!package.Strategies().Contains(strategy, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("Выберите стратегию zapret 2.");
            var input = File.ReadAllLines(Path.Combine(package.Root, strategy), Encoding.UTF8);
            int launch = Array.FindIndex(input, line => Regex.IsMatch(line.TrimStart(),
                @"^start\s+""[^""]+""\s+/min\s+""%BIN%winws2\.exe""\s+", RegexOptions.IgnoreCase));
            if (launch < 0)
                throw new InvalidDataException("В стратегии не найдена команда запуска winws2.exe.");

            var body = input.Skip(launch).Select(line => line.Trim()).Where(line => line.Length > 0).ToArray();
            if (body.Skip(1).Any(line => !line.StartsWith("--", StringComparison.Ordinal) &&
                !Regex.IsMatch(line, @"^%YoutubeWSProfile%\s+\^$", RegexOptions.IgnoreCase)) ||
                body.Take(body.Length - 1).Any(line => !line.EndsWith("^", StringComparison.Ordinal)) ||
                body.Last().EndsWith("^", StringComparison.Ordinal))
                throw new InvalidDataException("Формат команды стратегии изменился.");
            body[0] = Regex.Replace(body[0], @"^start\s+""[^""]+""\s+/min\s+", "", RegexOptions.IgnoreCase);

            var exclusions = new List<string>();
            foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!(settings.vpn_exclude ?? new string[0]).Contains(network.Id, StringComparer.OrdinalIgnoreCase))
                    continue;
                var ipv4 = network.GetIPProperties().GetIPv4Properties();
                var ipv6 = network.GetIPProperties().GetIPv6Properties();
                if (ipv4 != null) exclusions.Add("ifIdx != " + ipv4.Index);
                if (ipv6 != null) exclusions.Add("ifIdx != " + ipv6.Index);
            }
            if (exclusions.Count > 0)
            {
                string filter = " --wf-raw-part=\"" + String.Join(" and ", exclusions.Distinct()) + "\"";
                body[0] = body[0].EndsWith("^", StringComparison.Ordinal) ?
                    body[0].TrimEnd('^', ' ') + filter + " ^" : body[0] + filter;
            }

            // Use the upstream routines that populate the strategy's variables.
            // The tray manager handles updates itself and does not change Windows TCP settings.
            var script = new List<string> {
                "@echo off", "setlocal DisableDelayedExpansion", "chcp 65001 > nul",
                "cd /d \"%~dp0..\" || exit /b 1",
                "set \"BIN=%CD%\\bin\\\"", "set \"LISTS=%CD%\\lists\\\"", "set \"LUA=%CD%\\lua\\\""
            };
            foreach (var line in input.Take(launch))
            {
                var command = line.Trim();
                if (Regex.IsMatch(command, @"^call service\.bat load_(?:game_filter|youtube_ws|user_lists)$",
                    RegexOptions.IgnoreCase))
                    script.Add(command);
            }
            script.Add("chcp 65001 > nul");
            script.Add("cd /d \"%BIN%\" || exit /b 1");
            body[0] = ">> \"%~dp0last-winws-error.txt\" 2>&1 " + body[0];
            script.AddRange(body);
            script.Add("exit /b %errorlevel%");
            string path = Path.Combine(package.State, "run-strategy.bat");
            Package.WriteText(path, String.Join("\r\n", script) + "\r\n");
            return path;
        }

        internal void Start(string strategy, Settings settings)
        {
            if (Running) return;
            if (OtherEngineRunning()) throw new InvalidOperationException(
                "Обнаружен запущенный winws или winws2. Завершите его через программу, которая его запустила.");
            Stop();
            var script = Prepare(strategy, settings);
            File.WriteAllText(Log, "");
            var command = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            var line = new StringBuilder("\"" + command + "\" /d /s /c \"\"" + script + "\"\"");
            job = Native.CreateKillOnCloseJob();
            try
            {
                launcher = Native.StartInJob(job, command, line, package.Root);
                launchTime = DateTime.UtcNow;
            }
            catch { Stop(); throw; }
        }

        internal void Stop()
        {
            if (job != null)
            {
                try { Native.Drain(job); }
                finally { job.Dispose(); job = null; }
            }
            if (launcher == null) return;
            try { launcher.WaitForExit(2000); }
            finally { launcher.Dispose(); launcher = null; }
        }

        static readonly string[] EngineNames = { "winws", "winws2" };

        bool IsInstallationFile(string path, string name)
        {
            if (String.IsNullOrEmpty(path)) return false;
            var file = Path.Combine(package.Root, "bin", name);
            return String.Equals(Path.GetFullPath(path), file, StringComparison.OrdinalIgnoreCase);
        }

        internal bool HasInstallationEngine()
        {
            return VisitInstallationEngines(process => true);
        }

        bool VisitInstallationEngines(Func<Process, bool> visit)
        {
            bool found = false;
            foreach (var name in EngineNames)
            {
                var processes = Process.GetProcessesByName(name);
                try
                {
                    foreach (var process in processes)
                    {
                        if (!IsInstallationFile(Native.ExecutablePath(process.Id), name + ".exe")) continue;
                        if (visit(process)) found = true;
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            return found;
        }

        internal bool StopInstallation()
        {
            Stop();
            StopLocalService("zapret", EngineNames.Select(name => name + ".exe").ToArray());
            VisitInstallationEngines(process =>
            {
                try
                {
                    if (process.HasExited) return false;
                    process.Kill();
                    if (!process.WaitForExit(3000))
                        throw new IOException("Процесс " + process.ProcessName + " ещё удерживает папку zapret.");
                    return true;
                }
                catch (InvalidOperationException) { return false; }
                catch (Win32Exception error)
                {
                    if (!IsAlive(process)) return false;
                    throw new IOException("Не удалось остановить zapret из этой папки. Проверьте права администратора.", error);
                }
            });
            if (HasInstallationEngine()) throw new IOException("В этой папке всё ещё есть запущенный winws.");
            // A driver in this portable folder can hold the SYS file after winws exits.
            return OtherEngineRunning() || TryStopDrivers(driver => StopLocalService(driver, "WinDivert64.sys", "WinDivert32.sys"));
        }

        internal static bool TryStopDrivers(Action<string> stop)
        {
            bool stopped = true;
            foreach (string driver in new[] { "WinDivert", "WinDivert14" })
            {
                try { stop(driver); }
                catch (IOException) { stopped = false; }
                catch (UnauthorizedAccessException) { stopped = false; }
                catch (System.Security.SecurityException) { stopped = false; }
            }
            return stopped;
        }

        void StopLocalService(string name, params string[] fileNames)
        {
            string image;
            using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name))
                image = key == null ? null : key.GetValue("ImagePath") as string;
            if (String.IsNullOrWhiteSpace(image)) return;
            image = Environment.ExpandEnvironmentVariables(image.Trim());
            if (image.StartsWith(@"\??\", StringComparison.Ordinal)) image = image.Substring(4);
            else if (image.StartsWith(@"\\?\", StringComparison.Ordinal)) image = image.Substring(4);
            bool owned = fileNames.Select(file => Path.Combine(package.Root, "bin", file)).Any(path =>
                image.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                image.Equals("\"" + path + "\"", StringComparison.OrdinalIgnoreCase) ||
                image.StartsWith("\"" + path + "\" ", StringComparison.OrdinalIgnoreCase) ||
                image.StartsWith(path + " ", StringComparison.OrdinalIgnoreCase));
            if (!owned) return;
            using (var service = new ServiceController(name))
            {
                try
                {
                    var state = service.Status;
                    if (state == ServiceControllerStatus.Stopped) return;
                    if (state != ServiceControllerStatus.StopPending) service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(4));
                }
                catch (System.ServiceProcess.TimeoutException error)
                {
                    throw new IOException("Служба " + name + " не остановилась за отведённое время.", error);
                }
                catch (InvalidOperationException error)
                {
                    throw new IOException("Не удалось остановить службу " + name + " из этой папки. Проверьте права администратора.", error);
                }
            }
        }

        public void Dispose() { Stop(); }
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Limits
        {
            public long Cpu1, Cpu2;
            public uint Flags;
            public UIntPtr Min, Max;
            public uint Processes;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimits
        {
            public Limits Basic;
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Startup
        {
            public uint Size;
            public IntPtr Reserved, Desktop, Title;
            public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
            public ushort Show, ReservedSize;
            public IntPtr ReservedData, Input, Output, Error;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ProcessInfo
        {
            public IntPtr Process, Thread;
            public uint ProcessId, ThreadId;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Accounting
        {
            public long UserTime, KernelTime, PeriodUserTime, PeriodKernelTime;
            public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
        }
        [DllImport("kernel32", SetLastError = true)]
        static extern SafeFileHandle CreateJobObject(IntPtr attributes, IntPtr name);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimits value, int size);
        [DllImport("kernel32", SetLastError = true)]
        static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
        [DllImport("kernel32")]
        static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
        [DllImport("kernel32")]
        static extern bool QueryInformationJobObject(SafeFileHandle job, int type, out Accounting value, int size, IntPtr written);
        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr processAttributes,
            IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string directory,
            ref Startup startup, out ProcessInfo process);
        [DllImport("kernel32", SetLastError = true)]
        static extern uint ResumeThread(IntPtr thread);
        [DllImport("kernel32")]
        static extern bool TerminateProcess(IntPtr process, uint code);
        [DllImport("kernel32")]
        static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32")]
        static extern SafeFileHandle OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder name, ref int length);

        internal static string ExecutablePath(int id)
        {
            using (var process = OpenProcess(0x1000, false, id)) // PROCESS_QUERY_LIMITED_INFORMATION
            {
                int length = 32768;
                var path = new StringBuilder(length);
                return !process.IsInvalid && QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : null;
            }
        }

        internal static void Drain(SafeFileHandle job)
        {
            if (!TerminateJobObject(job, 0)) return;
            var clock = Stopwatch.StartNew();
            Accounting state;
            while (clock.ElapsedMilliseconds < 1500 &&
                QueryInformationJobObject(job, 1, out state, Marshal.SizeOf(typeof(Accounting)), IntPtr.Zero) &&
                state.ActiveProcesses != 0)
                Thread.Sleep(20);
        }

        internal static SafeFileHandle CreateKillOnCloseJob()
        {
            var job = CreateJobObject(IntPtr.Zero, IntPtr.Zero);
            var limits = new ExtendedLimits();
            limits.Basic.Flags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!job.IsInvalid && SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf(limits)))
                return job;
            var error = new Win32Exception();
            job.Dispose();
            throw error;
        }

        internal static Process StartInJob(SafeFileHandle job, string app, StringBuilder command, string directory)
        {
            ProcessInfo info;
            var startup = new Startup { Size = (uint)Marshal.SizeOf(typeof(Startup)) };
            const uint createSuspended = 4;
            const uint createNoWindow = 0x08000000;
            if (!CreateProcess(app, command, IntPtr.Zero, IntPtr.Zero, false,
                createSuspended | createNoWindow, IntPtr.Zero, directory, ref startup, out info))
                throw new Win32Exception();
            Process process = null;
            try
            {
                if (!AssignProcessToJobObject(job, info.Process)) throw new Win32Exception();
                process = Process.GetProcessById((int)info.ProcessId);
                if (ResumeThread(info.Thread) == UInt32.MaxValue) throw new Win32Exception();
                return process;
            }
            catch
            {
                TerminateProcess(info.Process, 1);
                if (process != null) process.Dispose();
                throw;
            }
            finally { CloseHandle(info.Thread); CloseHandle(info.Process); }
        }
    }
}
