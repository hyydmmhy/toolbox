using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ToolboxApp.Utils
{
    internal static class DevelopmentInstaller
    {
        private static readonly Guid VerifyAction = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct TrustFile
        {
            public uint Size;
            public string Path;
            public IntPtr FileHandle, KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            public uint Size;
            public IntPtr PolicyData, SipClientData;
            public uint UiChoice, RevocationChecks, UnionChoice;
            public IntPtr File;
            public uint StateAction;
            public IntPtr StateData, UrlReference;
            public uint ProviderFlags, UiContext;
            public IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

        internal static void ValidateFormat(DevelopmentPackage package, string path)
        {
            byte[] header;
            switch (Path.GetExtension(package.FileName).ToLowerInvariant())
            {
                case ".exe":
                    header = new byte[] { (byte)'M', (byte)'Z' };
                    break;
                case ".msi":
                    // Windows Installer 数据库采用复合文档格式。
                    header = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };
                    break;
                case ".zip":
                case ".apk":
                    header = new byte[] { (byte)'P', (byte)'K', 3, 4 };
                    break;
                default:
                    throw new InvalidDataException("不支持此软件包格式");
            }

            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                if (!reader.ReadBytes(header.Length).SequenceEqual(header))
                    throw new InvalidDataException("文件不是预期的软件包");
            }
            if (string.Equals(Path.GetExtension(package.FileName), ".apk", StringComparison.OrdinalIgnoreCase))
            {
                using (var archive = ZipFile.OpenRead(path))
                {
                    if (archive.GetEntry("AndroidManifest.xml") == null)
                        throw new InvalidDataException("文件不是有效的 Android 安装包");
                }
            }
        }

        internal static void VerifyChecksum(DevelopmentPackage package, string path)
        {
            if (string.IsNullOrEmpty(package.Sha256)) return;
            using (var sha256 = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                string hash = BitConverter.ToString(sha256.ComputeHash(stream)).Replace("-", "");
                if (!string.Equals(hash, package.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包 SHA-256 校验失败，请重新下载");
            }
        }

        internal static void Verify(DevelopmentPackage package, string path)
        {
            ValidateFormat(package, path);
            // 固定版本安装包按清单中的 SHA-256 校验，微软动态下载使用 Authenticode。
            if (!string.IsNullOrEmpty(package.Sha256))
                VerifyChecksum(package, path);
            else
                VerifyMicrosoftSignature(path);
        }

        private static void VerifyMicrosoftSignature(string path)
        {
            var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = path };
            IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
            Marshal.StructureToPtr(file, pointer, false);
            try
            {
                var data = new TrustData
                {
                    Size = (uint)Marshal.SizeOf<TrustData>(),
                    UiChoice = 2, // WTD_UI_NONE
                    UnionChoice = 1, // WTD_CHOICE_FILE
                    File = pointer
                };
                var action = VerifyAction;
                int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                if (result != 0)
                    throw new InvalidDataException($"Windows 无法验证安装包签名（0x{unchecked((uint)result):X8}）");
            }
            finally
            {
                Marshal.DestroyStructure<TrustFile>(pointer);
                Marshal.FreeHGlobal(pointer);
            }

            using (var signingCertificate = X509Certificate.CreateFromSignedFile(path))
            using (var certificate = new X509Certificate2(signingCertificate))
            {
                string publisher = certificate.GetNameInfo(X509NameType.SimpleName, false);
                if (publisher != "Microsoft Corporation" && publisher != "Microsoft Windows")
                    throw new InvalidDataException("安装包发布者不是 Microsoft");
            }
        }

    }
}
