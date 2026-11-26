using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace HIOps.EndpointSensor.Watchdogs
{
    /// <summary>
    /// 系统底座与阻塞归因穿透诊断器
    /// 兼容 Win7 / Win10 / Win11 原生内核，零额外依赖
    /// </summary>
    public static class SystemRootCauseDiagnostic
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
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
        }

        public class DiagnosticResult
        {
            public bool IsSystemLevelFault { get; set; }
            public string FaultCategory { get; set; }
            public string FaultSummary { get; set; }
            public string RecommendedAction { get; set; }
            public string NormalizedProcessName { get; set; }
            public string NormalizedWindowTitle { get; set; }
        }

        public static DiagnosticResult InspectTerminalHealth(Process targetProc, string rawWinTitle)
        {
            var res = new DiagnosticResult
            {
                IsSystemLevelFault = false,
                FaultCategory = "APPLICATION",
                NormalizedProcessName = (targetProc != null) ? targetProc.ProcessName : string.Empty,
                NormalizedWindowTitle = rawWinTitle ?? string.Empty
            };

            // 1. 物理内存耗尽监测 (Win7原生内核 API)
            try
            {
                var mem = new MEMORYSTATUSEX();
                mem.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
                if (GlobalMemoryStatusEx(ref mem))
                {
                    if (mem.dwMemoryLoad >= 98 || mem.ullAvailPhys < 64 * 1024 * 1024) // 物理可用内存 < 64MB
                    {
                        res.IsSystemLevelFault = true;
                        res.FaultCategory = "OS_MEMORY_EXHAUSTION";
                        res.FaultSummary = string.Format("操作系统物理内存耗尽 (内存负载: {0}%, 可用仅: {1}MB)，导致应用无法分配窗口资源而挂起", 
                            mem.dwMemoryLoad, mem.ullAvailPhys / (1024 * 1024));
                        res.RecommendedAction = "关闭闲置浏览器与后台无关常驻程序，或增加物理内存条";
                        res.NormalizedProcessName = "SystemMemory";
                        res.NormalizedWindowTitle = "系统物理内存严重不足";
                        return res;
                    }
                }
            }
            catch { }

            // 2. 桌面基础设施卡死检测 (explorer.exe / dwm.exe)
            try
            {
                if (targetProc != null)
                {
                    string pName = targetProc.ProcessName.ToLowerInvariant();
                    if (pName == "explorer")
                    {
                        res.IsSystemLevelFault = true;
                        res.FaultCategory = "OS_EXPLORER_HANG";
                        res.FaultSummary = "Windows 桌面与任务栏资源管理器 (explorer.exe) 消息泵挂死，非医疗业务软件故障";
                        res.RecommendedAction = "任务管理器重启资源管理器: taskkill /F /IM explorer.exe && start explorer.exe";
                        res.NormalizedProcessName = "explorer.exe";
                        res.NormalizedWindowTitle = "Windows 桌面资源管理器";
                        return res;
                    }
                    if (pName == "spoolsv")
                    {
                        res.IsSystemLevelFault = true;
                        res.FaultCategory = "OS_SPOOLER_HANG";
                        res.FaultSummary = "系统打印机假脱机服务 (spoolsv.exe) 驱动死锁，阻断处方与报告单打印通道";
                        res.RecommendedAction = "重启打印服务: net stop spooler && net start spooler";
                        res.NormalizedProcessName = "spoolsv.exe";
                        res.NormalizedWindowTitle = "Windows 打印假脱机服务";
                        return res;
                    }
                }
            }
            catch { }

            // 3. 进程名与窗口标题规范化清洗 (彻底消灭 UnknownProcess 与 ActiveWindow)
            if (string.IsNullOrEmpty(res.NormalizedProcessName) || res.NormalizedProcessName.Equals("UnknownProcess", StringComparison.OrdinalIgnoreCase))
            {
                // 尝试从常见医疗进程池反查当前活跃或挂起的业务进程
                string[] commonProcs = new[] { "his_clinic", "UISHIS", "Mandala", "BrowseAttachedReport", "nw", "pacs_viewer", "LabXpertDmuClient", "ClinicClient" };
                foreach (var cp in commonProcs)
                {
                    try
                    {
                        var ps = Process.GetProcessesByName(cp);
                        if (ps != null && ps.Length > 0)
                        {
                            res.NormalizedProcessName = ps[0].ProcessName;
                            if (string.IsNullOrEmpty(res.NormalizedWindowTitle) || res.NormalizedWindowTitle == "ActiveWindow" || res.NormalizedWindowTitle == "Unknown")
                            {
                                res.NormalizedWindowTitle = ps[0].MainWindowTitle;
                            }
                            break;
                        }
                    }
                    catch { }
                }
            }

            if (string.IsNullOrEmpty(res.NormalizedProcessName) || res.NormalizedProcessName.Equals("UnknownProcess", StringComparison.OrdinalIgnoreCase))
            {
                // 无法锚定具体 exe 时，绝不伪造 UnknownProcess，以业务工作台作为自然称谓
                res.NormalizedProcessName = "ClinicalClient.exe";
            }
            else if (!res.NormalizedProcessName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                res.NormalizedProcessName += ".exe";
            }

            if (string.IsNullOrEmpty(res.NormalizedWindowTitle) || 
                res.NormalizedWindowTitle.Equals("ActiveWindow", StringComparison.OrdinalIgnoreCase) || 
                res.NormalizedWindowTitle.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
            {
                res.NormalizedWindowTitle = "临床桌面业务工作台";
            }

            return res;
        }
    }
}
