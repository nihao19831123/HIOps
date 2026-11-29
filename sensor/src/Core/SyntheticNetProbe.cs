using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Sockets;
using System.Threading.Tasks;
using HIOps.EndpointSensor.Models;

namespace HIOps.EndpointSensor.Core
{
    /// <summary>
    /// 端侧合成网络微探针
    /// 动态针对网关、业务 API (5080)、核心数据库 (1521) 和监控服务 (10051) 执行轻量 TCP SYN/Connect 探测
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
                    if (parts.Length == 3)
                    {
                        int port;
                        if (int.TryParse(parts[2], out port))
                        {
                            _targets.Add(new TargetEndpoint { Name = parts[0].Trim(), Host = parts[1].Trim(), Port = port });
                        }
                    }
                    else if (parts.Length == 2)
                    {
                        int port;
                        if (int.TryParse(parts[1], out port))
                        {
                            _targets.Add(new TargetEndpoint { Name = parts[0].Trim() + "_" + port, Host = parts[0].Trim(), Port = port });
                        }
                    }
                }
            }

            if (_targets.Count == 0)
            {
                _targets.Add(new TargetEndpoint { Name = "Gateway", Host = "192.168.2.1", Port = 80 });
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
            var sw = Stopwatch.StartNew();
            using (var client = new TcpClient())
            {
                try
                {
                    var connectTask = client.ConnectAsync(target.Host, target.Port);
                    // 挂接异常自动吞吐观察器：防御超时断开后后台 SocketException 导致未捕获 Task 异常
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
                    else
                    {
                        return new NetProbeResult
                        {
                            TargetService = target.Name,
                            RttMs = timeoutMs,
                            LossRate = 1.0 // 100% 丢包/超时
                        };
                    }
                }
                catch
                {
                    return new NetProbeResult
                    {
                        TargetService = target.Name,
                        RttMs = timeoutMs,
                        LossRate = 1.0
                    };
                }
            }
        }
    }
}
