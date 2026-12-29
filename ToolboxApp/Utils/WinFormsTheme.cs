using System.Drawing;
using System.Windows.Forms;

namespace ToolboxApp.Utils
{
    // 系统菜单模块保留的 WinForms 弹窗：跟随当前主题着色。
    internal static class WinFormsTheme
    {
        internal static void Apply(Form form)
        {
            if (form == null) return;
            Color background = ThemeManager.GetDrawingColor("ThemeBackgroundBrush");
            Color text = ThemeManager.GetDrawingColor("ThemeTextBrush");
            Color input = ThemeManager.GetDrawingColor("ThemeInputBackgroundBrush");
            Color button = ThemeManager.GetDrawingColor("ThemeButtonBackgroundBrush");
            Color border = ThemeManager.GetDrawingColor("ThemeButtonBorderBrush");
            Color hover = ThemeManager.GetDrawingColor("ThemeHoverBrush");
            Color pressed = ThemeManager.GetDrawingColor("ThemePressedBrush");

            form.BackColor = background;
            form.ForeColor = text;
            form.HandleCreated += (sender, args) => ThemeManager.ApplyWindowChrome(form.Handle);
            if (form.IsHandleCreated) ThemeManager.ApplyWindowChrome(form.Handle);
            ApplyControls(form.Controls, background, text, input, button, border, hover, pressed);
        }

        private static void ApplyControls(Control.ControlCollection controls, Color background, Color text,
            Color input, Color button, Color border, Color hover, Color pressed)
        {
            foreach (Control control in controls)
            {
                if (control is TextBoxBase textBox)
                {
                    textBox.BackColor = input;
                    textBox.ForeColor = text;
                    if (textBox is TextBox box) box.BorderStyle = BorderStyle.FixedSingle;
                }
                else if (control is ButtonBase buttonBase)
                {
                    buttonBase.BackColor = button;
                    buttonBase.ForeColor = text;
                    if (buttonBase is Button flat)
                    {
                        flat.FlatStyle = FlatStyle.Flat;
                        flat.FlatAppearance.BorderColor = border;
                        flat.FlatAppearance.MouseOverBackColor = hover;
                        flat.FlatAppearance.MouseDownBackColor = pressed;
                    }
                }
                else if (control is Label || control is GroupBox || control is Panel || control is TableLayoutPanel)
                {
                    control.BackColor = background;
                    control.ForeColor = text;
                }
                if (control is GroupBox)
                {
                    control.ForeColor = text;
                    control.BackColor = background;
                }
                if (control.HasChildren) ApplyControls(control.Controls, background, text, input, button, border, hover, pressed);
            }
        }
    }
}
