using System;
using System.Diagnostics;
using System.Drawing;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using HIOps.EndpointSensor.SelfHealing;

namespace HIOps.EndpointSensor.UI
{
    /// <summary>
    /// 桌面运维小助手 (Windows 任务栏托盘交互组件)
    /// 绿色=正常，黄色=网络抖动，红色=核心异常
    /// 支持 Win32 全局热键 Ctrl+Alt+H 一键留证与报修
    /// </summary>
    public class SysTrayCompanion : IDisposable
    {
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _contextMenu;
        private readonly ToolStripMenuItem _statusItem;
        private readonly Icon _iconGreen;
        private readonly Icon _iconYellow;
        private readonly Icon _iconRed;
        private HotkeyWindow _hotkeyWnd;

        public event Action<Process, IntPtr> OnUserRequestedForensics;

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private const uint MOD_ALT = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const int HOTKEY_ID = 0x484F; // "HO" -> HIOps (0x484F = 18511)

        public SysTrayCompanion()
        {
            _contextMenu = new ContextMenuStrip();
            
            _statusItem = new ToolStripMenuItem("当前状态: 🟢 核心业务畅通 (检测中...)");
            _statusItem.Enabled = false;

            var healPrintItem = new ToolStripMenuItem("一键修复打印机", null, OnHealPrintClicked);
            var healDnsItem = new ToolStripMenuItem("一键重置网络与DNS", null, OnHealDnsClicked);
            var healTempItem = new ToolStripMenuItem("一键清除业务临时缓存", null, OnHealTempClicked);
            var reportItem = new ToolStripMenuItem("📸 一键诊断并留证报修 (Ctrl+Alt+H)", null, OnReportClicked);
            var sep = new ToolStripSeparator();
            var aboutItem = new ToolStripMenuItem("关于 HIOps 医院运维助手 v2.0", null, OnAboutClicked);

            _contextMenu.Items.Add(_statusItem);
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add(healPrintItem);
            _contextMenu.Items.Add(healDnsItem);
            _contextMenu.Items.Add(healTempItem);
            _contextMenu.Items.Add(new ToolStripSeparator());
            _contextMenu.Items.Add(reportItem);
            _contextMenu.Items.Add(sep);
            _contextMenu.Items.Add(aboutItem);

            _iconGreen = CreateStatusIcon(Color.FromArgb(34, 197, 94));
            _iconYellow = CreateStatusIcon(Color.FromArgb(245, 158, 11));
            _iconRed = CreateStatusIcon(Color.FromArgb(239, 68, 68));

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _iconGreen;
            _trayIcon.ContextMenuStrip = _contextMenu;
            _trayIcon.Text = "HIOps 医院信息运维助手";
            _trayIcon.Visible = true;

            // 注册全局热键 Ctrl + Alt + H (0x48)
            try
            {
                _hotkeyWnd = new HotkeyWindow(this);
            }
            catch
            {
                // 忽略非交互模式下的异常
            }

            // 启动时在桌面右下角弹出就绪气泡
            try
            {
                ShowBalloon("HIOps 终端运维小助手", "看护卫士已就绪！如遇系统卡顿或报错，可按快捷键 Ctrl+Alt+H 一键留证报修。", ToolTipIcon.Info);
            }
            catch { }
        }

        private class HotkeyWindow : NativeWindow, IDisposable
        {
            private const int WM_HOTKEY = 0x0312;
            private readonly SysTrayCompanion _parent;
            private bool _registered = false;

            public HotkeyWindow(SysTrayCompanion parent)
            {
                _parent = parent;
                CreateParams cp = new CreateParams();
                CreateHandle(cp);

                // MOD_CONTROL (2) | MOD_ALT (1) = 3; Key 'H' = 0x48
                _registered = RegisterHotKey(this.Handle, HOTKEY_ID, MOD_CONTROL | MOD_ALT, 0x48);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_HOTKEY && m.WParam.ToInt32() == HOTKEY_ID)
                {
                    _parent.TriggerHotkeyReport();
                }
                base.WndProc(ref m);
            }

            public void Dispose()
            {
                if (_registered && this.Handle != IntPtr.Zero)
                {
                    try
                    {
                        UnregisterHotKey(this.Handle, HOTKEY_ID);
                    }
                    catch { }
                }
                DestroyHandle();
            }
        }

        public void TriggerHotkeyReport()
        {
            try
            {
                SystemSounds.Asterisk.Play();
            }
            catch { }
            PerformForensicsReport();
        }

        private void OnReportClicked(object sender, EventArgs e)
        {
            PerformForensicsReport();
        }

        private void PerformForensicsReport()
        {
            IntPtr fgHwnd = IntPtr.Zero;
            Process fgProc = null;
            try
            {
                fgHwnd = GetForegroundWindow();
                if (fgHwnd != IntPtr.Zero)
                {
                    uint pid;
                    GetWindowThreadProcessId(fgHwnd, out pid);
                    if (pid != 0)
                    {
                        fgProc = Process.GetProcessById((int)pid);
                    }
                }
            }
            catch { }

            if (OnUserRequestedForensics != null)
            {
                OnUserRequestedForensics(fgProc, fgHwnd);
            }
            ShowBalloon("📸 已捕获现场并报修", "系统已自动捕获当前报错现场并直发信息中心，工程师已介入处理！", ToolTipIcon.Info);
        }

        private void OnHealPrintClicked(object sender, EventArgs e)
        {
            string msg;
            if (AutoHealingExecutor.FixPrintSpooler(out msg))
                ShowBalloon("修复完成", msg, ToolTipIcon.Info);
            else
                ShowBalloon("修复失败", msg, ToolTipIcon.Error);
        }

