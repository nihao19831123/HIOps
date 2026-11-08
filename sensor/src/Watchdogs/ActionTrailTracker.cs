using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using HIOps.EndpointSensor.Core;
using HIOps.EndpointSensor.Models;

namespace HIOps.EndpointSensor.Watchdogs
{
    /// <summary>
    /// 60秒因果时光机轨迹追踪器 (Action Trail Tracker)
    /// 非侵入式捕获前台窗口切换 (EVENT_SYSTEM_FOREGROUND)、控件焦点流转 (EVENT_OBJECT_FOCUS) 与网络/系统时序标记
    /// 严守医疗级 PII 防火墙红线：绝不记录键盘敲击内容与病历文字
    /// </summary>
    public class ActionTrailTracker : IDisposable
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWinEventHook(
            uint eventMin,
            uint eventMax,
            IntPtr hmodWinEventProc,
            WinEventDelegate lpfnWinEventProc,
            uint idProcess,
            uint idThread,
            uint dwFlags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        private delegate void WinEventDelegate(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hWnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime);

        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
        private const uint EVENT_OBJECT_FOCUS = 0x8005;
        private const uint WINEVENT_OUTOFCONTEXT = 0x0000;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

        private readonly ActionTrailRingBuffer _ringBuffer;
        private readonly WinEventDelegate _eventDelegate;
        private IntPtr _hHookForeground = IntPtr.Zero;
        private IntPtr _hHookFocus = IntPtr.Zero;

        private System.Threading.Timer _milestoneTimer;
        private bool _isDisposed = false;

        private IntPtr _lastHwnd = IntPtr.Zero;
        private string _lastTitle = "";
        private DateTime _lastEventTime = DateTime.MinValue;

        // 进程名缓存，避免高频反射查询
        private readonly Dictionary<uint, string> _pidCache = new Dictionary<uint, string>();
        private DateTime _lastCacheClear = DateTime.UtcNow;

        // 医院常见核心业务进程标识
        private readonly HashSet<string> _medicalProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Mandala.Platform", "Mandala", "Display", "javaw", "java",
            "HIS", "EMR", "LIS", "PACSViewer", "PACS", "ClinicClient",
            "his_clinic", "pacs_viewer", "nw", "chrome"
        };

        public ActionTrailTracker(ActionTrailRingBuffer ringBuffer)
        {
            if (ringBuffer == null) throw new ArgumentNullException("ringBuffer");
            _ringBuffer = ringBuffer;
            _eventDelegate = new WinEventDelegate(OnWinEvent);
        }

        public void Start()
        {
            try
            {
                // 1. 注册前台窗口切换事件钩子
                _hHookForeground = SetWinEventHook(
                    EVENT_SYSTEM_FOREGROUND,
                    EVENT_SYSTEM_FOREGROUND,
                    IntPtr.Zero,
                    _eventDelegate,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS
                );

                // 2. 注册控件焦点切换钩子 (捕捉按钮点击/Tab切换因果)
                _hHookFocus = SetWinEventHook(
                    EVENT_OBJECT_FOCUS,
                    EVENT_OBJECT_FOCUS,
                    IntPtr.Zero,
                    _eventDelegate,
                    0,
                    0,
                    WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS
                );

                // 3. 初始打入时光机就绪标记
                _ringBuffer.Enqueue(ActionType.SYS_EVENT, "ACTION_TRAIL", "因果时光机内核就绪，监听已激活");

                // 4. 启动轻量级网络与资源跃迁定时器 (每 5 秒采样一次网络会话因果)
                _milestoneTimer = new System.Threading.Timer(OnMilestoneTick, null, 5000, 5000);
            }
            catch (Exception ex)
            {
                _ringBuffer.Enqueue(ActionType.SYS_EVENT, "ACTION_TRAIL_ERR", "启动钩子异常: " + ex.Message);
            }
        }

        private void OnWinEvent(
            IntPtr hWinEventHook,
            uint eventType,
            IntPtr hWnd,
            int idObject,
            int idChild,
            uint dwEventThread,
            uint dwmsEventTime)
        {
            if (_isDisposed || hWnd == IntPtr.Zero) return;

            try
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0) return;

                string procName = GetProcessName(pid);

                var titleSb = new StringBuilder(256);
                GetWindowText(hWnd, titleSb, 256);
                string title = MaskPii(titleSb.ToString().Trim());

                var classSb = new StringBuilder(128);
                GetClassName(hWnd, classSb, 128);
                string className = classSb.ToString().Trim();

                DateTime now = DateTime.UtcNow;

