using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ToolboxApp.Utils;

namespace ToolboxApp.Views.Other
{
    public partial class ScreenshotPage : UserControl
    {
        private readonly ScreenshotOcrController _ocr;
        private bool _updatingHotkeys;
        internal bool IsCapturing { get; private set; }
        internal bool IsEditingShortcut => _updatingHotkeys || HotkeyBox.IsKeyboardFocusWithin ||
            CaptureHotkeyBox.IsKeyboardFocusWithin;

        public ScreenshotPage()
        {
            InitializeComponent();
            _ocr = (Application.Current?.MainWindow as MainWindow)?.ScreenshotOcr;
            if (_ocr != null)
            {
                _ocr.Changed += RefreshOcrUi;
                _ocr.Hotkey.Changed += RefreshHotkeyUi;
                _ocr.CaptureHotkey.Changed += RefreshHotkeyUi;
                ChkHideWindow.IsChecked = _ocr.HideMainWindow;
                ChkHideWindow.Checked += (sender, args) => _ocr.HideMainWindow = true;
                ChkHideWindow.Unchecked += (sender, args) => _ocr.HideMainWindow = false;
            }
            Loaded += (sender, args) => { RefreshHotkeyUi(); RefreshOcrUi(); };
            RefreshHotkeyUi();
            RefreshOcrUi();
        }

        private async void BtnRegion_Click(object sender, RoutedEventArgs e)
        {
            if (_ocr != null) await _ocr.CaptureAsync(region: true);
        }

        private async void BtnFullScreen_Click(object sender, RoutedEventArgs e)
        {
            if (_ocr != null) await _ocr.CaptureAsync(region: false);
        }

        private async void BtnOcrCapture_Click(object sender, RoutedEventArgs e)
        {
            if (_ocr != null) await _ocr.StartAsync();
        }

        private void BtnCancelOcr_Click(object sender, RoutedEventArgs e) => _ocr?.Cancel();

        private async void BtnPinClipboard_Click(object sender, RoutedEventArgs e)
        {
            if (_ocr != null) await _ocr.PinClipboardAsync();
        }

