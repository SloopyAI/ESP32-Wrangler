using System;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Networking;

public class AuthHandler : DelegatingHandler
{
    private readonly UserOptions _options;

    public AuthHandler(UserOptions options) : base(new HttpClientHandler())
    {
        _options = options;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri != null && !string.IsNullOrEmpty(_options.SecurityPassword))
        {
            // Simple query string append. Exclude ping as per request.
            string uri = request.RequestUri.ToString();
            if (!uri.Contains("/api/ping"))
            {
                string hash = ComputeMD5(_options.SecurityPassword);
                string separator = uri.Contains("?") ? "&" : "?";
                request.RequestUri = new Uri(uri + separator + "pass=" + hash);
            }
        }
        return base.SendAsync(request, cancellationToken);
    }

    private static string ComputeMD5(string input)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(input);
        byte[] hash = MD5.HashData(bytes);
        return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
    }
}