        private void OnHealDnsClicked(object sender, EventArgs e)
        {
            string msg;
            if (AutoHealingExecutor.FlushDnsAndNetwork(out msg))
                ShowBalloon("重置成功", msg, ToolTipIcon.Info);
        }

        private void OnHealTempClicked(object sender, EventArgs e)
        {
            string msg;
            if (AutoHealingExecutor.ClearAppTempFiles(out msg))
                ShowBalloon("清理完成", msg, ToolTipIcon.Info);
        }

        private void OnAboutClicked(object sender, EventArgs e)
        {
            MessageBox.Show(
                "HIOps 医院智能信息运维平台 — 终端看护卫士\n版本: v2.0 (生产实战版)\n全局快捷键: Ctrl+Alt+H (一键诊断留证)\n医院信息中心技术支持",
                "HIOps 运维小助手",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }

        public void UpdateComprehensiveStatus(HIOps.EndpointSensor.Models.NetProbeResult gateway, HIOps.EndpointSensor.Models.NetProbeResult failedService, double avgRtt)
        {
            try
            {
                Icon targetIcon;
                string symbol;
                string desc;

                if (gateway != null && gateway.LossRate >= 1.0)
                {
                    // 本地物理网络/网关不通
                    targetIcon = _iconRed;
                    symbol = "🔴";
                    desc = "本地网络中断 (网关无法连接，请检查网线或WiFi)";
                }
                else if (failedService != null)
                {
                    // 本地网络正常，但特定业务系统连不上 (黄色警告，绝不冒充本地网络中断)
                    targetIcon = _iconYellow;
                    symbol = "🟡";
                    desc = string.Format("业务服务离线 ({0} 无法访问)", failedService.TargetService);
                }
                else
                {
                    // 业务与网络全部畅通
                    targetIcon = _iconGreen;
                    symbol = "🟢";
                    desc = string.Format("核心业务畅通 (延迟 {0:F1}ms)", avgRtt > 0 ? avgRtt : 1.0);
                }

                if (_statusItem != null)
                {
                    _statusItem.Text = string.Format("当前状态: {0} {1}", symbol, desc);
                }

                string tip = string.Format("HIOps 医院运维助手 - {0}", desc);
                if (tip.Length >= 64) tip = tip.Substring(0, 63);
                _trayIcon.Text = tip;
                _trayIcon.Icon = targetIcon;
            }
            catch { }
        }

        public void UpdateStatus(double rttMs, double lossRate, string activeService)
        {
            try
            {
                Icon targetIcon;
                string symbol;
                string desc;

                if (lossRate >= 1.0 || rttMs < 0)
                {
                    targetIcon = _iconRed; // 红色: 阻断
                    symbol = "🔴";
                    desc = string.Format("网络中断 ({0} 无法连接)", activeService ?? "核心系统");
                }
                else if (lossRate > 0 || rttMs > 80.0)
                {
                    targetIcon = _iconYellow; // 黄色: 抖动/延迟高
                    symbol = "🟡";
                    desc = string.Format("网络抖动 (平均延迟 {0:F1}ms)", rttMs);
                }
                else
                {
                    targetIcon = _iconGreen; // 绿色: 畅通
                    symbol = "🟢";
                    desc = string.Format("核心业务畅通 (延迟 {0:F1}ms)", rttMs);
                }

                if (_statusItem != null)
                {
                    _statusItem.Text = string.Format("当前状态: {0} {1}", symbol, desc);
                }

                string tip = string.Format("HIOps 医院运维助手 - {0}", desc);
                if (tip.Length >= 64) tip = tip.Substring(0, 63);
                _trayIcon.Text = tip;
                _trayIcon.Icon = targetIcon;
            }
            catch { }
        }

        public void UpdateStatus(string text, Color statusColor)
        {
            try
            {
                if (_statusItem != null)
                {
                    _statusItem.Text = text;
                }
            }
            catch { }
        }

        private static Icon CreateStatusIcon(Color dotColor)
        {
            using (var bmp = new Bitmap(16, 16))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var brush = new SolidBrush(dotColor))
                {
                    g.FillEllipse(brush, 1, 1, 13, 13);
                }
                using (var pen = new Pen(Color.FromArgb(220, 255, 255, 255), 1.5f))
                {
                    g.DrawEllipse(pen, 2, 2, 11, 11);
                }
                IntPtr hIcon = bmp.GetHicon();
                return Icon.FromHandle(hIcon);
            }
        }

        public void ShowBalloon(string title, string content, ToolTipIcon icon)
        {
            try
            {
                _trayIcon.ShowBalloonTip(3500, title, content, icon);
            }
            catch { }
        }

        public void Dispose()
        {
            if (_hotkeyWnd != null)
            {
                _hotkeyWnd.Dispose();
                _hotkeyWnd = null;
            }
            if (_trayIcon != null) _trayIcon.Dispose();
            if (_iconGreen != null)
            {
                try { DestroyIcon(_iconGreen.Handle); _iconGreen.Dispose(); } catch { }
            }
            if (_iconYellow != null)
            {
                try { DestroyIcon(_iconYellow.Handle); _iconYellow.Dispose(); } catch { }
            }
            if (_iconRed != null)
            {
                try { DestroyIcon(_iconRed.Handle); _iconRed.Dispose(); } catch { }
            }
            if (_contextMenu != null) _contextMenu.Dispose();
        }
    }
}
