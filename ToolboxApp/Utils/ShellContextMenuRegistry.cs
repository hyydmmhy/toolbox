using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace ToolboxApp.Utils
{
    // 应用清单未声明 supportedOS 时 Environment.OSVersion 在 Win10/11 上会返回 6.2，这里直接读注册表获取真实版本。
    internal static class WindowsVersion
    {
        private static readonly Version Current = Detect();

        internal static bool IsWindows8OrLater => Current >= new Version(6, 2);
        internal static bool IsWindows11OrLater => Current.Major >= 10 && Current.Build >= 22000;

        private static Version Detect()
        {
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        int build;
                        int.TryParse(Convert.ToString(key.GetValue("CurrentBuildNumber")), out build);
                        object majorValue = key.GetValue("CurrentMajorVersionNumber");
                        if (majorValue is int && (int)majorValue > 0)
                            return new Version((int)majorValue, 0, build);
                        Version legacy;
                        if (Version.TryParse(Convert.ToString(key.GetValue("CurrentVersion")), out legacy))
                            return new Version(legacy.Major, legacy.Minor, build);
                    }
                }
            }
            catch { }
            return Environment.OSVersion.Version;
        }
    }

    // 单个菜单项要写入的注册表位置；Argument 为命令里的路径占位符（如 %V），无占位符时为 null。
    internal sealed class ShellContextMenuTarget
    {
        internal ShellContextMenuTarget(string parentPath, string argument = null)
        {
            ParentPath = parentPath;
            Argument = argument;
        }

        internal string ParentPath { get; }
        internal string Argument { get; }
    }

    // 右键菜单分组与条目定义；数据与 ContextMenuManager 的 EnhanceMenusDic 保持一致。
    internal sealed class ShellContextMenuGroupDefinition
    {
        internal ShellContextMenuGroupDefinition(string title, string description, string iconLocation,
            ShellContextMenuItemDefinition[] items)
        {
            Title = title;
            Description = description;
            IconLocation = iconLocation;
            Items = items;
        }

        internal string Title { get; }
        internal string Description { get; }
        internal string IconLocation { get; }
        internal ShellContextMenuItemDefinition[] Items { get; }
    }

    internal sealed class ShellContextMenuItemDefinition
    {
        internal ShellContextMenuItemDefinition(string keyName, string displayName, string description,
            string iconLocation, Action<RegistryKey, string> writeValues, params ShellContextMenuTarget[] targets)
        {
            if (targets == null || targets.Length == 0) throw new ArgumentException("至少需要一个菜单位置", nameof(targets));
            KeyName = keyName;
            DisplayName = displayName;
            Description = description;
            IconLocation = iconLocation;
            WriteValues = writeValues;
            Targets = targets;
        }

        internal string KeyName { get; }
        internal string DisplayName { get; }
        internal string Description { get; }
        internal string IconLocation { get; }
        internal ShellContextMenuTarget[] Targets { get; }
        internal Action<RegistryKey, string> WriteValues { get; }
        internal string PrimaryRegistryPath => Targets[0].ParentPath + "\\" + KeyName;
    }

    // 资源管理器右键菜单注册表读写：条目存在（键存在）即启用，删除键树即停用。
    // 菜单命令统一交给 %APPDATA%\Toolbox\Scripts 下的 VBScript 执行，不依赖 mshta / Win8+ 专有命令处理器，
    // 以兼容 Win7 / Win10 / Win11；菜单显示名一律使用字面中文，避免旧系统缺少 shell32 字符串资源时显示成键名。
    internal static class ShellContextMenuRegistry
    {
        private const string DirectoryBackgroundShellPath = @"Directory\Background\shell";
        private const string LibraryBackgroundShellPath = @"LibraryFolder\Background\shell";
        private const string DirectoryShellPath = @"Directory\shell";
        private const string DriveShellPath = @"Drive\shell";
        private const string DesktopBackgroundShellPath = @"DesktopBackground\shell";
        private const string AllFilesystemObjectsShellPath = @"AllFilesystemObjects\shell";
        private const int ShcneAssocChanged = 0x08000000;
        private const uint ShcnfIdList = 0x0000;

        // 目录相关的管理员命令同时覆盖：文件夹空白处、库背景（Win7 视频/文档/音乐/图片 等库）、
        // 文件夹上右键、磁盘上右键；四处统一使用 %V 取当前目录。
        private static ShellContextMenuTarget[] DirectoryAdminTargets() => new[]
        {
            new ShellContextMenuTarget(DirectoryBackgroundShellPath, "%V"),
            new ShellContextMenuTarget(LibraryBackgroundShellPath, "%V"),
            new ShellContextMenuTarget(DirectoryShellPath, "%V"),
            new ShellContextMenuTarget(DriveShellPath, "%V")
        };

        internal static readonly ShellContextMenuGroupDefinition[] Groups =
        {
            new ShellContextMenuGroupDefinition("目录背景", "在文件夹/库空白处以及文件夹、磁盘上右键时显示", "shell32.dll,3",
                new[]
                {
                    new ShellContextMenuItemDefinition("RunasCmd",
                        "以管理员身份打开命令提示符",
                        "以管理员身份在当前位置或所选目录打开命令提示符",
                        "imageres.dll,-5324", WriteRunAsCommand, DirectoryAdminTargets()),
                    new ShellContextMenuItemDefinition("Windows.PowershellAsAdmin",
                        "以管理员身份打开 Windows PowerShell",
                        "以管理员身份在当前位置或所选目录打开 Windows PowerShell",
                        "imageres.dll,-5373", WritePowerShellAsAdmin, DirectoryAdminTargets())
                }),
            new ShellContextMenuGroupDefinition("桌面背景", "在桌面空白处右键时显示", "imageres.dll,-183",
                new[]
                {
                    new ShellContextMenuItemDefinition("OpenThisPC",
                        "此电脑",
                        "在桌面右键菜单中打开此电脑",
                        "imageres.dll,-109", WriteOpenThisPc,
                        new ShellContextMenuTarget(DesktopBackgroundShellPath)),
                    new ShellContextMenuItemDefinition("OpenControlPanel",
                        "控制面板",
                        "在桌面右键菜单中打开控制面板",
                        "imageres.dll,-27", WriteOpenControlPanel,
                        new ShellContextMenuTarget(DesktopBackgroundShellPath)),
                    new ShellContextMenuItemDefinition("RestartExplorer",
                        "重启资源管理器",
                        "结束并重新启动资源管理器，桌面会短暂刷新",
                        "shell32.dll,238", WriteRestartExplorer,
                        new ShellContextMenuTarget(DesktopBackgroundShellPath)),
                    new ShellContextMenuItemDefinition("OpenMoreRegedit",
                        "多开注册表编辑器",
                        "以多实例方式打开注册表编辑器",
                        "regedit.exe,0", WriteOpenMoreRegedit,
                        new ShellContextMenuTarget(DesktopBackgroundShellPath))
                }),
            new ShellContextMenuGroupDefinition("所有对象", "对文件、文件夹等任意对象右键时显示", "imageres.dll,-117",
                new[]
                {
                    new ShellContextMenuItemDefinition("CopyAsPath",
                        "复制路径",
                        "直接显示（系统原生项需按住 Shift），路径不带双引号",
                        "imageres.dll,-5302", WriteCopyAsPath,
                        new ShellContextMenuTarget(AllFilesystemObjectsShellPath, "%1")),
                    new ShellContextMenuItemDefinition("Windows.CopyAsPath",
                        "复制路径",
                        "直接显示（系统原生项需按住 Shift），路径带双引号",
                        "imageres.dll,-5302", WriteWindowsCopyAsPath,
                        new ShellContextMenuTarget(AllFilesystemObjectsShellPath, "%1")),
                    new ShellContextMenuItemDefinition("CreateDesktopShortcut",
                        "创建桌面快捷方式",
                        "为选中的文件或文件夹在桌面创建快捷方式",
                        "imageres.dll,-110", WriteCreateDesktopShortcut,
                        new ShellContextMenuTarget(AllFilesystemObjectsShellPath, "%1"))
                })
        };

        internal static bool IsEnabled(ShellContextMenuItemDefinition item)
        {
            // 所有目标位置都存在才算已启用，避免升级后只写了旧位置却显示为开启。
            foreach (ShellContextMenuTarget target in item.Targets)
            {
                using (RegistryKey key = Registry.ClassesRoot.OpenSubKey(target.ParentPath + "\\" + item.KeyName))
                    if (key == null) return false;
            }
            return true;
        }

        internal static void SetEnabled(ShellContextMenuItemDefinition item, bool enabled)
        {
            if (enabled)
            {
                EnsureHelperScripts();
                foreach (ShellContextMenuTarget target in item.Targets)
                {
                    string path = target.ParentPath + "\\" + item.KeyName;
                    using (RegistryKey key = Registry.ClassesRoot.CreateSubKey(path,
                        RegistryKeyPermissionCheck.ReadWriteSubTree))
                    {
                        if (key == null) throw new InvalidOperationException("无法创建注册表项：" + path);
                        item.WriteValues(key, target.Argument);
                    }
                }
            }
            else
            {
                foreach (ShellContextMenuTarget target in item.Targets)
                {
                    using (RegistryKey parent = Registry.ClassesRoot.OpenSubKey(target.ParentPath, true))
                        parent?.DeleteSubKeyTree(item.KeyName, false);
                }
            }
            NotifyShellChanged();
        }

        // 隐藏窗口重启资源管理器，供页面上的 Win11 经典菜单切换与右键「重启资源管理器」复用。
        internal static void RestartExplorer()
        {
            using (Process.Start(new ProcessStartInfo("cmd.exe",
                "/c taskkill /f /im explorer.exe & start explorer.exe")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Hidden
            })) { }
        }

        // ShellExecute(runas) 以管理员身份打开 cmd，支持 %V 取当前或所选目录。
        private static void WriteRunAsCommand(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "以管理员身份打开命令提示符", RegistryValueKind.String);
            key.SetValue("Icon", ShellIconLoader.ResolveIconLocation("imageres.dll,-5324"), RegistryValueKind.String);
            key.SetValue("NoWorkingDirectory", string.Empty, RegistryValueKind.String);
            WriteCommand(key, BuildScriptCommand("RunAsCmd.vbs", "\"" + (argument ?? "%V") + "\""));
        }

        // ShellExecute(runas) 以管理员身份打开 Windows PowerShell，Win7 及以上通用。
        private static void WritePowerShellAsAdmin(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "以管理员身份打开 Windows PowerShell", RegistryValueKind.String);
            key.SetValue("Icon", ShellIconLoader.ResolveIconLocation("imageres.dll,-5373"), RegistryValueKind.String);
            WriteCommand(key, BuildScriptCommand("RunAsPowerShell.vbs", "\"" + (argument ?? "%V") + "\""));
        }

        // 与 ContextMenuManager 的 OpenThisPC 项一致。
        private static void WriteOpenThisPc(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "此电脑", RegistryValueKind.String);
            key.SetValue("Icon", "imageres.dll,-109", RegistryValueKind.String);
            WriteCommand(key, "explorer /e,::{20D04FE0-3AEA-1069-A2D8-08002B30309D}");
        }

        // 与 ContextMenuManager 的 OpenControlPanel 项一致。
        private static void WriteOpenControlPanel(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "控制面板", RegistryValueKind.String);
            key.SetValue("Icon", "imageres.dll,-27", RegistryValueKind.String);
            WriteCommand(key, "control.exe");
        }

        // 与 ContextMenuManager 的 RestartExplorer 项一致：隐藏窗口调用 taskkill 后重新启动 explorer。
        private static void WriteRestartExplorer(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "重启资源管理器", RegistryValueKind.String);
            key.SetValue("Icon", "shell32.dll,238", RegistryValueKind.String);
            WriteCommand(key, BuildScriptCommand("RestartExplorer.vbs"));
        }

        // 与 ContextMenuManager 的 OpenMoreRegedit 项一致：regedit -m 允许多实例。
        private static void WriteOpenMoreRegedit(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "多开注册表编辑器", RegistryValueKind.String);
            key.SetValue("Icon", "regedit.exe,0", RegistryValueKind.String);
            WriteCommand(key, "regedit -m");
        }

        // 路径不带双引号：脚本直接把 %1 写入剪贴板。
        private static void WriteCopyAsPath(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "复制路径", RegistryValueKind.String);
            key.SetValue("Icon", ShellIconLoader.ResolveIconLocation("imageres.dll,-5302"), RegistryValueKind.String);
            WriteCommand(key, BuildScriptCommand("CopyPath.vbs", "\"" + (argument ?? "%1") + "\""));
        }

        // 路径带双引号：Win8+ 使用系统原生 copyaspath 处理器（支持多选），Win7 退回脚本加引号写入。
        private static void WriteWindowsCopyAsPath(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "复制路径", RegistryValueKind.String);
            key.SetValue("Icon", ShellIconLoader.ResolveIconLocation("imageres.dll,-5302"), RegistryValueKind.String);
            if (WindowsVersion.IsWindows8OrLater)
            {
                key.SetValue("CommandStateHandler", "{3B1599F9-E00A-4BBF-AD3E-B3F99FA87779}", RegistryValueKind.String);
                key.SetValue("CanonicalName", "{707C7BC6-685A-4A4D-A275-3966A5A3EFAA}", RegistryValueKind.String);
                key.SetValue("CommandStateSync", string.Empty, RegistryValueKind.String);
                key.SetValue("VerbHandler", "{f3d06e7c-1e45-4a26-847e-f9fcdee59be0}", RegistryValueKind.String);
                key.SetValue("VerbName", "copyaspath", RegistryValueKind.String);
                key.SetValue("Description", "复制带双引号的完整路径", RegistryValueKind.String);
                key.SetValue("InvokeCommandOnSelection", 1, RegistryValueKind.DWord);
            }
            else
            {
                WriteCommand(key, BuildScriptCommand("CopyPath.vbs", "\"" + (argument ?? "%1") + "\" quoted"));
            }
        }

        // 与 ContextMenuManager 的 CreateDesktopShortcut 项一致：用 VBScript 在桌面创建快捷方式。
        private static void WriteCreateDesktopShortcut(RegistryKey key, string argument)
        {
            key.SetValue("MUIVerb", "创建桌面快捷方式", RegistryValueKind.String);
            key.SetValue("Icon", "imageres.dll,-110", RegistryValueKind.String);
            key.SetValue("Position", "bottom", RegistryValueKind.String);
            WriteCommand(key, BuildScriptCommand("CreateDesktopShortcut.vbs", "\"" + (argument ?? "%1") + "\""));
        }

        private static void WriteCommand(RegistryKey key, string commandLine)
        {
            using (RegistryKey command = key.CreateSubKey("command"))
            {
                if (command == null) throw new InvalidOperationException("无法创建 command 注册表项");
                command.SetValue(string.Empty, commandLine, RegistryValueKind.String);
            }
        }

        private static string ScriptDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Toolbox", "Scripts");

        // 用 wscript.exe 执行脚本（GUI 子系统无控制台窗口闪烁），路径全部带引号以支持空格目录。
        private static string BuildScriptCommand(string scriptName, string arguments = null)
        {
            string command = "\"" + Path.Combine(Environment.SystemDirectory, "wscript.exe") + "\" \"" +
                Path.Combine(ScriptDirectory, scriptName) + "\"";
            if (!string.IsNullOrEmpty(arguments)) command += " " + arguments;
            return command;
        }

        private static void EnsureHelperScripts()
        {
            Directory.CreateDirectory(ScriptDirectory);
            WriteScript("RunAsCmd.vbs", new[]
            {
                "Option Explicit",
                "Dim args, folder, q, app",
                "q = Chr(34)",
                "Set args = WScript.Arguments",
                "folder = \"\"",
                "If args.Count > 0 Then folder = args(0)",
                "Set app = CreateObject(\"Shell.Application\")",
                "app.ShellExecute \"cmd.exe\", \"/s /k pushd \" & q & folder & q, \"\", \"runas\", 1"
            });
            WriteScript("RunAsPowerShell.vbs", new[]
            {
                "Option Explicit",
                "Dim args, folder, escaped, app",
                "Set args = WScript.Arguments",
                "folder = \"\"",
                "If args.Count > 0 Then folder = args(0)",
                "escaped = Replace(folder, \"'\", \"''\")",
                "Set app = CreateObject(\"Shell.Application\")",
                "app.ShellExecute \"powershell.exe\", \"-NoExit -Command Set-Location -LiteralPath '\" & escaped & \"'\", \"\", \"runas\", 1"
            });
            WriteScript("RestartExplorer.vbs", new[]
            {
                "Option Explicit",
                "Dim shell",
                "Set shell = CreateObject(\"WScript.Shell\")",
                "shell.Run \"cmd.exe /c taskkill /f /im explorer.exe & start explorer.exe\", 0, False"
            });
            // 通过环境变量把路径传给 PowerShell 的 STA 线程写剪贴板，避免命令行转义与引号问题；
            // 第二个参数为 quoted 时在路径两侧补双引号。PowerShell 2.0 起均支持 -STA 与 Windows.Forms.Clipboard。
            WriteScript("CopyPath.vbs", new[]
            {
                "Option Explicit",
                "Dim args, text, shell, env, ps",
                "If WScript.Arguments.Count < 1 Then WScript.Quit",
                "Set args = WScript.Arguments",
                "text = args(0)",
                "Set shell = CreateObject(\"WScript.Shell\")",
                "Set env = shell.Environment(\"Process\")",
                "env(\"TOOLBOX_CLIP_TEXT\") = text",
                "If args.Count > 1 Then",
                "    If LCase(args(1)) = \"quoted\" Then env(\"TOOLBOX_CLIP_QUOTE\") = \"1\"",
                "End If",
                "ps = shell.ExpandEnvironmentStrings(\"%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\")",
                "shell.Run Chr(34) & ps & Chr(34) & \" -NoProfile -STA -WindowStyle Hidden -Command Add-Type -AssemblyName System.Windows.Forms; $t=$env:TOOLBOX_CLIP_TEXT; if($env:TOOLBOX_CLIP_QUOTE -eq '1'){ $t=[char]34+$t+[char]34 }; $ok=$false; for($i=0;$i -lt 5 -and -not $ok;$i++){ try { [System.Windows.Forms.Clipboard]::SetText($t); $ok=$true } catch { [System.Threading.Thread]::Sleep(80) } }\", 0, False"
            });
            WriteScript("CreateDesktopShortcut.vbs", new[]
            {
                "Dim wsh, fso, shortcut",
                "Set paths = WScript.Arguments",
                "Set wsh = CreateObject(\"WScript.Shell\")",
                "Set fso = CreateObject(\"Scripting.FileSystemObject\")",
                "desktop = wsh.SpecialFolders(\"Desktop\")",
                "For i = 0 To paths.Count - 1",
                "    path = paths(i)",
                "    index1 = InstrRev(path, \"\\\")",
                "    dir = Mid(path, 1, index1 - 1)",
                "    name = Mid(path, index1 + 1)",
                "    index2 = InstrRev(name, \".\")",
                "    If index2 > 0 Then name = Mid(name, 1, index2 - 1)",
                "    lnkPath = \"\"",
                "    j = 1",
                "    Do",
                "        lnkPath = desktop & \"\\\" & name",
                "        If j > 1 Then lnkPath = lnkPath & \" (\" & j & \")\"",
                "        lnkPath = lnkPath & \".lnk\"",
                "        j = j + 1",
                "    Loop While fso.FileExists(lnkPath)",
                "    Set shortcut = wsh.CreateShortcut(lnkPath)",
                "    shortcut.TargetPath = path",
                "    shortcut.WorkingDirectory = dir",
                "    shortcut.Save",
                "Next",
                "Set shortcut = Nothing",
                "Set wsh = Nothing",
                "Set fso = Nothing"
            });
        }

        private static void WriteScript(string name, string[] lines)
        {
            // Unicode（带 BOM）写入，WScript 可正确读取含中文的脚本。
            File.WriteAllText(Path.Combine(ScriptDirectory, name), string.Join("\r\n", lines) + "\r\n", Encoding.Unicode);
        }

        [DllImport("shell32.dll")]
        private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

        internal static void NotifyShellChanged()
        {
            try { SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero); }
            catch { }
        }
    }

    // Win11 默认把传统 shell 动词收进「显示更多选项」；恢复 Win10 风格经典一级菜单的当前用户注册表开关。
    internal static class Win11ClassicMenu
    {
        private const string ClsidName = "{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
        private const string ClsidPath = @"Software\Classes\CLSID\" + ClsidName;
        private const string InprocPath = ClsidPath + @"\InprocServer32";

        internal static bool IsEnabled
        {
            get
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(InprocPath)) return key != null;
            }
        }

        internal static void SetEnabled(bool enabled)
        {
            if (enabled)
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(InprocPath))
                {
                    if (key == null) throw new InvalidOperationException("无法创建经典菜单注册表项");
                    key.SetValue(string.Empty, string.Empty, RegistryValueKind.String);
                }
            }
            else
            {
                using (RegistryKey parent = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID", true))
                    parent?.DeleteSubKeyTree(ClsidName, false);
            }
            ShellContextMenuRegistry.NotifyShellChanged();
        }
    }

    // 按注册表 Icon 语法（如 imageres.dll,-5324）从系统 DLL 提取图标，负数表示资源标识符。
    internal static class ShellIconLoader
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string fileName, int iconIndex, IntPtr[] largeIcons,
            IntPtr[] smallIcons, uint iconCount);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr icon);

        // 部分系统（Win7、Win11 26H1 等）缺少 imageres.dll 的新图标资源或索引，缺失时退回到各版本都有的图标。
        private static readonly Dictionary<string, string[]> FallbackIcons =
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "imageres.dll,0", new[] { "shell32.dll,3", "imageres.dll,-183" } },
                { "imageres.dll,-5324", new[] { "cmd.exe,0" } },
                { "imageres.dll,-5373", new[] { "%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe,0", "powershell.exe,0" } },
                { "imageres.dll,-5302", new[] { "shell32.dll,1" } }
            };

        internal static ImageSource LoadImage(string iconLocation)
        {
            ImageSource image = TryLoadImage(iconLocation);
            if (image != null) return image;
            string[] fallbacks;
            if (!string.IsNullOrWhiteSpace(iconLocation) &&
                FallbackIcons.TryGetValue(iconLocation.Trim(), out fallbacks))
            {
                foreach (string fallback in fallbacks)
                {
                    image = TryLoadImage(fallback);
                    if (image != null) return image;
                }
            }
            return null;
        }

        // 返回当前系统实际可用的图标位置（原资源缺失时改用备用图标），供写入注册表 Icon 值。
        internal static string ResolveIconLocation(string iconLocation)
        {
            if (TryLoadImage(iconLocation) != null) return iconLocation;
            string[] fallbacks;
            if (!string.IsNullOrWhiteSpace(iconLocation) &&
                FallbackIcons.TryGetValue(iconLocation.Trim(), out fallbacks))
            {
                foreach (string fallback in fallbacks)
                    if (TryLoadImage(fallback) != null) return fallback;
            }
            return iconLocation;
        }

        private static ImageSource TryLoadImage(string iconLocation)
        {
            if (string.IsNullOrWhiteSpace(iconLocation)) return null;
            string file = iconLocation.Trim();
            int index = 0;
            int comma = file.LastIndexOf(',');
            if (comma > 0)
            {
                int parsed;
                if (!int.TryParse(file.Substring(comma + 1).Trim(), out parsed)) return null;
                index = parsed;
                file = file.Substring(0, comma).Trim().Trim('"');
            }
            file = Environment.ExpandEnvironmentVariables(file);
            if (!Path.IsPathRooted(file))
            {
                // regedit.exe 等系统工具位于 Windows 目录而不是 System32。
                string candidate = Path.Combine(Environment.SystemDirectory, file);
                if (!File.Exists(candidate))
                {
                    string windowsCandidate = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows), file);
                    if (File.Exists(windowsCandidate)) candidate = windowsCandidate;
                }
                file = candidate;
            }
            if (!File.Exists(file)) return null;
            var large = new IntPtr[1];
            uint count = ExtractIconEx(file, index, large, null, 1);
            if (count == 0 || large[0] == IntPtr.Zero) return null;
            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty,
                    BitmapSizeOptions.FromEmptyOptions());
                source.Freeze();
                return source;
            }
            catch { return null; }
            finally { DestroyIcon(large[0]); }
        }
    }
}
