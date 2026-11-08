using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using HIOps.EndpointSensor.Core;
using HIOps.EndpointSensor.Models;
using HIOps.EndpointSensor.Watchdogs;

namespace HIOps.EndpointSensor
{
    /// <summary>
    /// 取证总协调中枢 (Forensic Orchestrator)
    /// 当检测到 UI Hang、Crash 或医护主动按键报障时，执行 0.5s 原子取证并推入上报队列
    /// 支持动态业务上下文感知、进程名嗅探与多维探针数据注入
    /// </summary>
    public class ForensicOrchestrator
    {
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private readonly ActionTrailRingBuffer _actionTrail;
        private readonly SyntheticNetProbe _netProbe;
        private readonly OfflineSpooler _spooler;
        private readonly string _reportUrl;
        private readonly string _sensorToken;

        public ForensicOrchestrator(
            ActionTrailRingBuffer actionTrail, 
            SyntheticNetProbe netProbe, 
            OfflineSpooler spooler,
            string reportUrl = null,
            string sensorToken = null)
        {
            _actionTrail = actionTrail;
            _netProbe = netProbe;
            _spooler = spooler;
            _reportUrl = reportUrl ?? (SensorConfig.ServerUrl.TrimEnd('/') + "/api/v1/sensors/forensics/report");
            _sensorToken = sensorToken ?? SensorConfig.AgentKey;
        }

        public async Task CaptureAndDispatchAsync(
            string triggerType, 
            Process targetProc, 
            IntPtr hWnd, 
            string ocrText, 
            int hangDuration,
            string stackTrace)
        {
            var sw = Stopwatch.StartNew();

            // 若 hWnd 未指定，尝试获取当前前台窗口句柄
            if (hWnd == IntPtr.Zero)
            {
                try
                {
                    hWnd = GetForegroundWindow();
                }
                catch { }
            }

            // 若 targetProc 未指定，尝试通过 hWnd 反查所属进程
            if (targetProc == null && hWnd != IntPtr.Zero)
            {
                try
                {
                    uint pid;
                    GetWindowThreadProcessId(hWnd, out pid);
                    if (pid != 0)
                    {
                        targetProc = Process.GetProcessById((int)pid);
                    }
                }
                catch { }
            }

            // 提取前台活动窗口真实文本标题
            string windowTitle = null;
            if (hWnd != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(512);
                    if (GetWindowText(hWnd, sb, 512) > 0)
                    {
                        windowTitle = sb.ToString();
                    }
                }
                catch { }
            }

            if (string.IsNullOrEmpty(windowTitle) && targetProc != null)
            {
                try
                {
                    windowTitle = targetProc.MainWindowTitle;
                }
                catch { }
            }

            if (string.IsNullOrEmpty(windowTitle))
            {
                windowTitle = "临床桌面工作台";
            }

            // 提取进程名
            string procName = (targetProc != null) ? targetProc.ProcessName : "UnknownProcess";
            if (!procName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                procName = procName + ".exe";
            }

            // 动态识别业务系统 (HIS / PACS / EMR / LIS / YB)
            string bizCode = ResolveBusinessCode(windowTitle, procName);

            // 1. 冻结内存前序因果时光机 (最近 60s 操作流水)
            var actionTrailSnapshot = _actionTrail.FreezeAndDump();

            // 2. 抓取瞬时网络微探针时延 (网关、5080 API、1521 Oracle、10051 Zabbix)
            var netProbes = await _netProbe.ProbeAllAsync(1500);

            // 3. 截取并脱敏报错窗口图像
            string thumbBase64 = null;
            try
            {
                if (hWnd != IntPtr.Zero)
                {
                    using (var maskedBmp = PiiMaskingEngine.CaptureAndMaskWindow(hWnd))
                    {
                        thumbBase64 = PiiMaskingEngine.ConvertToCompressedBase64(maskedBmp, 640);
                    }
                }
            }
            catch { }

            // 4. 计算指纹
            string fingerprint = CrashEventLogWatcher.ComputeFingerprint(procName, "main_thread", triggerType);

            // 5. 组装确定性复现包
            string stack = stackTrace;
            if (string.IsNullOrEmpty(stack))
            {
                stack = (targetProc != null) 
                    ? string.Format("Process: {0}, PID: {1}, ActiveWindow: {2}", procName, targetProc.Id, windowTitle) 
                    : "N/A";
            }

            var package = new ForensicPackage();
            package.FingerprintHash = fingerprint;
            package.AssetCode = Environment.MachineName + "_SENSOR";
            package.HostName = Environment.MachineName;
            package.IpAddress = GetLocalIpAddress();
            package.OccurredAt = DateTime.UtcNow;
            package.TriggerType = triggerType;
            package.HangDurationMs = hangDuration;
            package.ActiveWindowTitle = windowTitle;
            package.ActiveProcessName = procName;
            package.DetectedBusinessSystem = bizCode;
            package.OcrErrorText = (ocrText != null) ? ocrText : "AutoCaptured";
            package.StackTrace = stack;
            package.ActionTrail = actionTrailSnapshot;
            package.NetProbes = netProbes;
            package.ScreenshotThumbBase64 = thumbBase64;

            sw.Stop();

            // 6. 序列化并入本地暂存队列，由后台出站线程重传
            string json = SimpleJsonSerialize(package);
            _spooler.Enqueue(json);

            // 触发立即尝试回传
            Task drainTask = _spooler.DrainQueueAsync(_reportUrl, _sensorToken);
        }

        public Task CaptureAndDispatchAsync(string triggerType)
        {
            return CaptureAndDispatchAsync(triggerType, null, IntPtr.Zero, null, 0, null);
        }

        private static string ResolveBusinessCode(string title, string process)
        {
            string combined = string.Format("{0} {1}", title ?? string.Empty, process ?? string.Empty).ToLowerInvariant();
            if (Regex.IsMatch(combined, @"emg|急诊|分诊|抢救|留观|绿通")) return "EMG";
            if (Regex.IsMatch(combined, @"pacs|dcm|影像|放射|超声|ct|mri|dicom|display")) return "PACS";
            if (Regex.IsMatch(combined, @"emr|病历|病程|病案")) return "EMR";
            if (Regex.IsMatch(combined, @"lis|检验|标本|化验|血常规")) return "LIS";
            if (Regex.IsMatch(combined, @"yb|医保|结算|统筹")) return "YB";
            if (Regex.IsMatch(combined, @"his|门诊|住院|医生站|挂号|收费|处方|医嘱|护士站|mandala|曼荼罗")) return "HIS";
            return "CLINICAL_WS";
        }

        private static string GetLocalIpAddress()
        {
            try
            {
                var host = System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName());
                foreach (var ip in host.AddressList)
                {
                    if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(ip))
                    {
                        return ip.ToString();
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }

        private static string SimpleJsonSerialize(ForensicPackage p)
        {
            return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(p);
        }
    }
}
