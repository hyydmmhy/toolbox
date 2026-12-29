using System;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ToolboxApp.Utils
{
    internal static class HttpServerCertificate
    {
        private const string FriendlyName = "Toolbox HTTP Server";

        public static X509Certificate2 GetOrCreate(IPAddress address)
        {
            var subject = new X500DistinguishedName($"CN=Toolbox HTTPS ({address})");
            var san = new SubjectAlternativeNameBuilder();
            san.AddDnsName("localhost");
            san.AddIpAddress(IPAddress.Loopback);
            if (!IPAddress.IsLoopback(address)) san.AddIpAddress(address);
            var sanExtension = san.Build();

            using (var store = new X509Store(StoreName.My, StoreLocation.LocalMachine))
            {
                store.Open(OpenFlags.ReadWrite);
                var certificates = store.Certificates.Find(X509FindType.FindBySubjectDistinguishedName, subject.Name, false);
                X509Certificate2 existing = null;
                foreach (var certificate in certificates)
                {
                    if (certificate.FriendlyName == FriendlyName && certificate.HasPrivateKey &&
                        certificate.NotBefore <= DateTime.Now && certificate.NotAfter > DateTime.Now.AddDays(1) &&
                        certificate.Extensions[sanExtension.Oid.Value]?.RawData.SequenceEqual(sanExtension.RawData) == true &&
                        (existing == null || existing.NotAfter < certificate.NotAfter))
                        existing = certificate;
                }
                foreach (var certificate in certificates)
                {
                    if (!ReferenceEquals(certificate, existing)) certificate.Dispose();
                }
                if (existing != null) return existing;

                using (var rsa = RSA.Create(2048))
                {
                    var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                    request.CertificateExtensions.Add(sanExtension);
                    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
                    request.CertificateExtensions.Add(new X509KeyUsageExtension(
                        X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
                    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                        new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
                    var now = DateTimeOffset.UtcNow;
                    using (var generated = request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(365)))
                    {
                        string password = Guid.NewGuid().ToString("N");
                        byte[] pfx = generated.Export(X509ContentType.Pkcs12, password);
                        try
                        {
                            using (var certificate = new X509Certificate2(pfx, password,
                                X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet))
                            {
                                certificate.FriendlyName = FriendlyName;
                                store.Add(certificate);
                                return new X509Certificate2(certificate);
                            }
                        }
                        finally { Array.Clear(pfx, 0, pfx.Length); }
                    }
                }
            }
        }

        public static bool IsTrusted(byte[] certificate)
        {
            using (var publicCertificate = new X509Certificate2(certificate))
            using (var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser))
            {
                store.Open(OpenFlags.ReadOnly);
                return store.Certificates.Contains(publicCertificate);
            }
        }

        public static void Trust(byte[] certificate)
        {
            using (var publicCertificate = new X509Certificate2(certificate))
            using (var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser))
            {
                store.Open(OpenFlags.ReadWrite);
                store.Add(publicCertificate);
            }
        }
    }
}
