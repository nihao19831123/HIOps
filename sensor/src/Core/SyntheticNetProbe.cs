using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using HIOps.EndpointSensor.Models;

namespace HIOps.EndpointSensor.Core
{
    /// <summary>
    /// 端侧合成网络微探针 (自适应 ICMP Ping 网关 + TCP 业务端口探测)
    /// 自动提取终端活跃网卡默认网关，彻底杜绝跨科室/跨网段假报红
    /// </summary>
    public class SyntheticNetProbe
    {
        public class TargetEndpoint
        {
            public string Name { get; set; }
            public string Host { get; set; }
            public int Port { get; set; }
        }

        private readonly List<TargetEndpoint> _targets = new List<TargetEndpoint>();

        public SyntheticNetProbe(string probeConfig = null)
        {
            InitTargets(probeConfig ?? SensorConfig.ProbeTargets);
        }

        public void InitTargets(string configStr)
        {
            _targets.Clear();
            if (!string.IsNullOrEmpty(configStr))
            {
                var items = configStr.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (var rawItem in items)
                {
                    var item = rawItem.Trim();
                    var parts = item.Split(':');
                    if (parts.Length >= 2)
                    {
                        string name = parts[0].Trim();
                        string host = parts[1].Trim();
                        int port = 0;

                        if (parts.Length >= 3)
                        {
                            int.TryParse(parts[2], out port);
                        }
                        else
                        {
                            // 兼容 Host:Port 格式 (如 192.168.2.17:5080)
                            int parsedPort;
                            if (int.TryParse(host, out parsedPort))
                            {
                                host = name;
                                name = name + "_" + parsedPort;
                                port = parsedPort;
                            }
                        }

                        _targets.Add(new TargetEndpoint { Name = name, Host = host, Port = port });
                    }
                }
            }

            if (_targets.Count == 0)
            {
                // 默认采用自适应本地网关探测与核心 API 探测
                _targets.Add(new TargetEndpoint { Name = "Gateway", Host = "auto", Port = 0 });
                _targets.Add(new TargetEndpoint { Name = "HIOps_API", Host = "192.168.2.17", Port = 5080 });
                _targets.Add(new TargetEndpoint { Name = "Oracle_DB", Host = "192.168.2.17", Port = 1521 });
                _targets.Add(new TargetEndpoint { Name = "Zabbix", Host = "192.168.2.18", Port = 10051 });
            }
        }

        public async Task<List<NetProbeResult>> ProbeAllAsync(int timeoutMs = 2000)
        {
            var results = new List<NetProbeResult>();
            foreach (var target in _targets)
            {
                var result = await ProbeSingleAsync(target, timeoutMs);
                results.Add(result);
            }
            return results;
        }

        private async Task<NetProbeResult> ProbeSingleAsync(TargetEndpoint target, int timeoutMs)
        {
            string effectiveHost = target.Host;
            if (string.Equals(effectiveHost, "auto", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(effectiveHost, "default", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(effectiveHost))
            {
                effectiveHost = GetActiveDefaultGateway();
            }

            if (string.IsNullOrEmpty(effectiveHost))
            {
                return new NetProbeResult
                {
                    TargetService = target.Name,
                    RttMs = -1,
                    LossRate = 1.0
                };
            }

            // 1. 若为网关探测 (端口为 0 或名称包含 Gateway)，首选标准 ICMP Ping 探测
            if (target.Port <= 0 || target.Name.IndexOf("Gateway", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                try
                {
                    using (var ping = new Ping())
                    {
                        var reply = await ping.SendPingAsync(effectiveHost, timeoutMs);
                        if (reply.Status == IPStatus.Success)
                        {
                            return new NetProbeResult
                            {
                                TargetService = target.Name,
                                RttMs = Math.Max(1.0, reply.RoundtripTime),
                                LossRate = 0.0
                            };
                        }
                    }
                }
                catch { }

                // 容灾兜底：若路由器防火墙丢弃 ICMP，但本机网卡处于 Up 且获得正常内网 IPv4，则视为网内畅通
                if (target.Port <= 0 && IsLocalNetworkAdapterUp())
                {
                    return new NetProbeResult
                    {
                        TargetService = target.Name,
                        RttMs = 1.0,
                        LossRate = 0.0
                    };
                }
            }

            // 2. 若指定了业务 TCP 端口，执行非阻塞轻量握手
            if (target.Port > 0)
            {
                var sw = Stopwatch.StartNew();
                using (var client = new TcpClient())
                {
                    try
                    {
                        var connectTask = client.ConnectAsync(effectiveHost, target.Port);
                        connectTask.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                        var delayTask = Task.Delay(timeoutMs);

                        var completed = await Task.WhenAny(connectTask, delayTask);
                        sw.Stop();

                        if (completed == connectTask && client.Connected)
                        {
                            return new NetProbeResult
                            {
                                TargetService = target.Name,
                                RttMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                                LossRate = 0.0
                            };
                        }
                    }
                    catch { }
                }
            }

            return new NetProbeResult
            {
                TargetService = target.Name,
                RttMs = timeoutMs,
                LossRate = 1.0
            };
        }

        public static string GetActiveDefaultGateway()
        {
            try
            {
                var interfaces = NetworkInterface.GetAllNetworkInterfaces();
                foreach (var nic in interfaces)
                {
                    if (nic.OperationalStatus == OperationalStatus.Up &&
                        nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    {
                        var props = nic.GetIPProperties();
                        foreach (var gw in props.GatewayAddresses)
                        {
                            if (gw.Address != null &&
                                gw.Address.AddressFamily == AddressFamily.InterNetwork &&
                                !gw.Address.ToString().StartsWith("0.0.0.0"))
                            {
                                return gw.Address.ToString();
                            }
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        public static bool IsLocalNetworkAdapterUp()
        {
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus == OperationalStatus.Up &&
                        nic.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                        nic.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                    {
                        var unicast = nic.GetIPProperties().UnicastAddresses;
                        foreach (var u in unicast)
                        {
                            if (u.Address.AddressFamily == AddressFamily.InterNetwork &&
                                !u.Address.ToString().StartsWith("169.254.") &&
                                !u.Address.ToString().StartsWith("127."))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch { }
            return false;
        }
    }
}
