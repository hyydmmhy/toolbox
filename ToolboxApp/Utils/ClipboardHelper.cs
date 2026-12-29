using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ToolboxApp.Utils
{
    internal static class ClipboardHelper
    {
        private const uint CfUnicodeText = 13;
        private const uint GmemMoveable = 0x0002;
        // 远程桌面/剪贴板历史/输入法等会短暂占用剪贴板；只试 2~3 次几十毫秒很容易误报占用。
        // 这里在一次调用内按退避节奏重试约 2.7 秒，覆盖短暂的占用窗口。
        private static readonly int[] RetryDelays = { 0, 50, 80, 100, 120, 150, 180, 220, 260, 300, 350, 400, 450 };
        private static volatile string _lastError = string.Empty;

        // 最近一次写入失败的原因（Win32 错误码或 WPF 异常信息），供界面展示与排查。
        internal static string LastError => _lastError;

        public static Task<bool> SetTextAsync(string text) => SetTextIfActiveAsync(text, CancellationToken.None);

        internal static Task<bool> SetTextIfActiveAsync(string text, CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (text == null)
            {
                _lastError = "没有可复制的文本";
                tcs.SetResult(false);
                return tcs.Task;
            }
            // 剪贴板 API 需要 STA 线程；在后台专用线程重试，既不阻塞 UI 线程，也不会因失败卡死。
            var thread = new Thread(() =>
            {
                try
                {
                    _lastError = string.Empty;
                    for (int attempt = 0; attempt < RetryDelays.Length; attempt++)
                    {
                        if (attempt > 0)
                        {
                            // CancellationToken.None 没有可等待句柄，退化为普通休眠。
                            if (cancellationToken.CanBeCanceled)
                            {
                                if (cancellationToken.WaitHandle.WaitOne(RetryDelays[attempt]))
                                    cancellationToken.ThrowIfCancellationRequested();
                            }
                            else Thread.Sleep(RetryDelays[attempt]);
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        // 优先直接写 Win32 剪贴板（单次 Open/Empty/SetData/Close），不经过 WPF 的 OLE 封装；
                        // 最后一次仍失败时再退回 WPF 路径兜底。
                        string error;
                        bool written = TrySetTextWin32(text, out error);
                        if (!written && attempt == RetryDelays.Length - 1)
                            written = TrySetTextWpf(text, out error);
                        if (written)
                        {
                            _lastError = string.Empty;
                            tcs.TrySetResult(true);
                            return;
                        }
                        _lastError = error;
                        Debug.WriteLine("Toolbox clipboard write failed (attempt " + (attempt + 1) + "): " + error);
                    }
                    tcs.TrySetResult(false);
                }
                catch (OperationCanceledException) { tcs.TrySetCanceled(); }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    tcs.TrySetResult(false);
                }
            });
            thread.IsBackground = true;
            thread.Name = "Toolbox clipboard writer";
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return tcs.Task;
        }

        private static bool TrySetTextWin32(string text, out string error)
        {
            error = string.Empty;
            if (!OpenClipboard(IntPtr.Zero))
            {
                int code = Marshal.GetLastWin32Error();
                error = "OpenClipboard 失败，错误码 " + code;
                return false;
            }
            IntPtr handle = IntPtr.Zero;
            try
            {
                if (!EmptyClipboard())
                {
                    error = "EmptyClipboard 失败，错误码 " + Marshal.GetLastWin32Error();
                    return false;
                }
                int bytes = checked((text.Length + 1) * sizeof(char));
                handle = GlobalAlloc(GmemMoveable, (UIntPtr)(uint)bytes);
                if (handle == IntPtr.Zero)
                {
                    error = "GlobalAlloc 失败，错误码 " + Marshal.GetLastWin32Error();
                    return false;
                }
                IntPtr target = GlobalLock(handle);
                if (target == IntPtr.Zero)
                {
                    error = "GlobalLock 失败，错误码 " + Marshal.GetLastWin32Error();
                    return false;
                }
                try
                {
                    char[] characters = text.ToCharArray();
                    Marshal.Copy(characters, 0, target, characters.Length);
                    Marshal.WriteInt16(target, characters.Length * sizeof(char), 0);
                }
                finally { GlobalUnlock(handle); }
                if (SetClipboardData(CfUnicodeText, handle) == IntPtr.Zero)
                {
                    error = "SetClipboardData 失败，错误码 " + Marshal.GetLastWin32Error();
                    return false;
                }
                handle = IntPtr.Zero; // 内存所有权已移交系统，不能再 GlobalFree
                return true;
            }
            finally
            {
                if (handle != IntPtr.Zero) GlobalFree(handle);
                CloseClipboard();
            }
        }

        private static bool TrySetTextWpf(string text, out string error)
        {
            error = string.Empty;
            try
            {
                System.Windows.Clipboard.SetDataObject(text, true);
                return true;
            }
            catch (Exception ex)
            {
                error = "WPF 剪贴板异常：" + ex.Message;
                Debug.WriteLine(ex);
                return false;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenClipboard(IntPtr newOwner);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint format, IntPtr memory);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr memory);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalUnlock(IntPtr memory);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr memory);
    }
}
