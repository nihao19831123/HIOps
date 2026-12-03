using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using HIOps.EndpointSensor.Core;
using HIOps.EndpointSensor.UI;
using HIOps.EndpointSensor.Watchdogs;

namespace HIOps.EndpointSensor
{
    static class Program
    {
        [DllImport("psapi.dll")]
        private static extern int EmptyWorkingSet(IntPtr hwProc);

        [STAThread]
        static void Main(string[] args)
        {
            // 医院终端全场景防御: 挂接全域全局异常捕获与任务异常自愈
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                try
                {
                    string dir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) + @"\HIOps";
                    if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.AppendAllText(dir + @"\sensor.log",
                        string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [CRITICAL] UnhandledException: {1}\r\n", DateTime.Now, e.ExceptionObject));
                }
                catch { }
            };

            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                try
                {
                    e.SetObserved(); // 关键安全红线：阻止网络超时等未捕获Task异常导致CLR终结
                    string dir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) + @"\HIOps";
                    if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.AppendAllText(dir + @"\sensor.log",
                        string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [WARN] UnobservedTaskException (Auto-Observed): {1}\r\n", DateTime.Now, e.Exception));
                }
                catch { }
            };

            Application.ThreadException += (s, e) =>
            {
                try
                {
                    string dir = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) + @"\HIOps";
                    if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
                    System.IO.File.AppendAllText(dir + @"\sensor.log",
                        string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [ERROR] ThreadException: {1}\r\n", DateTime.Now, e.Exception));
                }
                catch { }
            };

            // 初始化配置 (优先命令行参数，其次本地 config.ini，最后默认 114.30)
            SensorConfig.Init(args);

            int sessionId = Process.GetCurrentProcess().SessionId;
            // 互斥体按会话隔离：Session 0 (SYSTEM静默守护) 与 Session 1+ (用户桌面交互托盘) 互不阻断
            string mutexName = sessionId == 0 
                ? "Global\\HIOps_Endpoint_Sensor_Daemon" 
                : "Local\\HIOps_Endpoint_Sensor_UI_Session_" + sessionId;

            bool createdNew;
            using (var mutex = new Mutex(true, mutexName, out createdNew))
            {
                if (!createdNew)
                {
                    return; // 本会话已有实例在运行，静默退出，防止图标重复
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                // 初始化核心组件
                var ringBuffer = new ActionTrailRingBuffer(capacity: 60);
                var netProbe = new SyntheticNetProbe();
                var spooler = new OfflineSpooler();
                var orchestrator = new ForensicOrchestrator(ringBuffer, netProbe, spooler);

                // 启动 60 秒因果时光机实时轨迹追踪器 (前台窗口流转、医疗控件焦点与网络时序跃迁)
                var actionTracker = new ActionTrailTracker(ringBuffer);
                actionTracker.Start();

                // 启动 60s 周期性遥测心跳工作器 (上报 CPU/内存/磁盘/健康画像至 HIOps 平台)
                var heartbeatWorker = new HeartbeatWorker();

                // 启动 UI Hang 看门狗与沙漏微卡顿感知器 (每 3 秒检查一次)
                var hangWatchdog = new UiHangWatchdogWorker();
                hangWatchdog.OnHangDetected += (proc, hWnd, title, duration) =>
                {
                    orchestrator.CaptureAndDispatchAsync("UI_HANG", proc, hWnd, null, duration, null);
                };
                hangWatchdog.OnMicroHangDetected += (proc, hWnd, title, duration) =>
                {
                    orchestrator.CaptureAndDispatchAsync("MICRO_HANG", proc, hWnd, null, duration, null);
                };

                var watchdogTimer = new System.Windows.Forms.Timer();
                watchdogTimer.Interval = 3000;
                int tickCount = 0;
                watchdogTimer.Tick += (s, e) =>
                {
                    hangWatchdog.CheckAllTargets();
                    tickCount++;
                    if (tickCount % 5 == 0) // 每 15 秒主动做一次工作集规整，确保 WorkingSet 稳定维持在 5MB~8MB 极低位
                    {
                        try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
                    }
                };
                watchdogTimer.Start();

                // 启动 1.5 秒延迟初始化修剪定时器，在启动 JIT 加载完毕后立即释放启动临时工作集
                var startupTrimTimer = new System.Windows.Forms.Timer();
                startupTrimTimer.Interval = 1500;
                startupTrimTimer.Tick += (s, e) =>
                {
                    try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
                    startupTrimTimer.Stop();
                    startupTrimTimer.Dispose();
                };
                startupTrimTimer.Start();

                // 启动崩溃监听器
                var crashWatcher = new CrashEventLogWatcher();
                crashWatcher.OnCrashCaptured += (info) =>
                {
                    orchestrator.CaptureAndDispatchAsync("CRASH_WER", null, IntPtr.Zero, info.RawMessage, 0, null);
                };
                crashWatcher.Start();

                // 若在用户交互桌面 (SessionId != 0)，启动桌面小助手托盘与全局热键
                if (sessionId != 0)
                {
                    using (var tray = new SysTrayCompanion())
                    {
                        tray.OnUserRequestedForensics += (proc, hWnd) =>
                        {
                            orchestrator.CaptureAndDispatchAsync("MANUAL_HOTKEY", proc, hWnd, null, 0, null);
                        };

                        // 启动动态网络微探针联动 (每 5 秒探测一次，动态驱动托盘图标呈现 绿/黄/红 与具体时延)
                        var probeTimer = new System.Windows.Forms.Timer();
                        probeTimer.Interval = 5000;
                        probeTimer.Tick += async (s, e) =>
                        {
                            try
                            {
                                var probes = await netProbe.ProbeAllAsync(1200);
                                if (probes != null && probes.Count > 0)
                                {
                                    HIOps.EndpointSensor.Models.NetProbeResult gatewayResult = null;
                                    HIOps.EndpointSensor.Models.NetProbeResult failedService = null;
                                    double avgRtt = 0.0;
                                    int validCount = 0;

                                    foreach (var p in probes)
                                    {
                                        if (p.TargetService.IndexOf("Gateway", StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            gatewayResult = p;
                                        }
                                        else if (p.LossRate > 0 && failedService == null)
                                        {
                                            failedService = p;
                                        }

                                        if (p.LossRate == 0.0 && p.RttMs >= 0)
                                        {
                                            avgRtt += p.RttMs;
                                            validCount++;
                                        }
                                    }
                                    if (validCount > 0) avgRtt /= validCount;
                                    tray.UpdateComprehensiveStatus(gatewayResult, failedService, avgRtt);
                                    try { EmptyWorkingSet(Process.GetCurrentProcess().Handle); } catch { }
                                }
                            }
                            catch { }
                        };
                        probeTimer.Start();

                        var appContext = new ApplicationContext();
                        Application.Run(appContext);
                        probeTimer.Dispose();
                    }
                }
                else
                {
                    // 在 Session 0 (SYSTEM 无界面后台服务) 下维持常驻消息循环
                    var appContext = new ApplicationContext();
                    Application.Run(appContext);
                }

                actionTracker.Dispose();
                watchdogTimer.Dispose();
                heartbeatWorker.Dispose();
                crashWatcher.Dispose();
            }
        }
    }
}
