using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace ToolboxApp.Utils
{
    // 托盘和 WinForms 系统菜单共享独立的 STA 消息循环，避免占用主窗口的 Dispatcher。
    internal static class DesktopUiThread
    {
        private static readonly TaskCompletionSource<Dispatcher> Ready = new TaskCompletionSource<Dispatcher>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private static readonly TaskCompletionSource<bool> Stopped = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        private static readonly Lazy<Task<Dispatcher>> Startup = new Lazy<Task<Dispatcher>>(Start);

        private static Task<Dispatcher> Start()
        {
            var thread = new Thread(() =>
            {
                try
                {
                    Ready.TrySetResult(Dispatcher.CurrentDispatcher);
                    Dispatcher.Run();
                }
                catch (Exception ex) { Ready.TrySetException(ex); }
                finally { Stopped.TrySetResult(true); }
            }) { IsBackground = true, Name = "Toolbox desktop services" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return Ready.Task;
        }

        internal static async Task InvokeAsync(Action action)
        {
            var dispatcher = await Startup.Value.ConfigureAwait(false);
            await dispatcher.InvokeAsync(action).Task.ConfigureAwait(false);
        }

        internal static async Task ShutdownAsync()
        {
            if (!Startup.IsValueCreated) return;
            var dispatcher = await Startup.Value.ConfigureAwait(false);
            dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
            await Stopped.Task.ConfigureAwait(false);
        }
    }
}
