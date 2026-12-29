using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace ToolboxApp.Utils
{
    internal sealed class ScreenshotOcrHotkey : IDisposable
    {
        private const int HotkeyMessage = 0x0312;
        private const uint NoRepeat = 0x4000;
        private readonly SemaphoreSlim _updates = new SemaphoreSlim(1, 1);
        private readonly string _settingsPath;
        private readonly string _defaultGesture;
        private readonly int _firstHotkeyId;
        private readonly int _secondHotkeyId;
        private Window _owner;
        private HwndSource _source;
        private IntPtr _handle;
        private Task _initialization;
        private int _registeredId;
        private int _pendingId;
        private Key _registeredKey;
        private ModifierKeys _registeredModifiers;
        private volatile bool _disposed;

        public event Action Pressed;
        public event Action Changed;
        public string GestureText { get; private set; }
        public string Error { get; private set; } = string.Empty;

        public ScreenshotOcrHotkey() : this("screenshot-ocr-hotkey.txt", "Ctrl+Alt+O", 0x5201) { }

        public ScreenshotOcrHotkey(string settingsFileName = "screenshot-ocr-hotkey.txt",
            string defaultGesture = "Ctrl+Alt+O", int firstHotkeyId = 0x5201)
        {
            if (string.IsNullOrWhiteSpace(settingsFileName) || settingsFileName == "." || settingsFileName == ".." ||
                Path.GetFileName(settingsFileName) != settingsFileName ||
                settingsFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("快捷键配置名称必须是有效文件名", nameof(settingsFileName));
            if (firstHotkeyId <= 0 || firstHotkeyId >= 0xBFFF)
                throw new ArgumentOutOfRangeException(nameof(firstHotkeyId));
            KeyGesture gesture;
            string canonical;
            string error;
            if (!TryParse(defaultGesture, out gesture, out canonical, out error))
                throw new ArgumentException(error, nameof(defaultGesture));
            _defaultGesture = canonical;
            GestureText = canonical;
            _firstHotkeyId = firstHotkeyId;
            _secondHotkeyId = firstHotkeyId + 1;
            _settingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Toolbox", settingsFileName);
        }

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnregisterHotKey(IntPtr window, int id);

        public Task InitializeAsync(Window owner)
        {
            if (owner == null) throw new ArgumentNullException(nameof(owner));
            owner.Dispatcher.VerifyAccess();
            if (_disposed) return Task.CompletedTask;
            if (_owner != null && _owner != owner)
                throw new InvalidOperationException("快捷键已关联其他窗口");
            _owner = owner;
            return _initialization ?? (_initialization = InitializeCoreAsync());
        }

        private async Task InitializeCoreAsync()
        {
            try
            {
                _handle = new WindowInteropHelper(_owner).EnsureHandle();
                _source = HwndSource.FromHwnd(_handle);
                if (_source == null) throw new InvalidOperationException("无法创建快捷键消息窗口");
                _source.AddHook(WindowProc);
                _owner.Closed += OwnerClosed;

                string configured = _defaultGesture;
                string warning = string.Empty;
                try
                {
                    configured = await Task.Run(() => File.Exists(_settingsPath)
                        ? File.ReadAllText(_settingsPath).Trim() : _defaultGesture);
                }
                catch (Exception ex) { warning = "读取快捷键设置失败：" + ex.Message; }
                if (_disposed) return;

                KeyGesture gesture;
                string canonical;
                string error;
                if (!TryParse(configured, out gesture, out canonical, out error))
                {
                    TryParse(_defaultGesture, out gesture, out canonical, out error);
                    warning = "保存的快捷键无效，已使用默认组合键";
                }
                GestureText = canonical;
                Error = warning;
                if (gesture != null)
                {
                    if (TryRegister(_firstHotkeyId, gesture, out error))
                    {
                        _registeredId = _firstHotkeyId;
                        _registeredKey = gesture.Key;
                        _registeredModifiers = gesture.Modifiers;
                    }
                    else Error = error;
                }
            }
            catch (Exception ex)
            {
                if (!_disposed) Error = "快捷键初始化失败：" + ex.Message;
            }
            if (!_disposed) NotifyChanged();
        }

        public async Task<bool> SetGestureAsync(string value)
        {
            if (_disposed) return false;
            if (_owner == null)
            {
                Error = "快捷键尚未初始化";
                NotifyChanged();
                return false;
            }
            _owner.Dispatcher.VerifyAccess();
            await _initialization;
            await _updates.WaitAsync();
            try
            {
                if (_disposed) return false;
                KeyGesture gesture;
                string canonical;
                string error;
                if (!TryParse(value, out gesture, out canonical, out error))
                {
                    Error = error;
                    NotifyChanged();
                    return false;
                }
                if (_handle == IntPtr.Zero || _source == null)
                {
                    Error = "快捷键消息窗口尚未就绪";
                    NotifyChanged();
                    return false;
                }

                bool reuse = gesture != null && _registeredId != 0 &&
                    gesture.Key == _registeredKey && gesture.Modifiers == _registeredModifiers;
                if (gesture != null && !reuse)
                {
                    int candidate = _registeredId == _firstHotkeyId ? _secondHotkeyId : _firstHotkeyId;
                    if (!TryRegister(candidate, gesture, out error))
                    {
                        Error = error;
                        NotifyChanged();
                        return false;
                    }
                    _pendingId = candidate;
                }

                // 新组合键先占位，设置写入成功后再释放旧组合键。
                // 写入失败时 finally 仅回滚新注册，原来的快捷键继续有效。
                await Task.Run(() => SaveSetting(canonical));
                if (_disposed) return false;
                if (!reuse)
                {
                    if (_registeredId != 0) UnregisterHotKey(_handle, _registeredId);
                    _registeredId = _pendingId;
                    _pendingId = 0;
                    _registeredKey = gesture == null ? Key.None : gesture.Key;
                    _registeredModifiers = gesture == null ? ModifierKeys.None : gesture.Modifiers;
                }
                GestureText = canonical;
                Error = string.Empty;
                NotifyChanged();
                return true;
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    Error = "快捷键设置保存失败：" + ex.Message;
                    NotifyChanged();
                }
                return false;
            }
            finally
            {
                if (_pendingId != 0)
                {
                    UnregisterHotKey(_handle, _pendingId);
                    _pendingId = 0;
                }
                _updates.Release();
            }
        }

        private bool TryRegister(int id, KeyGesture gesture, out string error)
        {
            if (RegisterHotKey(_handle, id, (uint)gesture.Modifiers | NoRepeat,
                (uint)KeyInterop.VirtualKeyFromKey(gesture.Key)))
            {
                error = string.Empty;
                return true;
            }
            int code = Marshal.GetLastWin32Error();
            error = "快捷键无法注册，请更换组合键：" + new Win32Exception(code).Message;
            return false;
        }

        private static bool TryParse(string text, out KeyGesture gesture, out string canonical, out string error)
        {
            gesture = null;
            canonical = string.Empty;
            error = string.Empty;
            if (string.IsNullOrWhiteSpace(text)) return true;
            try
            {
                gesture = (KeyGesture)new KeyGestureConverter().ConvertFromInvariantString(text.Trim());
                if (gesture == null || KeyInterop.VirtualKeyFromKey(gesture.Key) == 0 ||
                    gesture.Key == Key.LeftCtrl || gesture.Key == Key.RightCtrl ||
                    gesture.Key == Key.LeftAlt || gesture.Key == Key.RightAlt ||
                    gesture.Key == Key.LeftShift || gesture.Key == Key.RightShift ||
                    gesture.Key == Key.LWin || gesture.Key == Key.RWin)
                    throw new FormatException("请选择组合键中的实际按键");
                if (gesture.Key == Key.F12)
                    throw new FormatException("F12 为系统保留按键，请使用其他组合键");
                bool functionKey = gesture.Key >= Key.F1 && gesture.Key <= Key.F24;
                if (!functionKey && (gesture.Modifiers &
                    (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == ModifierKeys.None)
                    throw new FormatException("请使用 Ctrl、Alt 或 Win 组合键");
                gesture = new KeyGesture(gesture.Key, gesture.Modifiers);
                canonical = new KeyGestureConverter().ConvertToInvariantString(gesture);
                return true;
            }
            catch (Exception ex)
            {
                gesture = null;
                error = "快捷键格式无效：" + ex.Message;
                return false;
            }
        }

        private void SaveSetting(string value)
        {
            string directory = Path.GetDirectoryName(_settingsPath);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, "." + Path.GetFileNameWithoutExtension(_settingsPath) + "-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllText(temporary, value, new UTF8Encoding(false));
                if (File.Exists(_settingsPath)) File.Replace(temporary, _settingsPath, null);
                else File.Move(temporary, _settingsPath);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        private IntPtr WindowProc(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_disposed || message != HotkeyMessage || _registeredId == 0 || wParam.ToInt32() != _registeredId)
                return IntPtr.Zero;
            long details = lParam.ToInt64();
            if ((details & 0xF) != (long)_registeredModifiers ||
                ((details >> 16) & 0xFFFF) != KeyInterop.VirtualKeyFromKey(_registeredKey))
                return IntPtr.Zero;
            handled = true;
            try { Pressed?.Invoke(); }
            catch (Exception ex)
            {
                Error = "快捷键处理失败：" + ex.Message;
                NotifyChanged();
            }
            return IntPtr.Zero;
        }

        private void NotifyChanged()
        {
            try { Changed?.Invoke(); }
            catch (Exception ex) { Debug.WriteLine(ex); }
        }

        private void OwnerClosed(object sender, EventArgs e) => Dispose();

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_owner != null && !_owner.Dispatcher.CheckAccess())
            {
                if (!_owner.Dispatcher.HasShutdownStarted) _owner.Dispatcher.Invoke(Cleanup);
                return;
            }
            Cleanup();
        }

        private void Cleanup()
        {
            if (_registeredId != 0) UnregisterHotKey(_handle, _registeredId);
            if (_pendingId != 0) UnregisterHotKey(_handle, _pendingId);
            _registeredId = _pendingId = 0;
            if (_source != null)
            {
                try { _source.RemoveHook(WindowProc); }
                catch (ObjectDisposedException) { }
                _source = null;
            }
            if (_owner != null) _owner.Closed -= OwnerClosed;
            _handle = IntPtr.Zero;
        }
    }
}
