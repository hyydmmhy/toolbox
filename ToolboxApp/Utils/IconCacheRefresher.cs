using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace ToolboxApp.Utils
{
    internal static class IconCacheRefresher
    {
        private static readonly IntPtr HwndBroadcast = new IntPtr(0xFFFF);
        private const uint WmSettingChange = 0x001A;
        private const uint SmtoAbortIfHung = 0x0002;
        private const int ShcneAssocChanged = 0x08000000;
        private const uint ShcnfIdList = 0x0000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam,
            string lParam, uint flags, uint timeout, out UIntPtr result);

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        public static void Refresh()
        {
            string executable = Path.Combine(Environment.SystemDirectory, "ie4uinit.exe");
            using (var process = Process.Start(new ProcessStartInfo(executable, "-show")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            }))
            {
                if (process == null) throw new InvalidOperationException("无法启动 Windows 图标刷新程序");
                if (!process.WaitForExit(10000)) throw new TimeoutException("Windows 图标刷新程序未及时完成");
                if (process.ExitCode != 0)
                    throw new InvalidOperationException($"Windows 图标刷新程序的退出码为 {process.ExitCode}");
            }

            // 继续通知 Shell，使资源管理器重新加载文件关联图标。
            SendMessageTimeout(HwndBroadcast, WmSettingChange, UIntPtr.Zero, "ShellState", SmtoAbortIfHung, 300, out _);
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
        }
    }
}
