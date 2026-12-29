using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace ToolboxApp.Utils
{
    // CommonDialog 的 ShowDialog 没有 CancellationToken；只关闭当前工具栏拥有的本线程模态对话框。
    internal sealed class ScreenshotSaveDialogCancellation : IDisposable
    {
        private readonly Dispatcher _dispatcher;
        private readonly IntPtr _owner;
        private readonly uint _thread;
        private CancellationTokenRegistration _registration;
        private DispatcherTimer _timer;
        private bool _active = true;

        internal ScreenshotSaveDialogCancellation(Window owner, CancellationToken token)
        {
            _dispatcher = owner.Dispatcher;
            _owner = new WindowInteropHelper(owner).Handle;
            _thread = GetWindowThreadProcessId(_owner, out _);
            _registration = token.Register(() =>
            {
                if (!_dispatcher.HasShutdownStarted)
                    _dispatcher.BeginInvoke(new Action(StartClosing), DispatcherPriority.Send);
            });
        }

        private void StartClosing()
        {
            if (!_active) return;
            CloseOwnedPopup();
            if (_timer != null) return;
            // 也覆盖刚创建对话框、或正在显示“确认覆盖”子对话框的情况。
            _timer = new DispatcherTimer(DispatcherPriority.Send, _dispatcher) { Interval = TimeSpan.FromMilliseconds(50) };
            _timer.Tick += (sender, args) => CloseOwnedPopup();
            _timer.Start();
        }

        private void CloseOwnedPopup()
        {
            if (!_active || _owner == IntPtr.Zero || _thread == 0) return;
            IntPtr target = IntPtr.Zero;
            int deepest = 0, visited = 0;
            // Common Item Dialog 不一定出现在 GetLastActivePopup 的返回链，按线程枚举后严格筛选 owner。
            EnumThreadWindows(_thread, (popup, data) =>
            {
                if (++visited > 128) return false;
                if (popup == _owner || GetWindowThreadProcessId(popup, out _) != _thread) return true;
                var name = new StringBuilder(64);
                GetClassName(popup, name, name.Capacity);
                if (name.ToString() != "#32770") return true;
                IntPtr ancestor = popup;
                for (int depth = 1; depth <= 16 && ancestor != IntPtr.Zero; depth++)
                {
                    ancestor = GetWindow(ancestor, 4); // GW_OWNER
                    if (ancestor != _owner) continue;
                    if (depth > deepest) { target = popup; deepest = depth; }
                    break;
                }
                return true;
            }, IntPtr.Zero);
            if (target != IntPtr.Zero) PostMessage(target, 0x0010, IntPtr.Zero, IntPtr.Zero);
        }

        public void Dispose()
        {
            _active = false;
            _timer?.Stop();
            _registration.Dispose();
        }

        private delegate bool EnumThreadWindow(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumThreadWindows(uint thread, EnumThreadWindow callback, IntPtr data);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int length);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    }
}