                if (eventType == EVENT_SYSTEM_FOREGROUND)
                {
                    // 去重抑制：同一窗口 500ms 内不重复上报
                    if (hWnd == _lastHwnd && title == _lastTitle && (now - _lastEventTime).TotalMilliseconds < 500)
                    {
                        return;
                    }

                    _lastHwnd = hWnd;
                    _lastTitle = title;
                    _lastEventTime = now;

                    string displayTitle = string.IsNullOrEmpty(title) ? "(无标题窗口)" : title;
                    string detail = string.Format("标题: {0} | 类名: {1} | PID: {2}", displayTitle, className, pid);

                    _ringBuffer.Enqueue(ActionType.WINDOW_SWITCH, procName, detail);
                }
                else if (eventType == EVENT_OBJECT_FOCUS)
                {
                    // 仅当焦点落在医疗业务进程时记录，避免非业务界面噪音
                    if (IsMedicalProcess(procName))
                    {
                        string ctlName = string.IsNullOrEmpty(title) ? className : title;
                        string detail = string.Format("焦点控件: {0} | 控件类: {1}", ctlName, className);
                        _ringBuffer.Enqueue(ActionType.UI_CLICK, procName, detail);
                    }
                }
            }
            catch
            {
                // 静默消化，绝不影响临床宿主程序
            }
        }

        private void OnMilestoneTick(object state)
        {
            if (_isDisposed) return;

            try
            {
                // 1. 监测核心医疗数据库连接跃迁 (Oracle 1521 / SQLServer 1433 / API 5080)
                var ipProps = IPGlobalProperties.GetIPGlobalProperties();
                var conns = ipProps.GetActiveTcpConnections();

                foreach (var c in conns)
                {
                    if (c.State == TcpState.Established)
                    {
                        int rPort = c.RemoteEndPoint.Port;
                        if (rPort == 1521 || rPort == 1433 || rPort == 5080 || rPort == 8010)
                        {
                            string svcName = (rPort == 1521) ? "Oracle_HIS_DB" : ((rPort == 1433) ? "SQLServer_DB" : "HIOps_API");
                            string detail = string.Format("连接存活 -> {0}:{1} ({2})", c.RemoteEndPoint.Address, rPort, svcName);
                            // 稀疏记录，每周期最多记录一次特征连接
                            _ringBuffer.Enqueue(ActionType.NET_PROBE, "TCP_" + rPort, detail);
                            break;
                        }
                    }
                }
            }
            catch { }
        }

        private string GetProcessName(uint pid)
        {
            lock (_pidCache)
            {
                if ((DateTime.UtcNow - _lastCacheClear).TotalMinutes > 5)
                {
                    _pidCache.Clear();
                    _lastCacheClear = DateTime.UtcNow;
                }

                string name;
                if (_pidCache.TryGetValue(pid, out name))
                {
                    return name;
                }

                try
                {
                    using (var p = Process.GetProcessById((int)pid))
                    {
                        name = p.ProcessName + ".exe";
                    }
                }
                catch
                {
                    name = "Process_" + pid;
                }

                _pidCache[pid] = name;
                return name;
            }
        }

        private bool IsMedicalProcess(string procName)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            string clean = procName.Replace(".exe", "").Trim();
            return _medicalProcesses.Contains(clean);
        }

        /// <summary>
        /// PII 防火墙：严格脱敏身份证、手机号与病案号特征文本
        /// </summary>
        public static string MaskPii(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            try
            {
                // 身份证号脱敏 18 位 (使用 (?<!\d) 与 (?!\d) 兼容汉字相连边界)
                text = Regex.Replace(text, @"(?<!\d)([1-9]\d{5})\d{8}(\w{4})(?!\d)", "$1********$2");
                // 手机号脱敏 11 位
                text = Regex.Replace(text, @"(?<!\d)(1[3-9]\d)\d{4}(\d{4})(?!\d)", "$1****$2");
                // 连续 8 位以上纯数字模糊 (病案号/就诊卡号)
                text = Regex.Replace(text, @"(?<!\d)\d{8,}(?!\d)", "******");
            }
            catch { }
            return text;
        }

        public void Dispose()
        {
            _isDisposed = true;

            if (_milestoneTimer != null)
            {
                try { _milestoneTimer.Dispose(); } catch { }
                _milestoneTimer = null;
            }

            if (_hHookForeground != IntPtr.Zero)
            {
                try { UnhookWinEvent(_hHookForeground); } catch { }
                _hHookForeground = IntPtr.Zero;
            }

            if (_hHookFocus != IntPtr.Zero)
            {
                try { UnhookWinEvent(_hHookFocus); } catch { }
                _hHookFocus = IntPtr.Zero;
            }
        }
    }
}
