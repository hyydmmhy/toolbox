using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ToolboxApp.Utils;

namespace ToolboxApp.Views
{
    public partial class ThemedMessageBoxWindow : Window
    {
        private MessageBoxResult _defaultResult = MessageBoxResult.None;

        internal MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

        internal ThemedMessageBoxWindow(string message, string caption, MessageBoxButton buttons, MessageBoxImage icon,
            MessageBoxResult defaultResult)
        {
            InitializeComponent();
            Title = string.IsNullOrEmpty(caption) ? "工具箱" : caption;
            MessageText.Text = message ?? "";
            ThemeManager.AttachWindow(this);
            ConfigureIcon(icon);
            ConfigureButtons(buttons, defaultResult);
            Loaded += (sender, args) => FocusDefaultButton();
        }

        private void ConfigureIcon(MessageBoxImage icon)
        {
            string key;
            switch (icon)
            {
                case MessageBoxImage.Information:
                    IconGlyph.Text = "i";
                    key = "AccentBrush";
                    break;
                case MessageBoxImage.Warning:
                    IconGlyph.Text = "!";
                    key = "ThemeWarningBrush";
                    break;
                case MessageBoxImage.Error:
                    IconGlyph.Text = "×";
                    key = "ThemeDangerBrush";
                    break;
                case MessageBoxImage.Question:
                    IconGlyph.Text = "?";
                    key = "AccentBrush";
                    break;
                default:
                    IconCircle.Visibility = Visibility.Collapsed;
                    MessageText.Margin = new Thickness(0, 0, 0, 0);
                    return;
            }
            IconCircle.SetResourceReference(Border.BackgroundProperty, key);
        }

        private void ConfigureButtons(MessageBoxButton buttons, MessageBoxResult defaultResult)
        {
            OkButton.Visibility = YesButton.Visibility = NoButton.Visibility = CancelButton.Visibility = Visibility.Collapsed;
            switch (buttons)
            {
                case MessageBoxButton.YesNo:
                    YesButton.Visibility = NoButton.Visibility = Visibility.Visible;
                    break;
                case MessageBoxButton.YesNoCancel:
                    YesButton.Visibility = NoButton.Visibility = CancelButton.Visibility = Visibility.Visible;
                    break;
                case MessageBoxButton.OKCancel:
                    OkButton.Visibility = CancelButton.Visibility = Visibility.Visible;
                    break;
                default:
                    OkButton.Visibility = Visibility.Visible;
                    break;
            }
            var visible = new[] { OkButton, YesButton, NoButton, CancelButton };
            bool first = true;
            foreach (Button button in visible)
            {
                if (button.Visibility != Visibility.Visible) continue;
                button.Margin = new Thickness(first ? 0 : 8, 0, 0, 0);
                first = false;
            }
            _defaultResult = defaultResult;
            if (_defaultResult == MessageBoxResult.None)
            {
                if (OkButton.Visibility == Visibility.Visible) _defaultResult = MessageBoxResult.OK;
                else if (YesButton.Visibility == Visibility.Visible) _defaultResult = MessageBoxResult.Yes;
                else if (NoButton.Visibility == Visibility.Visible) _defaultResult = MessageBoxResult.No;
                else _defaultResult = MessageBoxResult.Cancel;
            }
            OkButton.IsDefault = false;
            YesButton.IsDefault = false;
            NoButton.IsDefault = false;
            CancelButton.IsDefault = false;
            switch (_defaultResult)
            {
                case MessageBoxResult.Yes: YesButton.IsDefault = YesButton.Visibility == Visibility.Visible; break;
                case MessageBoxResult.No: NoButton.IsDefault = NoButton.Visibility == Visibility.Visible; break;
                case MessageBoxResult.Cancel: CancelButton.IsDefault = CancelButton.Visibility == Visibility.Visible; break;
                default: OkButton.IsDefault = OkButton.Visibility == Visibility.Visible; break;
            }
        }

        private void FocusDefaultButton()
        {
            switch (_defaultResult)
            {
                case MessageBoxResult.Yes: YesButton.Focus(); break;
                case MessageBoxResult.No: NoButton.Focus(); break;
                case MessageBoxResult.Cancel: CancelButton.Focus(); break;
                default: OkButton.Focus(); break;
            }
        }

        private void Ok_Click(object sender, RoutedEventArgs e) => CloseWith(MessageBoxResult.OK);
        private void Yes_Click(object sender, RoutedEventArgs e) => CloseWith(MessageBoxResult.Yes);
        private void No_Click(object sender, RoutedEventArgs e) => CloseWith(MessageBoxResult.No);
        private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWith(MessageBoxResult.Cancel);

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            if (CancelButton.Visibility == Visibility.Visible) CloseWith(MessageBoxResult.Cancel);
            else if (NoButton.Visibility == Visibility.Visible) CloseWith(MessageBoxResult.No);
            else if (OkButton.Visibility == Visibility.Visible) CloseWith(MessageBoxResult.OK);
            else Close();
        }

        private void CloseWith(MessageBoxResult result)
        {
            Result = result;
            Close();
        }
    }
}
