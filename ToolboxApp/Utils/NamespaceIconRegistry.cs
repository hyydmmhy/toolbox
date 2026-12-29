using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Windows.Media;
using Microsoft.Win32;

namespace ToolboxApp.Utils
{
    internal sealed class NamespaceIconEntry
    {
        internal string SubKeyName { get; set; }
        internal string DisplayName { get; set; }
        internal string Source { get; set; }
        internal string KeyPath { get; set; }
        internal RegistryHive Hive { get; set; }

        internal string FullRegistryPath
        {
            get
            {
                string rootName;
                switch (Hive)
                {
                    case RegistryHive.CurrentUser: rootName = "HKEY_CURRENT_USER"; break;
                    case RegistryHive.LocalMachine: rootName = "HKEY_LOCAL_MACHINE"; break;
                    case RegistryHive.Users: rootName = "HKEY_USERS"; break;
                    default: rootName = "UNKNOWN"; break;
                }
                return rootName + "\\" + KeyPath + "\\" + SubKeyName;
            }
        }
    }

    // 「此电脑」与资源管理器侧边栏的第三方 Namespace 图标：读取、删除与 .reg 备份。
    internal static class NamespaceIconRegistry
    {
        private const string ThisPcPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\MyComputer\NameSpace";
        private const string SidebarPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Desktop\NameSpace";

        internal static List<NamespaceIconEntry> ListThisPc()
        {
            var list = new List<NamespaceIconEntry>();
            list.AddRange(ListIcons(RegistryHive.CurrentUser, ThisPcPath, "HKCU", false));
            list.AddRange(ListIcons(RegistryHive.LocalMachine, ThisPcPath, "HKLM", true));
            return list;
        }

        internal static List<NamespaceIconEntry> ListSidebar()
        {
            string sid = GetCurrentUserSid();
            if (string.IsNullOrEmpty(sid)) return new List<NamespaceIconEntry>();
            return ListIcons(RegistryHive.Users, sid + "\\" + SidebarPath, "HKU", false);
        }

