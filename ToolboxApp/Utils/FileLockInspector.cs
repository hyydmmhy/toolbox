using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ToolboxApp.Utils
{
    internal sealed class FileLockItem
    {
        public int Pid { get; set; }
        public string ProcessName { get; set; }
        public string Kind { get; set; }
        public string StartTime { get; set; }
        public string Detail { get; set; }
        public bool CanKill { get; set; }
    }

    // 基于 Windows Restart Manager（rstrtmgr.dll）检测占用文件 / 目录的进程。
    internal static class FileLockInspector
    {
        private const int ErrorSuccess = 0;
        private const int ErrorMoreData = 234;
        private const int CchRmMaxAppName = 255;
        private const int CchRmMaxSvcName = 63;
        // 目录模式最多检查的文件数，避免超大目录长时间扫描。
        internal const int MaxFolderFiles = 2000;

        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime
        {
            public uint LowDateTime;
            public uint HighDateTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RmUniqueProcess
        {
            public uint ProcessId;
            public FileTime ProcessStartTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct RmProcessInfo
        {
            public RmUniqueProcess Process;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxAppName + 1)]
            public string AppName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CchRmMaxSvcName + 1)]
            public string ServiceShortName;
            public int ApplicationType;
            public uint AppStatus;
            public uint SessionId;
            [MarshalAs(UnmanagedType.Bool)]
            public bool Restartable;
        }

        private const int RmService = 3;
        private const int RmExplorer = 4;
        private const int RmCritical = 1000;

        private static readonly int CurrentProcessId = Process.GetCurrentProcess().Id;

        // 这些系统进程不能结束，其余进程（含 Restart Manager 标为 critical 的无窗口控制台进程）允许结束。
        private static readonly HashSet<string> ProtectedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System", "Idle", "Registry", "Memory Compression", "smss", "csrss", "wininit",
            "services", "lsass", "winlogon", "svchost", "fontdrvhost", "dwm"
        };

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmStartSession(out uint sessionHandle, int sessionFlags, StringBuilder sessionKey);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmEndSession(uint sessionHandle);

        [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
        private static extern int RmRegisterResources(
            uint sessionHandle,
            uint nFiles,
            [In, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] fileNames,
            uint nApplications,
            IntPtr applications,
            uint nServices,
            IntPtr serviceNames);

        [DllImport("rstrtmgr.dll")]
        private static extern int RmGetList(
            uint sessionHandle,
            out uint procInfoNeeded,
            ref uint procInfo,
            [In, Out] RmProcessInfo[] affectedApps,
            out uint rebootReasons);

        /// <summary>
        /// 查询占用指定文件（或目录内文件）的进程。
        /// 目录模式返回哪些进程占用了目录内的文件，truncated 表示文件数超过上限被截断。
        /// </summary>
        internal static List<FileLockItem> Find(string path, out int fileCount, out bool truncated)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径不能为空");
            string fullPath = Path.GetFullPath(path.Trim());
            string[] files;
            truncated = false;
            if (Directory.Exists(fullPath))
            {
                var all = EnumerateFilesSafe(fullPath, MaxFolderFiles + 1);
                truncated = all.Count > MaxFolderFiles;
                files = new string[Math.Min(all.Count, MaxFolderFiles)];
                all.CopyTo(0, files, 0, files.Length);
            }
            else if (File.Exists(fullPath))
            {
                files = new[] { fullPath };
            }
            else
            {
                throw new FileNotFoundException("文件或目录不存在", fullPath);
            }
            fileCount = files.Length;
            var result = new List<FileLockItem>();
            if (files.Length == 0) return result;

            uint session;
            var key = new StringBuilder(64);
            int rc = RmStartSession(out session, 0, key);
            if (rc != ErrorSuccess)
                throw new InvalidOperationException("无法启动 Restart Manager 会话（错误码 " + rc + "）");
            try
            {
                rc = RmRegisterResources(session, (uint)files.Length, files, 0, IntPtr.Zero, 0, IntPtr.Zero);
                if (rc != ErrorSuccess)
                    throw new InvalidOperationException("注册文件失败（错误码 " + rc + "）");

                uint needed = 0;
                uint count = 0;
                uint reasons;
                rc = RmGetList(session, out needed, ref count, null, out reasons);
                if (rc == ErrorSuccess && needed == 0) return result;
                if (rc != ErrorMoreData && rc != ErrorSuccess)
                    throw new InvalidOperationException("查询占用进程失败（错误码 " + rc + "）");
                if (needed == 0) return result;

                count = needed;
                var infos = new RmProcessInfo[count];
                rc = RmGetList(session, out needed, ref count, infos, out reasons);
                if (rc == ErrorMoreData && needed > count)
                {
                    // 两次调用之间占用进程变多，按新数量重试一次。
                    count = needed;
                    infos = new RmProcessInfo[count];
                    rc = RmGetList(session, out needed, ref count, infos, out reasons);
                }
                if (rc != ErrorSuccess)
                    throw new InvalidOperationException("查询占用进程失败（错误码 " + rc + "）");

                var seen = new HashSet<int>();
                for (int i = 0; i < count && i < infos.Length; i++)
                {
                    var item = ToItem(infos[i]);
                    if (item != null && seen.Add(item.Pid)) result.Add(item);
                }
            }
            finally
            {
                RmEndSession(session);
            }
            result.Sort((a, b) => string.Compare(a.ProcessName, b.ProcessName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        private static FileLockItem ToItem(RmProcessInfo info)
        {
            int pid = (int)info.Process.ProcessId;
            if (pid <= 0) return null;
            string appName = (info.AppName ?? "").Trim();
            string service = (info.ServiceShortName ?? "").Trim();

            var item = new FileLockItem
            {
                Pid = pid,
                ProcessName = "PID " + pid,
                Kind = "进程",
                Detail = "",
                StartTime = "",
                CanKill = true
            };

            try
            {
                long fileTime = ((long)info.Process.ProcessStartTime.HighDateTime << 32) |
                                info.Process.ProcessStartTime.LowDateTime;
                if (fileTime > 0)
                    item.StartTime = DateTime.FromFileTime(fileTime).ToString("yyyy-MM-dd HH:mm:ss");
            }
            catch { }

            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    item.ProcessName = process.ProcessName;
                    if (string.IsNullOrEmpty(item.StartTime))
                    {
                        try { item.StartTime = process.StartTime.ToString("yyyy-MM-dd HH:mm:ss"); }
                        catch { }
                    }
                    try { item.Detail = process.MainModule.FileName; }
                    catch { }
                }
            }
            catch
            {
                if (!string.IsNullOrEmpty(appName)) item.ProcessName = appName;
            }

            if (!string.IsNullOrEmpty(appName) && item.ProcessName.StartsWith("PID ", StringComparison.Ordinal))
                item.ProcessName = appName;

            switch (info.ApplicationType)
            {
                case RmService:
                    item.Kind = string.IsNullOrEmpty(service) ? "服务" : "服务：" + service;
                    if (string.IsNullOrEmpty(item.Detail) && !string.IsNullOrEmpty(service))
                        item.Detail = "服务 " + service;
                    // 服务宿主进程常被多个服务共用，直接结束可能影响系统，交给服务管理器处理。
                    item.CanKill = false;
                    break;
                case RmExplorer:
                    item.Kind = "资源管理器";
                    break;
                case RmCritical:
                    // RM 会把无窗口的控制台程序也标成 critical，只有真正的系统核心进程才禁止结束。
                    if (ProtectedProcessNames.Contains(item.ProcessName))
                        item.Kind = "系统关键进程";
                    break;
            }
            if (ProtectedProcessNames.Contains(item.ProcessName))
            {
                item.CanKill = false;
                if (item.Kind == "进程") item.Kind = "系统关键进程";
            }
            // 工具箱自身进程不能被结束，否则点一下就把自己杀掉了。
            if (pid == CurrentProcessId)
            {
                item.Kind = "当前程序（工具箱）";
                item.CanKill = false;
            }
            return item;
        }

        private static List<string> EnumerateFilesSafe(string root, int limit)
        {
            var result = new List<string>();
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0 && result.Count < limit)
            {
                var dir = stack.Pop();
                try
                {
                    foreach (var file in Directory.GetFiles(dir))
                    {
                        result.Add(file);
                        if (result.Count >= limit) break;
                    }
                    foreach (var sub in Directory.GetDirectories(dir)) stack.Push(sub);
                }
                catch { }
            }
            return result;
        }

        internal static bool TryKill(int pid, out string error)
        {
            error = null;
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    process.Kill();
                    process.WaitForExit(3000);
                }
                return true;
            }
            catch (ArgumentException)
            {
                error = "进程已退出";
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);

        private const int MoveFileDelayUntilReboot = 0x4;

        internal static bool TryDeleteFile(string path, out string error)
        {
            error = null;
            try
            {
                if (!File.Exists(path)) { error = "文件不存在"; return false; }
                try
                {
                    var attributes = File.GetAttributes(path);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                }
                catch { }
                File.Delete(path);
                return !File.Exists(path);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // 被加载的 DLL/EXE 允许在占用状态下改名（原文件名立即释放），这是处理顽固占用文件的关键一步。
        internal static string TryRenameLockedFile(string path, out string error)
        {
            error = null;
            if (!File.Exists(path)) { error = "文件不存在"; return null; }
            string dir = Path.GetDirectoryName(path) ?? "";
            string name = Path.GetFileName(path);
            for (int i = 0; i < 20; i++)
            {
                string suffix = DateTime.Now.ToString("yyyyMMddHHmmss") + (i == 0 ? "" : "_" + i);
                string target = Path.Combine(dir, name + "." + suffix + ".old");
                if (File.Exists(target)) continue;
                try
                {
                    File.Move(path, target);
                    return target;
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    return null;
                }
            }
            error = "无法生成可用的新文件名";
            return null;
        }

        // 写入 PendingFileRenameOperations，重启时由系统在开机早期删除，早于各类自启动程序重新占用。
        internal static bool ScheduleDeleteOnReboot(string path, out string error)
        {
            error = null;
            if (MoveFileEx(path, null, MoveFileDelayUntilReboot)) return true;
            int code = Marshal.GetLastWin32Error();
            error = code == 5 ? "需要以管理员身份运行工具箱" : "Win32 错误码 " + code;
            return false;
        }

        /// <summary>
        /// 解锁并删除单个文件。Success 表示原文件路径已释放（已删除或已改名）。
        /// 流程：直接删除 → 改名并安排重启后删除 → 结束可结束的占用进程后重试 → 原路径安排重启后删除。
        /// </summary>
        internal static (bool Success, string Message) UnlockAndDelete(string path)
        {
            if (!File.Exists(path)) return (true, "文件已不存在。");

            // 1. 直接删除
            if (TryDeleteFile(path, out _))
                return (true, "已删除文件。");

            // 2. 改名（不改进程也能释放原文件名），再删除 / 安排重启后删除
            string renamed = TryRenameLockedFile(path, out string renameError);
            if (renamed != null)
            {
                if (TryDeleteFile(renamed, out _))
                    return (true, "已改名为 " + Path.GetFileName(renamed) + " 并删除。");
                return (true, RenameResultMessage(renamed));
            }

            // 3. 结束可结束的占用进程后重试
            var notes = new StringBuilder();
            var lockers = Find(path, out _, out _);
            var killable = lockers.Where(i => i.CanKill && i.Pid != CurrentProcessId).ToList();
            if (killable.Count > 0)
            {
                foreach (var item in killable)
                {
                    if (TryKill(item.Pid, out _))
                        notes.AppendLine("已结束占用进程 " + item.ProcessName + "（PID " + item.Pid + "）");
                }
                System.Threading.Thread.Sleep(300);
                if (!File.Exists(path))
                {
                    notes.Append("文件已删除。");
                    return (true, notes.ToString());
                }
                if (TryDeleteFile(path, out _))
                {
                    notes.Append("已删除文件。");
                    return (true, notes.ToString());
                }
                renamed = TryRenameLockedFile(path, out renameError);
                if (renamed != null)
                {
                    if (TryDeleteFile(renamed, out _))
                        notes.Append("已改名为 " + Path.GetFileName(renamed) + " 并删除。");
                    else
                        notes.Append(RenameResultMessage(renamed));
                    return (true, notes.ToString());
                }
            }

            // 4. 原路径安排重启后删除
            if (ScheduleDeleteOnReboot(path, out string scheduleError))
            {
                notes.Append("文件仍被占用，已安排重启后自动删除。");
                return (false, notes.ToString());
            }

            // 5. 失败原因汇总
            notes.Append("无法删除文件。");
            notes.Append("直接删除失败；改名为 .old 失败（" + renameError + "）；重启后删除失败（" + scheduleError + "）。");
            return (false, notes.ToString());
        }

        private static string RenameResultMessage(string renamedPath)
        {
            string renamedName = Path.GetFileName(renamedPath);
            if (ScheduleDeleteOnReboot(renamedPath, out string scheduleError))
                return "原文件已改名为「" + renamedName + "」，原文件名已释放；已安排重启后自动删除该改名文件。";
            return "原文件已改名为「" + renamedName + "」，原文件名已释放；但未能安排重启后删除（" +
                scheduleError + "），请在重启后手动删除该改名文件。";
        }
    }
}
