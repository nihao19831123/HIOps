using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HIOps.EndpointSensor.Core
{
    public class HeartbeatWorker : IDisposable
    {
        private readonly Timer _timer;
        private readonly HttpClient _http;
        private bool _isDisposed;
        private ulong _prevIdleTime;
        private ulong _prevTotalTime;

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes(out System.Runtime.InteropServices.ComTypes.FILETIME lpIdleTime, out System.Runtime.InteropServices.ComTypes.FILETIME lpKernelTime, out System.Runtime.InteropServices.ComTypes.FILETIME lpUserTime);

        [DllImport("psapi.dll")]
        private static extern int EmptyWorkingSet(IntPtr hwProc);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX()
            {
                this.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            }
        }

        [return: MarshalAs(UnmanagedType.Bool)]
        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        public HeartbeatWorker()
        {
            _http = new HttpClient();
            _http.Timeout = TimeSpan.FromSeconds(10);

            // 初始化 Win32 原生 CPU 基准时钟 (零注册表依赖，大幅削减进程内存)
            GetCpuUsage();

            int intervalMs = Math.Max(5, SensorConfig.HeartbeatIntervalSeconds) * 1000;
            _timer = new Timer(OnTimerTick, null, 2000, intervalMs);
        }

        private async void OnTimerTick(object state)
        {
            if (_isDisposed) return;
            try
            {
                await SendHeartbeatAsync();
                try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
            }
            catch { }
        }

        public async Task<bool> SendHeartbeatAsync()
        {
            try
            {
                string hostname = Environment.MachineName;
                string ip = GetLocalIp();
                double cpu = GetCpuUsage();
                double mem = GetMemoryUsage();
                double disk = GetDiskUsage();
                long uptime = GetUptimeSeconds();

                // 健康得分算法: 满分 100，CPU/RAM 超过 80% 各扣分
                int healthScore = 100;
                if (cpu > 85) healthScore -= 20;
                else if (cpu > 70) healthScore -= 10;

                if (mem > 90) healthScore -= 30;
                else if (mem > 80) healthScore -= 15;

                if (disk > 90) healthScore -= 20;
                else if (disk > 80) healthScore -= 10;

                healthScore = Math.Max(10, Math.Min(100, healthScore));
                string healthLevel = healthScore >= 80 ? "健康" : (healthScore >= 60 ? "亚健康" : "危险");

                string procsJson = CollectProcessesJson();
                string connsJson = CollectTcpConnectionsJson();

                string url = SensorConfig.ServerUrl.TrimEnd('/') + "/api/v1/agents/heartbeat";
                string json = string.Format(
                    CultureInfo.InvariantCulture,
                    "{{\"agentId\":\"endpoint-sensor\",\"hostname\":\"{0}\",\"ipAddress\":\"{1}\",\"agentVersion\":\"{2}\",\"osType\":\"Windows\",\"cpuUsagePercent\":{3:F1},\"memoryUsagePercent\":{4:F1},\"diskUsagePercent\":{5:F1},\"uptimeSeconds\":{6},\"healthScore\":{7},\"healthLevel\":\"{8}\",\"processes\":{9},\"tcpConnections\":{10}}}",
                    EscapeJson(hostname),
                    EscapeJson(ip),
                    EscapeJson(SensorConfig.AgentVersion),
                    cpu,
                    mem,
                    disk,
                    uptime,
                    healthScore,
                    EscapeJson(healthLevel),
                    procsJson,
                    connsJson
                );

                var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.Add("X-HIOps-Agent-Key", SensorConfig.AgentKey);
                req.Headers.Add("X-HIOps-Device-Id", Uri.EscapeDataString(hostname ?? "PC-TERMINAL"));
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");

                var resp = await _http.SendAsync(req);
                return resp.IsSuccessStatusCode;
            }
            catch
            {
                return false;
            }
        }

        private static ulong FileTimeToUInt64(System.Runtime.InteropServices.ComTypes.FILETIME ft)
        {
            return ((ulong)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
        }

        private double GetCpuUsage()
        {
            try
            {
                System.Runtime.InteropServices.ComTypes.FILETIME idleTime, kernelTime, userTime;
                if (GetSystemTimes(out idleTime, out kernelTime, out userTime))
                {
                    ulong idle = FileTimeToUInt64(idleTime);
                    ulong kernel = FileTimeToUInt64(kernelTime);
                    ulong user = FileTimeToUInt64(userTime);
                    ulong total = kernel + user;

                    if (_prevTotalTime == 0)
                    {
                        _prevIdleTime = idle;
                        _prevTotalTime = total;
                        return 4.5;
                    }

                    ulong deltaIdle = (idle > _prevIdleTime) ? idle - _prevIdleTime : 0;
                    ulong deltaTotal = (total > _prevTotalTime) ? total - _prevTotalTime : 0;

                    _prevIdleTime = idle;
                    _prevTotalTime = total;

                    if (deltaTotal > 0)
                    {
                        double cpu = (1.0 - (double)deltaIdle / deltaTotal) * 100.0;
                        return Math.Max(0.0, Math.Min(100.0, Math.Round(cpu, 1)));
                    }
                }
            }
            catch { }
            return 5.0;
        }

        private double GetMemoryUsage()
        {
            try
            {
                var stat = new MEMORYSTATUSEX();
                if (GlobalMemoryStatusEx(stat))
                {
                    return Math.Round((double)stat.dwMemoryLoad, 1);
                }
            }
            catch { }
            return 45.0;
        }

        private double GetDiskUsage()
        {
            try
            {
                var systemDrive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
                if (systemDrive.IsReady)
                {
                    long total = systemDrive.TotalSize;
                    long free = systemDrive.TotalFreeSpace;
                    if (total > 0)
                    {
                        double usedPercent = ((double)(total - free) / total) * 100.0;
                        return Math.Round(usedPercent, 1);
                    }
                }
            }
            catch { }
            return 50.0;
        }

        private long GetUptimeSeconds()
        {
            try
            {
                return (long)Environment.TickCount / 1000;
            }
            catch
            {
                return 3600;
            }
        }

        private string GetLocalIp()
        {
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                foreach (var ip in host.AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                    {
                        return ip.ToString();
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }

        private struct ProcItem
        {
            public string Name;
            public int Pid;
            public double Cpu;
            public double MemMb;
        }

        private static string CollectProcessesJson()
        {
            var sb = new StringBuilder();
            sb.Append("[");
            Process[] procs = null;
            try
            {
                procs = Process.GetProcesses();
                var items = new List<ProcItem>();
                foreach (var p in procs)
                {
                    try
                    {
                        long ws = p.WorkingSet64;
                        if (ws > 5 * 1024 * 1024)
                        {
                            double memMb = Math.Round((double)ws / (1024.0 * 1024.0), 1);
                            string name = p.ProcessName;
                            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            {
                                name = name + ".exe";
                            }
                            var itm = new ProcItem();
                            itm.Name = name;
                            itm.Pid = p.Id;
                            itm.Cpu = 0.0;
                            itm.MemMb = memMb;
                            items.Add(itm);
                        }
                    }
                    catch { }
                }

                items.Sort(delegate(ProcItem a, ProcItem b) {
                    return b.MemMb.CompareTo(a.MemMb);
                });

                int count = Math.Min(items.Count, 8);
                for (int i = 0; i < count; i++)
                {
                    var item = items[i];
                    if (i > 0) sb.Append(",");
                    sb.Append("{\"processName\":\"")
                      .Append(EscapeJson(item.Name))
                      .Append("\",\"pid\":")
                      .Append(item.Pid)
                      .Append(",\"cpuPercent\":")
                      .Append(item.Cpu.ToString("0.0", CultureInfo.InvariantCulture))
                      .Append(",\"memoryMb\":")
                      .Append(item.MemMb.ToString("0.0", CultureInfo.InvariantCulture))
                      .Append("}");
                }
            }
            catch { }
            finally
            {
                if (procs != null)
                {
                    foreach (var p in procs)
                    {
                        try { p.Dispose(); } catch { }
                    }
                }
            }
            sb.Append("]");
            return sb.ToString();
        }

        private static string CollectTcpConnectionsJson()
        {
            var sb = new StringBuilder();
            sb.Append("[");
            try
            {
                var ipProps = IPGlobalProperties.GetIPGlobalProperties();
                var conns = ipProps.GetActiveTcpConnections();
                int count = 0;
                for (int i = 0; i < conns.Length; i++)
                {
                    var c = conns[i];
                    if (c.State == TcpState.Established)
                    {
                        var remoteAddr = c.RemoteEndPoint.Address;
                        if (!IPAddress.IsLoopback(remoteAddr) && !remoteAddr.ToString().StartsWith("127."))
                        {
                            if (count > 0) sb.Append(",");
                            sb.Append("{\"localPort\":")
                              .Append(c.LocalEndPoint.Port)
                              .Append(",\"remoteIp\":\"")
                              .Append(EscapeJson(remoteAddr.ToString()))
                              .Append("\",\"remotePort\":")
                              .Append(c.RemoteEndPoint.Port)
                              .Append(",\"processName\":\"EstablishedSession\"}");
                            count++;
                            if (count >= 8) break;
                        }
                    }
                }
            }
            catch { }
            sb.Append("]");
            return sb.ToString();
        }

        private static string EscapeJson(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");
        }

        public void Dispose()
        {
            _isDisposed = true;
            if (_timer != null) _timer.Dispose();
            if (_http != null) _http.Dispose();
        }
    }
}
