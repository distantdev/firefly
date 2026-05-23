using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace Firefly.Core.Stealth;

public class HeaderOrderingHandler : DelegatingHandler
{
    public HeaderOrderingHandler(HttpMessageHandler innerHandler) : base(innerHandler)
    {
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Enforce rigid, immutable header order
        // 1. Host (Managed by SocketsHttpHandler)
        // 2. Connection
        // 3. User-Agent
        // 4. Accept
        // 5. Referer
        // 6. Accept-Encoding
        // 7. Origin (Critical for POST)

        var userAgent = request.Headers.UserAgent.ToString();
        if (string.IsNullOrEmpty(userAgent))
        {
            userAgent = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36";
        }

        var accept = request.Headers.Accept.ToString();
        if (string.IsNullOrEmpty(accept))
        {
            accept = "application/json, text/plain, */*";
        }

        var referer = request.Headers.Referrer?.ToString();
        var origin = request.Headers.Contains("Origin") ? string.Join(", ", request.Headers.GetValues("Origin")) : null;
        var acceptEncoding = request.Headers.AcceptEncoding.ToString();

        // Capture other headers to preserve them (e.g., Auth, Cookies)
        var otherHeaders = request.Headers.Where(h => 
            h.Key != "Connection" && 
            h.Key != "User-Agent" && 
            h.Key != "Accept" && 
            h.Key != "Referer" && 
            h.Key != "Accept-Encoding" &&
            h.Key != "Origin" &&
            h.Key != "Host").ToList();

        request.Headers.Clear();
        
        // Re-add in strict order
        request.Headers.TryAddWithoutValidation("Connection", "keep-alive");
        if (!string.IsNullOrEmpty(origin))
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }
        request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        request.Headers.TryAddWithoutValidation("Accept", accept);
        if (!string.IsNullOrEmpty(referer))
        {
            request.Headers.TryAddWithoutValidation("Referer", referer);
        }
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate, br");

        // Add back everything else
        foreach (var header in otherHeaders)
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return base.SendAsync(request, cancellationToken);
    }
}

public static class Ja4HttpClientFactory
{
    public static SocketsHttpHandler CreateHandler()
    {
        var sslOptions = new SslClientAuthenticationOptions
        {
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
            ApplicationProtocols = new List<SslApplicationProtocol>
            {
                SslApplicationProtocol.Http2,
                SslApplicationProtocol.Http11
            }
        };

        if (OperatingSystem.IsLinux())
        {
            sslOptions.CipherSuitesPolicy = new CipherSuitesPolicy(new[]
            {
                TlsCipherSuite.TLS_AES_128_GCM_SHA256,
                TlsCipherSuite.TLS_AES_256_GCM_SHA384,
                TlsCipherSuite.TLS_CHACHA20_POLY1305_SHA256,
                TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256,
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256,
                TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384,
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384,
                TlsCipherSuite.TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256,
                TlsCipherSuite.TLS_ECDHE_RSA_WITH_CHACHA20_POLY1305_SHA256
            });
        }

        var handler = new SocketsHttpHandler
        {
            SslOptions = sslOptions,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            EnableMultipleHttp2Connections = true
        };

        return handler;
    }

    public static HttpClient CreateClient()
    {
        var socketsHandler = CreateHandler();
        var orderingHandler = new HeaderOrderingHandler(socketsHandler);
        return new HttpClient(orderingHandler);
    }
}
