using System.Linq;
using System.Windows;
using ToolboxApp.Views;

namespace ToolboxApp.Utils
{
    // 替代系统 MessageBox：跟随浅色 / 深色主题。
    internal static class ThemedMessageBox
    {
        internal static MessageBoxResult Show(string messageBoxText)
            => Show(messageBoxText, "工具箱", MessageBoxButton.OK, MessageBoxImage.None);

        internal static MessageBoxResult Show(string messageBoxText, string caption)
            => Show(messageBoxText, caption, MessageBoxButton.OK, MessageBoxImage.None);

        internal static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button)
            => Show(messageBoxText, caption, button, MessageBoxImage.None);

        internal static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button,
            MessageBoxImage icon)
            => Show(messageBoxText, caption, button, icon, MessageBoxResult.None);

        internal static MessageBoxResult Show(string messageBoxText, string caption, MessageBoxButton button,
            MessageBoxImage icon, MessageBoxResult defaultResult)
        {
            Application app = Application.Current;
            if (app == null) return MessageBoxResult.None;
            if (!app.Dispatcher.CheckAccess())
                return app.Dispatcher.Invoke(() => Show(messageBoxText, caption, button, icon, defaultResult));
            Window owner = app.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive && window.IsVisible);
            if (owner == null && app.MainWindow != null && app.MainWindow.IsVisible) owner = app.MainWindow;
            var dialog = new ThemedMessageBoxWindow(messageBoxText, caption, button, icon, defaultResult);
            if (owner != null) dialog.Owner = owner;
            dialog.ShowDialog();
            return dialog.Result == MessageBoxResult.None ? defaultResult : dialog.Result;
        }
    }
}