        private static string GetCurrentUserSid()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    string sid = identity?.User?.Value;
                    if (!string.IsNullOrEmpty(sid)) return sid;
                }
            }
            catch { }
            try
            {
                using (RegistryKey key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI"))
                    return key?.GetValue("LastLoggedOnUserSid") as string;
            }
            catch { return null; }
        }

        private static List<NamespaceIconEntry> ListIcons(RegistryHive hive, string keyPath, string source, bool filterClsid)
        {
            var icons = new List<NamespaceIconEntry>();
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, RegistryView.Default))
                using (RegistryKey key = root.OpenSubKey(keyPath, false))
                {
                    if (key == null) return icons;
                    foreach (string subName in key.GetSubKeyNames())
                    {
                        using (RegistryKey subKey = key.OpenSubKey(subName, false))
                        {
                            if (subKey == null) continue;
                            string displayName = subKey.GetValue(null) as string;
                            if (string.IsNullOrWhiteSpace(displayName)) continue;
                            if (filterClsid && (displayName.IndexOf("CLSID", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                string.Equals(subName, "DelegateFolders", StringComparison.OrdinalIgnoreCase)))
                                continue;
                            icons.Add(new NamespaceIconEntry
                            {
                                SubKeyName = subName,
                                DisplayName = displayName,
                                Source = source,
                                KeyPath = keyPath,
                                Hive = hive
                            });
                        }
                    }
                }
            }
            catch { /* 注册表不可读时返回已读取的条目 */ }
            return icons;
        }

        internal static ImageSource ResolveIcon(string subKeyName)
        {
            string location = null;
            if (subKeyName.Length > 2 && subKeyName[0] == '{' && subKeyName[subKeyName.Length - 1] == '}')
            {
                try
                {
                    using (RegistryKey key = Registry.ClassesRoot.OpenSubKey("CLSID\\" + subKeyName + "\\DefaultIcon"))
                        location = key?.GetValue(null) as string;
                }
                catch { }
            }
            if (!string.IsNullOrWhiteSpace(location))
            {
                location = Environment.ExpandEnvironmentVariables(location.Trim());
                if (location.StartsWith("@", StringComparison.Ordinal)) location = location.Substring(1);
                if (location.StartsWith("\"", StringComparison.Ordinal))
                {
                    int end = location.IndexOf('"', 1);
                    if (end > 1)
                    {
                        string file = location.Substring(1, end - 1);
                        string rest = location.Substring(end + 1).TrimStart();
                        location = rest.StartsWith(",", StringComparison.Ordinal) ? file + rest : file;
                    }
                }
            }
            ImageSource icon = ShellIconLoader.LoadImage(location);
            return icon ?? ShellIconLoader.LoadImage("shell32.dll,3");
        }

        internal static void DeleteIcon(NamespaceIconEntry entry)
        {
            using (RegistryKey root = RegistryKey.OpenBaseKey(entry.Hive, RegistryView.Default))
            using (RegistryKey key = root.OpenSubKey(entry.KeyPath, true))
            {
                if (key == null) throw new InvalidOperationException("无法打开注册表路径：" + entry.KeyPath);
                key.DeleteSubKeyTree(entry.SubKeyName, false);
            }
        }

        internal static string BackupIcon(NamespaceIconEntry entry)
        {
            var builder = new StringBuilder();
            builder.Append("Windows Registry Editor Version 5.00\r\n");
            string rootName;
            switch (entry.Hive)
            {
                case RegistryHive.CurrentUser: rootName = "HKEY_CURRENT_USER"; break;
                case RegistryHive.LocalMachine: rootName = "HKEY_LOCAL_MACHINE"; break;
                case RegistryHive.Users: rootName = "HKEY_USERS"; break;
                default: throw new InvalidOperationException("不支持的注册表根键");
            }
            using (RegistryKey root = RegistryKey.OpenBaseKey(entry.Hive, RegistryView.Default))
            using (RegistryKey parent = root.OpenSubKey(entry.KeyPath, false))
            {
                if (parent == null) throw new InvalidOperationException("无法打开注册表路径：" + entry.KeyPath);
                using (RegistryKey key = parent.OpenSubKey(entry.SubKeyName, false))
                {
                    if (key == null) throw new InvalidOperationException("注册表项不存在：" + entry.FullRegistryPath);
                    WriteKey(builder, rootName + "\\" + entry.KeyPath + "\\" + entry.SubKeyName, key);
                }
            }
            return builder.ToString();
        }

        private static void WriteKey(StringBuilder builder, string path, RegistryKey key)
        {
            builder.Append("\r\n[").Append(path).Append("]\r\n");
            foreach (string valueName in key.GetValueNames())
            {
                object value = key.GetValue(valueName);
                builder.Append(FormatRegValue(valueName, value, key.GetValueKind(valueName))).Append("\r\n");
            }
            foreach (string subName in key.GetSubKeyNames())
            {
                using (RegistryKey subKey = key.OpenSubKey(subName, false))
                {
                    if (subKey == null) continue;
                    WriteKey(builder, path + "\\" + subName, subKey);
                }
            }
        }

        private static string FormatRegValue(string name, object value, RegistryValueKind kind)
        {
            string valueName = string.IsNullOrEmpty(name) ? "@" : "\"" + EscapeRegString(name) + "\"";
            switch (kind)
            {
                case RegistryValueKind.String:
                    return valueName + "=\"" + EscapeRegString(Convert.ToString(value)) + "\"";
                case RegistryValueKind.ExpandString:
                    return valueName + "=hex(2):" + FormatUnicodeString(Convert.ToString(value), false);
                case RegistryValueKind.DWord:
                    return valueName + "=dword:" + unchecked((uint)Convert.ToInt32(value)).ToString("x8");
                case RegistryValueKind.QWord:
                    return valueName + "=hex(b):" + FormatBinary(BitConverter.GetBytes(Convert.ToInt64(value)));
                case RegistryValueKind.Binary:
                    return valueName + "=hex:" + FormatBinary(value as byte[] ?? new byte[0]);
                case RegistryValueKind.MultiString:
                    return valueName + "=hex(7):" + FormatUnicodeMultiString(value as string[] ?? new string[0]);
                default:
                    return valueName + "=\"" + EscapeRegString(value?.ToString()) + "\"";
            }
        }

        private static string FormatUnicodeString(string text, bool multi)
        {
            var bytes = new List<byte>();
            foreach (char ch in text ?? "")
            {
                bytes.Add((byte)(ch & 0xFF));
                bytes.Add((byte)((ch >> 8) & 0xFF));
            }
            bytes.Add(0);
            bytes.Add(0);
            if (multi) { bytes.Add(0); bytes.Add(0); }
            return FormatBinary(bytes.ToArray());
        }

        private static string FormatUnicodeMultiString(string[] values)
        {
            var bytes = new List<byte>();
            foreach (string value in values)
            {
                foreach (char ch in value ?? "")
                {
                    bytes.Add((byte)(ch & 0xFF));
                    bytes.Add((byte)((ch >> 8) & 0xFF));
                }
                bytes.Add(0);
                bytes.Add(0);
            }
            bytes.Add(0);
            bytes.Add(0);
            return FormatBinary(bytes.ToArray());
        }

        private static string EscapeRegString(string value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;
            return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static string FormatBinary(byte[] data)
        {
            if (data == null || data.Length == 0) return string.Empty;
            var builder = new StringBuilder(data.Length * 3);
            for (int index = 0; index < data.Length; index++)
            {
                if (index > 0) builder.Append(',');
                builder.Append(data[index].ToString("x2"));
            }
            return builder.ToString();
        }

        internal static string SafeFileName(string name)
        {
            return string.Join("_", name.Split(Path.GetInvalidFileNameChars()));
        }
    }
}
