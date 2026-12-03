using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ESP32_Wrangler.Constants;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    public class SecurityHandler : DelegatingHandler
    {
        private readonly UserOptions _options;
        public SecurityHandler(UserOptions options) : base(new HttpClientHandler())
        {
            _options = options;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri != null && !string.IsNullOrEmpty(_options.SecurityPassword))
            {
                string uri = request.RequestUri.ToString();
                if (!uri.Contains(EspApi.Ping))
                {
                    string hash = ComputeMD5(_options.SecurityPassword);
                    string separator = uri.Contains("?") ? "&" : "?";
                    request.RequestUri = new Uri(uri + separator + "pass=" + hash);
                }
            }
            return base.SendAsync(request, cancellationToken);
        }

        private string ComputeMD5(string input)
        {
            using (var md5 = System.Security.Cryptography.MD5.Create())
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(input);
                byte[] hash = md5.ComputeHash(bytes);
                return BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
