using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using HIOps.EndpointSensor.Core;
using HIOps.EndpointSensor.UI;
using HIOps.EndpointSensor.Watchdogs;

namespace HIOps.EndpointSensor
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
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

                // 启动 30s 周期性遥测心跳工作器 (上报 CPU/内存/磁盘/健康画像至 HIOps 平台)
                var heartbeatWorker = new HeartbeatWorker();

                // 启动 UI Hang 看门狗定时器 (每 3 秒检查一次)
                var hangWatchdog = new UiHangWatchdogWorker();
                hangWatchdog.OnHangDetected += (proc, hWnd, title, duration) =>
                {
                    orchestrator.CaptureAndDispatchAsync("UI_HANG", proc, hWnd, null, duration, null);
                };

                var watchdogTimer = new System.Windows.Forms.Timer();
                watchdogTimer.Interval = 3000;
                watchdogTimer.Tick += (s, e) => hangWatchdog.CheckAllTargets();
                watchdogTimer.Start();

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

                        Application.Run();
                    }
                }
                else
                {
                    // 在 Session 0 (SYSTEM 无界面后台服务) 下维持消息循环或挂起等待
                    Application.Run();
                }

                actionTracker.Dispose();
                watchdogTimer.Dispose();
                heartbeatWorker.Dispose();
                crashWatcher.Dispose();
            }
        }
    }
}
