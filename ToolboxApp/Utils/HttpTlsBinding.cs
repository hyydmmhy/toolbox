using System;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace ToolboxApp.Utils
{
    internal sealed class HttpTlsBinding : IDisposable
    {
        private const uint InitializeConfig = 2;
        private const int SslCertInfo = 1;
        private static readonly Guid AppId = new Guid("bf15f741-5bf2-4eba-bf05-10d0987234e6");
        private readonly int _port;

        [StructLayout(LayoutKind.Sequential)]
        private struct ApiVersion
        {
            public ushort Major, Minor;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SslConfiguration
        {
            public IntPtr Address;
            public int HashLength;
            public IntPtr Hash;
            public Guid AppId;
            public string Store;
            public uint CertCheckMode, RevocationFreshnessTime, RevocationUrlTimeout;
            public IntPtr CtlIdentifier, CtlStore;
            public uint Flags;
        }

        [DllImport("httpapi.dll")]
        private static extern int HttpInitialize(ApiVersion version, uint flags, IntPtr reserved);

        [DllImport("httpapi.dll")]
        private static extern int HttpTerminate(uint flags, IntPtr reserved);

        [DllImport("httpapi.dll", CharSet = CharSet.Unicode)]
        private static extern int HttpSetServiceConfiguration(IntPtr service, int configId,
            ref SslConfiguration configuration, int size, IntPtr overlapped);

        [DllImport("httpapi.dll", CharSet = CharSet.Unicode)]
        private static extern int HttpDeleteServiceConfiguration(IntPtr service, int configId,
            ref SslConfiguration configuration, int size, IntPtr overlapped);

        public HttpTlsBinding(int port, X509Certificate2 certificate)
        {
            _port = port;
            Configure(certificate.GetCertHash());
        }

        public void Dispose() => Configure(null);

        private void Configure(byte[] hash)
        {
            // 将 HTTP.sys 绑定限制在本次服务所选的 IPv4 端口。
            var socketAddress = new IPEndPoint(IPAddress.Any, _port).Serialize();
            var endpoint = new byte[socketAddress.Size];
            for (int i = 0; i < endpoint.Length; i++) endpoint[i] = socketAddress[i];
            var address = GCHandle.Alloc(endpoint, GCHandleType.Pinned);
            var hashHandle = hash == null ? default : GCHandle.Alloc(hash, GCHandleType.Pinned);
            try
            {
                int error = HttpInitialize(new ApiVersion { Major = 1 }, InitializeConfig, IntPtr.Zero);
                if (error != 0) throw new Win32Exception(error);
                try
                {
                    var config = new SslConfiguration
                    {
                        Address = address.AddrOfPinnedObject(),
                        HashLength = hash?.Length ?? 0,
                        Hash = hashHandle.IsAllocated ? hashHandle.AddrOfPinnedObject() : IntPtr.Zero,
                        AppId = AppId,
                        Store = "MY"
                    };
                    int size = Marshal.SizeOf<SslConfiguration>();
                    if (hash != null)
                        error = HttpSetServiceConfiguration(IntPtr.Zero, SslCertInfo, ref config, size, IntPtr.Zero);
                    else
                        error = HttpDeleteServiceConfiguration(IntPtr.Zero, SslCertInfo, ref config, size, IntPtr.Zero);
                    if (error != 0 && !(hash == null && error == 2)) throw new Win32Exception(error);
                }
                finally { HttpTerminate(InitializeConfig, IntPtr.Zero); }
            }
            finally
            {
                if (hashHandle.IsAllocated) hashHandle.Free();
                address.Free();
            }
        }
    }
}