        private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab && (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Shift))
                return;
            e.Handled = true;
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftAlt || key == Key.RightAlt ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin)
                return;
            bool capture = ReferenceEquals(sender, CaptureHotkeyBox);
            var editor = (TextBox)sender;
            var binding = capture ? _ocr?.CaptureHotkey : _ocr?.Hotkey;
            var status = capture ? LblCaptureHotkeyStatus : LblHotkeyStatus;
            if (key == Key.Escape)
            {
                editor.Text = binding?.GestureText ?? "";
                ShowMessage(status, binding?.Error ?? "");
                return;
            }
            if ((key == Key.Delete || key == Key.Back) && Keyboard.Modifiers == ModifierKeys.None)
            {
                editor.Text = "";
                ShowMessage(status, "点击应用停用快捷键");
                return;
            }
            try
            {
                var gesture = new KeyGesture(key, Keyboard.Modifiers);
                editor.Text = new KeyGestureConverter().ConvertToInvariantString(gesture);
                ShowMessage(status, "点击应用保存快捷键");
            }
            catch (Exception) { ShowMessage(status, "请使用 Ctrl、Alt 或 Win 组合键，或功能键 F1–F24"); }
        }

        private async void BtnApplyCaptureHotkey_Click(object sender, RoutedEventArgs e) =>
            await ApplyHotkeyAsync(_ocr?.CaptureHotkey, CaptureHotkeyBox.Text, LblCaptureHotkeyStatus);

        private async void BtnDisableCaptureHotkey_Click(object sender, RoutedEventArgs e) =>
            await ApplyHotkeyAsync(_ocr?.CaptureHotkey, "", LblCaptureHotkeyStatus);

        private async void BtnApplyHotkey_Click(object sender, RoutedEventArgs e) =>
            await ApplyHotkeyAsync(_ocr?.Hotkey, HotkeyBox.Text, LblHotkeyStatus);

        private async void BtnDisableHotkey_Click(object sender, RoutedEventArgs e) =>
            await ApplyHotkeyAsync(_ocr?.Hotkey, "", LblHotkeyStatus);

        private async Task ApplyHotkeyAsync(ScreenshotOcrHotkey binding, string gesture, TextBlock status)
        {
            if (binding == null || _updatingHotkeys) return;
            _updatingHotkeys = true;
            RefreshHotkeyUi();
            try
            {
                bool saved = await binding.SetGestureAsync(gesture);
                RefreshHotkeyUi();
                ShowMessage(status, saved
                    ? string.IsNullOrEmpty(binding.GestureText) ? "快捷键已停用" : "快捷键已保存"
                    : binding.Error);
            }
            catch (Exception ex) { ShowMessage(status, "快捷键设置失败：" + ex.Message); }
            finally
            {
                _updatingHotkeys = false;
                RefreshHotkeyButtons();
            }
        }

        private void RefreshHotkeyUi()
        {
            if (!CaptureHotkeyBox.IsKeyboardFocusWithin) CaptureHotkeyBox.Text = _ocr?.CaptureHotkey.GestureText ?? "";
            if (!HotkeyBox.IsKeyboardFocusWithin) HotkeyBox.Text = _ocr?.Hotkey.GestureText ?? "";
            RefreshHotkeyButtons();
            ShowMessage(LblCaptureHotkeyStatus, _ocr?.CaptureHotkey.Error ?? "");
            ShowMessage(LblHotkeyStatus, _ocr?.Hotkey.Error ?? "");
        }

        private void RefreshHotkeyButtons()
        {
            bool enabled = _ocr != null && !_updatingHotkeys;
            BtnApplyCaptureHotkey.IsEnabled = BtnDisableCaptureHotkey.IsEnabled = enabled;
            BtnApplyHotkey.IsEnabled = BtnDisableHotkey.IsEnabled = enabled;
        }

        private static void ShowMessage(TextBlock label, string text)
        {
            label.Text = text;
            label.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshOcrUi()
        {
            bool busy = IsCapturing || _ocr?.IsBusy == true;
            BtnRegion.IsEnabled = BtnFullScreen.IsEnabled = BtnOcrCapture.IsEnabled = BtnPinClipboard.IsEnabled = _ocr != null && !busy;
            BtnCopy.IsEnabled = BtnSave.IsEnabled = _ocr?.PreviewImage != null && !busy;
            BtnCancelOcr.Visibility = _ocr?.IsBusy == true ? Visibility.Visible : Visibility.Collapsed;
            ShowMessage(LblOcrStatus, _ocr?.Status ?? "");
            var preview = _ocr?.PreviewImage;
            if (!ReferenceEquals(ImgPreview.Source, preview))
            {
                ImgPreview.Source = preview;
                ShowMessage(LblStatus, "");
            }
        }

        private async void BtnCopy_Click(object sender, RoutedEventArgs e)
        {
            var source = _ocr?.PreviewImage;
            if (source == null || IsCapturing || _ocr.IsBusy) return;
            SetBusy(true);
            try
            {
                using (var bitmap = await Task.Run(() => BitmapSourceToBitmap(source)))
                    await Snapshot.SetClipboardImageAsync(bitmap);
                ShowMessage(LblStatus, "已复制图片到剪贴板");
            }
            catch (Exception ex) { ShowMessage(LblStatus, "复制失败：" + ex.Message); }
            finally { SetBusy(false); }
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var source = _ocr?.PreviewImage;
            if (source == null || IsCapturing || _ocr.IsBusy) return;
            SetBusy(true);
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "保存截图",
                    FileName = "screenshot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"),
                    Filter = "PNG 图片|*.png|JPEG 图片|*.jpg|BMP 图片|*.bmp",
                    DefaultExt = ".png"
                };
                if (dialog.ShowDialog() != true) return;
                using (var bitmap = await Task.Run(() => BitmapSourceToBitmap(source)))
                    await ScreenshotOcrController.SaveImageAsync(bitmap, dialog.FileName, CancellationToken.None);
                ShowMessage(LblStatus, "已保存：" + dialog.FileName);
            }
            catch (Exception ex) { ShowMessage(LblStatus, "保存失败：" + ex.Message); }
            finally { SetBusy(false); }
        }

        private static Bitmap BitmapSourceToBitmap(BitmapSource source)
        {
            using (var stream = new MemoryStream())
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source));
                encoder.Save(stream);
                stream.Position = 0;
                using (var bitmap = new Bitmap(stream))
                    return new Bitmap(bitmap);
            }
        }

        private void SetBusy(bool busy)
        {
            IsCapturing = busy;
            RefreshOcrUi();
        }

        internal void ReleaseScreenshot()
        {
            ImgPreview.Source = null;
            BtnCopy.IsEnabled = BtnSave.IsEnabled = false;
        }
    }
}
