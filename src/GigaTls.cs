using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Focus
{
    // Extra trust is restricted to the two GigaChat origins and this handler.
    // No changes to ServicePointManager callbacks or the Windows root stores.
    internal static class GigaTls
    {
        private const string RootHash="D26D2D0231B7C39F92CC738512BA54103519E4405D68B5BD703E9788CA8ECF31";
        private static readonly Lazy<X509Certificate2> Root=new Lazy<X509Certificate2>(()=>Resource("root"));
        private static readonly Lazy<X509Certificate2> Intermediate=new Lazy<X509Certificate2>(()=>Resource("sub"));

        internal static HttpClientHandler Handler(bool direct=false)
        {
            return new HttpClientHandler {
                UseProxy=!direct, AllowAutoRedirect=false, UseCookies=false,
                AutomaticDecompression=DecompressionMethods.GZip | DecompressionMethods.Deflate,
                ServerCertificateCustomValidationCallback=Validate
            };
        }

        private static X509Certificate2 Resource(string role)
        {
            using (var stream=typeof(GigaTls).Assembly.GetManifestResourceStream("russian_trusted_"+role+"_ca_pem.crt"))
            using (var reader=new StreamReader(stream))
            {
                string pem=reader.ReadToEnd().Replace("-----BEGIN CERTIFICATE-----","").Replace("-----END CERTIFICATE-----","");
                return new X509Certificate2(Convert.FromBase64String(pem));
            }
        }

        internal static bool KnownOrigin(Uri target)
        {
            return target!=null && target.IsAbsoluteUri && target.Scheme=="https" && target.UserInfo=="" &&
                ((target.Host=="ngw.devices.sberbank.ru" && target.Port==9443) ||
                 (target.Host=="api.giga.chat" && target.Port==443));
        }

        internal static bool Validate(HttpRequestMessage request,X509Certificate2 leaf,X509Chain supplied,SslPolicyErrors errors)
        {
            if (request==null || !KnownOrigin(request.RequestUri) || leaf==null) return false;
            if (errors==SslPolicyErrors.None) return true;
            // Windows already verified the server name. Only a missing trust anchor
            // or a missing issuer can be repaired by our embedded CA certificates.
            if (errors!=SslPolicyErrors.RemoteCertificateChainErrors || supplied==null) return false;
            try
            {
                const X509ChainStatusFlags recoverable=X509ChainStatusFlags.UntrustedRoot|X509ChainStatusFlags.PartialChain;
                if (supplied.ChainStatus.Any(s=>(s.Status & ~recoverable)!=0)) return false;
                using (var chain=new X509Chain())
                {
                    var policy=chain.ChainPolicy;
                    policy.RevocationMode=supplied.ChainPolicy.RevocationMode;
                    policy.RevocationFlag=supplied.ChainPolicy.RevocationFlag;
                    policy.UrlRetrievalTimeout=TimeSpan.FromMilliseconds(800);
                    policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // TLS server authentication
                    policy.ExtraStore.Add(Root.Value);
                    policy.ExtraStore.Add(Intermediate.Value);
                    foreach (X509ChainElement item in supplied.ChainElements) policy.ExtraStore.Add(item.Certificate);
                    // On .NET Framework an extra store supplies issuers, not trusted roots.
                    // Accept only a complete chain ending at the exact published root.
                    policy.VerificationFlags=X509VerificationFlags.AllowUnknownCertificateAuthority;
                    if (!chain.Build(leaf) || chain.ChainElements.Count<2 ||
                        chain.ChainStatus.Any(s=>(s.Status & ~X509ChainStatusFlags.UntrustedRoot)!=0)) return false;
                    var last=chain.ChainElements[chain.ChainElements.Count-1].Certificate;
                    using (var hash=SHA256.Create())
                        return BitConverter.ToString(hash.ComputeHash(last.RawData)).Replace("-","")==RootHash;
                }
            }
            catch (Exception) { return false; }
        }
    }
}
