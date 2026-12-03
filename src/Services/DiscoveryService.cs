using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ESP32_Wrangler.Constants;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    public class DiscoveryService
    {
        private readonly HttpClient _http;
        private readonly ConnectionService _connectionService;
        private CancellationTokenSource? _engineCts;
        private CancellationTokenSource? _discoveryWakeUpCts;
        private int _heartbeatFailCount = 0;
        private static readonly System.Text.Json.JsonSerializerOptions _pingJsonOptions = new()
        {
            PropertyNameCaseInsensitive = true
        };

        public event Action<string>? OnDeviceFound;
        public event Action? OnDeviceLost;
        public event Action<string>? OnDeviceRestored;
        public event Action<bool>? OnSecurityStateChanged;
        public event Action<bool>? OnSDStateChanged;
        public event Action<string, int?>? OnRssiChanged;
        public event Action<List<string>>? OnScanCompleted;
        public event Action? OnScanTimeout;

        public DiscoveryService(HttpClient http, ConnectionService connectionService)
        {
            _http = http;
            _connectionService = connectionService;
        }

        /// <summary>
        /// Starts the background discovery loop (mDNS/UDP queries) and heartbeat monitoring loop.
        /// </summary>
        public void StartEngines()
        {
            StopEngines();
            _engineCts = new CancellationTokenSource();
            _ = DiscoveryEngineTask(_engineCts.Token);
            _ = HeartbeatEngineTask(_engineCts.Token);
        }

        public void StopEngines()
        {
            _engineCts?.Cancel();
        }

        private DateTime _discoveryStartTime = DateTime.UtcNow;
        private bool _hasTimedOut = false;

        public void Reset()
        {
            _heartbeatFailCount = 0;
            _discoveryStartTime = DateTime.UtcNow;
            _hasTimedOut = false;
            Wakeup();
        }

        public void Wakeup()
        {
            _discoveryStartTime = DateTime.UtcNow;
            _hasTimedOut = false;
            _discoveryWakeUpCts?.Cancel();
        }

        private static List<string> GetLocalPcIps()
        {
            try
            {
                var ips = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(ni => ni.OperationalStatus == OperationalStatus.Up &&
                                 ni.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                                 ni.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                    .SelectMany(ni => ni.GetIPProperties().UnicastAddresses)
                    .Where(ua => ua.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(ua => ua.Address.ToString())
                    .ToList();

                if (ips.Count > 0) return ips;
            }
            catch { }

            try
            {
                return Dns.GetHostAddresses(Dns.GetHostName())
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => a.ToString()).ToList();
            }
            catch { return new List<string>(); }
        }

        /// <summary>
        /// Sends an active mDNS PTR query to the local subnet (224.0.0.251:5353) and collects all
        /// responding ESP32 IP addresses that host the expected service within the timeout period.
        /// </summary>
        /// <param name="timeoutMs">Timeout in milliseconds to listen for responses (default 1500ms).</param>
        /// <returns>List of discovered IPv4 addresses.</returns>
        public async Task<List<string>> PerformMdnsQueryScanAsync(int timeoutMs = 1500)
        {
            var respondingIps = new List<string>();
            var localPcIps = new HashSet<string>(GetLocalPcIps(), StringComparer.OrdinalIgnoreCase);

            byte[] mdnsQuery = new byte[] {
                0x00, 0x00, // Transaction ID
                0x00, 0x00, // Flags
                0x00, 0x01, // Questions (1)
                0x00, 0x00, // Answer RRs
                0x00, 0x00, // Authority RRs
                0x00, 0x00, // Additional RRs
                0x05, (byte)'_', (byte)'h', (byte)'t', (byte)'t', (byte)'p',
                0x04, (byte)'_', (byte)'t', (byte)'c', (byte)'p',
                0x05, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l',
                0x00,       // End of string
                0x00, 0x0C, // Type: PTR (12)
                0x00, 0x01  // Class: IN (1)
            };

            var multicastEp = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
            var clients = new List<UdpClient>();

            try
            {
                foreach (var ipStr in localPcIps)
                {
                    try
                    {
                        if (IPAddress.TryParse(ipStr, out var localIp))
                        {
                            var udp = new UdpClient(new IPEndPoint(localIp, 0));
                            udp.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"), localIp);
                            clients.Add(udp);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[mDNS] Adapter bind error ({ipStr}): {ex.Message}");
                    }
                }

                if (clients.Count == 0)
                {
                    try
                    {
                        var genericUdp = new UdpClient();
                        genericUdp.JoinMulticastGroup(IPAddress.Parse("224.0.0.251"));
                        clients.Add(genericUdp);
                    }
                    catch { }
                }

                using var cts = new CancellationTokenSource(timeoutMs);

                var listenTasks = clients.Select(async udp =>
                {
                    while (!cts.Token.IsCancellationRequested)
                    {
                        try
                        {
                            var receiveTask = udp.ReceiveAsync();
                            var completed = await Task.WhenAny(receiveTask, Task.Delay(timeoutMs, cts.Token));
                            if (completed == receiveTask && receiveTask.IsCompletedSuccessfully)
                            {
                                var res = await receiveTask;
                                string ip = res.RemoteEndPoint.Address.ToString();
                                lock (respondingIps)
                                {
                                    if (!respondingIps.Contains(ip)) respondingIps.Add(ip);
                                }
                            }
                            else break;
                        }
                        catch { break; }
                    }
                }).ToList();

                // Send 1 query packet across all active adapters.
                // Note: Secondary burst retries were removed to avoid duplicate mDNS replies,
                // as Wrangler's background engine automatically rescans every ~4 seconds when disconnected.
                foreach (var client in clients)
                {
                    try
                    {
                        await client.SendAsync(mdnsQuery, mdnsQuery.Length, multicastEp);
                    }
                    catch { }
                }

                await Task.WhenAll(listenTasks);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [mDNS] Query scan exception: {ex.Message}");
            }
            finally
            {
                foreach (var c in clients)
                {
                    try { c.Dispose(); } catch { }
                }
            }

            // Dynamically include local PC interface IPs for C++ simulator instance discovery
            foreach (var localIp in localPcIps)
            {
                if (!respondingIps.Contains(localIp)) respondingIps.Add(localIp);
            }

            return respondingIps;
        }

        private async Task DiscoveryEngineTask(CancellationToken ct)
        {
            try
            {
                _discoveryStartTime = DateTime.UtcNow;

                while (!ct.IsCancellationRequested)
                {
                    if (string.IsNullOrEmpty(_connectionService.ActiveIp))
                    {
                        bool isTimedOut = (DateTime.UtcNow - _discoveryStartTime).TotalSeconds > 60;
                        if (isTimedOut && !_hasTimedOut)
                        {
                            _hasTimedOut = true;
                            OnScanTimeout?.Invoke();
                        }

                        var rawMdnsIps = await PerformMdnsQueryScanAsync(1500);
                        var verifiedIps = new List<string>();

                        var verifyTasks = rawMdnsIps.Select(async ip =>
                        {
                            string? ok = await VerifyDeviceSilently(ip, 500);
                            if (ok != null)
                            {
                                lock (verifiedIps) verifiedIps.Add(ok);
                            }
                        });
                        await Task.WhenAll(verifyTasks);

                        // Clean purge: Remove all loopback addresses before firing events
                        verifiedIps.RemoveAll(ip => ip.StartsWith("127.") || ip == "localhost");

                        if (verifiedIps.Count > 0)
                        {
                            foreach (var ip in verifiedIps)
                            {
                                OnDeviceFound?.Invoke(ip);
                            }
                        }

                        OnScanCompleted?.Invoke(verifiedIps);
                    }

                    int delay = string.IsNullOrEmpty(_connectionService.ActiveIp)
                        ? ((DateTime.UtcNow - _discoveryStartTime).TotalSeconds > 60 ? 10000 : 2000)
                        : 8000;
                    _discoveryWakeUpCts = new CancellationTokenSource();
                    try { await Task.Delay(delay, _discoveryWakeUpCts.Token); } catch (TaskCanceledException) { }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Discovery] Error: {ex.Message}"); }
        }

        private async Task HeartbeatEngineTask(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                string activeIp = _connectionService.ActiveIp;
                if (!string.IsNullOrEmpty(activeIp))
                {
                    var verified = await VerifyDeviceSilently(activeIp, 1000, isHeartbeat: true);
                    if (verified == null)
                    {
                        _heartbeatFailCount++;
                        if (_heartbeatFailCount >= 3)
                        {
                            OnDeviceLost?.Invoke();
                            _heartbeatFailCount = 0;
                        }
                        else await Task.Delay(1000);
                    }
                    else
                    {
                        _heartbeatFailCount = 0;
                        OnDeviceRestored?.Invoke(verified);
                    }
                    await Task.Delay(2000);
                }
                else await Task.Delay(1000);
            }
        }

        public async Task<string?> VerifyDeviceSilently(string host, int timeoutMs = 500, bool isHeartbeat = false)
        {
            try
            {
                if (IPAddress.TryParse(host, out var ip))
                {
                    if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6) return null;
                    bool isLocalAddress = IPAddress.IsLoopback(ip) || host.StartsWith("127.") || host == "localhost";
                    if (!isLocalAddress)
                    {
                        try
                        {
                            var hostAddresses = GetLocalPcIps();
                            if (hostAddresses.Any(a => a == ip.ToString())) isLocalAddress = true;
                        }
                        catch { }
                    }

                    if (!isLocalAddress)
                    {
                        try
                        {
                            using var p = new Ping();
                            await p.SendPingAsync(ip, Math.Min(timeoutMs, 500));
                        }
                        catch { }
                    }
                }

                string targetHost = host;
                if (host.EndsWith(".local"))
                {
                    try
                    {
                        var addresses = await Dns.GetHostAddressesAsync(host);
                        if (addresses.Length > 0) targetHost = addresses[0].ToString();
                    }
                    catch { if (!host.EndsWith(".")) targetHost = host + "."; }
                }

                using var cts = new CancellationTokenSource(timeoutMs + 200);
                string url = targetHost.StartsWith("http") ? targetHost : $"http://{targetHost}{EspApi.DefaultPort}{EspApi.Ping}";
                var response = await _http.GetAsync(url, cts.Token);
                
                if (response.IsSuccessStatusCode)
                {
                    string body = await response.Content.ReadAsStringAsync();
                    try
                    {
                        var ping = System.Text.Json.JsonSerializer.Deserialize<PingResponse>(body, _pingJsonOptions);
                        if (ping != null && EspApi.IdentityTokens.Any(t => ping.status.Contains(t)))
                        {
                            OnSecurityStateChanged?.Invoke(ping.locked);
                            OnSDStateChanged?.Invoke(ping.sd);
                            if (isHeartbeat)
                            {
                                OnRssiChanged?.Invoke(host, ping.rssi);
                            }
                            return targetHost;
                        }
                    }
                    catch { }

                    string clean = body.Trim().ToUpper();
                    if (!string.IsNullOrEmpty(clean) && EspApi.IdentityTokens.Any(t => clean.Contains(t)))
                    {
                        OnSecurityStateChanged?.Invoke(false);
                        OnSDStateChanged?.Invoke(false);
                        if (isHeartbeat)
                        {
                            OnRssiChanged?.Invoke(host, null);
                        }
                        return targetHost;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [VerifyDevice] {host} failed: {ex.Message}");
            }
            return null;
        }


    }
}
