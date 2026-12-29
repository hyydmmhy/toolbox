using System;
using System.Threading;
using System.Windows;
using ToolboxApp.Utils;

namespace ToolboxApp
{
    public partial class App : Application
    {
        private static Mutex _mutex;
        private static EventWaitHandle _showEvent;
        private Thread _waitThread;

        protected override void OnStartup(StartupEventArgs e)
        {
            _mutex = new Mutex(true, "ToolboxApp_SingleInstance", out bool createdNew);
            if (!createdNew)
            {
                // 通知已运行的实例显示窗口
                try
                {
                    var evt = EventWaitHandle.OpenExisting("ToolboxApp_ShowWindow");
                    evt.Set();
                }
                catch { }
                Shutdown();
                return;
            }

            // 创建事件，等待其他实例的唤起信号
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "ToolboxApp_ShowWindow");
            _waitThread = new Thread(() =>
            {
                while (_showEvent.WaitOne())
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        var win = MainWindow;
                        if (win == null) return;
                        // 截图遮罩期间不响应外部唤起，避免主窗口被拉起挡住选区。
                        if (win is MainWindow main && main.IsCaptureHideActive) return;
                        win.Show();
                        win.WindowState = WindowState.Normal;
                        win.Activate();
                    }));
                }
            });
            _waitThread.IsBackground = true;
            _waitThread.Start();

            base.OnStartup(e);

            ThemeManager.Initialize();
            var mainWin = new MainWindow();
            MainWindow = mainWin;

            if (Array.IndexOf(e.Args, "--minimized") < 0)
                mainWin.Show();

            // 桌面集成功能在独立 STA 消息线程初始化，主窗口可以继续响应输入。
            SysMenu.SysMenuService.Initialize(mainWin.InitializeTrayIcon());
            mainWin.InitializeScreenshotOcr();
        }
    }
}
