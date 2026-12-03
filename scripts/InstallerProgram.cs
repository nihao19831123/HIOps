using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("HIOps 医院智能终端看护探针静默安装程序")]
[assembly: AssemblyDescription("HIOps Endpoint Sensor Standalone Installer")]
[assembly: AssemblyCompany("HIOps 信息运维中心")]
[assembly: AssemblyProduct("HIOps 医院智能信息运维平台")]
[assembly: AssemblyCopyright("Copyright © 2026")]
[assembly: AssemblyVersion("2.2.0.0")]
[assembly: AssemblyFileVersion("2.2.0.0")]

namespace HIOps.Installer
{
    class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            bool isSilent = false;
            bool isUninstall = false;

            foreach (var arg in args)
            {
                string a = arg.Trim().ToLowerInvariant();
                if (a == "/s" || a == "-s" || a == "/silent" || a == "/quiet" || a == "-silent" || a == "-quiet" || a == "/qn")
                {
                    isSilent = true;
                }
                if (a == "/u" || a == "-u" || a == "/uninstall" || a == "-uninstall")
                {
                    isUninstall = true;
                }
            }

            Log("==================================================================");
            Log(string.Format("HIOps 安装程序启动 - 时间: {0:yyyy-MM-dd HH:mm:ss}", DateTime.Now));
            Log(string.Format("操作系统: {0} ({1})", Environment.OSVersion, Environment.Is64BitOperatingSystem ? "64位" : "32位"));
            Log(string.Format("计算机名: {0}, 当前用户: {1}", Environment.MachineName, Environment.UserName));
            bool isAdmin = IsAdministrator();
            Log(string.Format("管理员权限: {0}", isAdmin ? "是" : "否 (已启用用户级静默自愈安装模式)"));
            Log(string.Format(".NET CLR 运行时版本: {0}", Environment.Version));
            Log(string.Format("命令行参数: {0}", string.Join(" ", args)));
            Log(string.Format("运行模式: {0}, 静默模式: {1}", isUninstall ? "卸载" : "安装", isSilent ? "是" : "否"));

            try
            {
                if (isUninstall)
                {
                    int res = PerformUninstall(isSilent);
                    Log(string.Format("卸载完成，返回值: {0}", res));
                    return res;
                }
                else
                {
                    int res = PerformInstall(isSilent, isAdmin);
                    Log(string.Format("安装完成，返回值: {0}", res));
                    return res;
                }
            }
            catch (Exception ex)
            {
                Log(string.Format("【严重错误】操作失败: {0}\r\n堆栈详情:\r\n{1}", ex.Message, ex.StackTrace));
                if (!isSilent)
                {
                    MessageBox.Show("安装遇到错误，详情已记录到日志文件：\nC:\\ProgramData\\HIOps\\install.log\n\n错误信息: " + ex.Message, "HIOps 安装错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return 1;
            }
        }

        static int PerformInstall(bool isSilent, bool isAdmin)
        {
            string targetDir;
            string spoolDir;

            if (isAdmin)
            {
                string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                targetDir = Path.Combine(programFiles, @"HIOps\Sensor");
                string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                spoolDir = Path.Combine(programData, @"HIOps\spool");
            }
            else
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                targetDir = Path.Combine(localAppData, @"HIOps\Sensor");
                spoolDir = Path.Combine(localAppData, @"HIOps\spool");
            }

            // 防御性检查: 若 ProgramFiles 尝试写入失败，自动无缝降级到 LocalAppData
            try
            {
                if (!Directory.Exists(targetDir))
                {
                    Directory.CreateDirectory(targetDir);
                }
            }
            catch (UnauthorizedAccessException)
            {
                Log("ProgramFiles 目录写入受限，自动平滑切换至 LocalAppData 目录安装...");
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                targetDir = Path.Combine(localAppData, @"HIOps\Sensor");
                spoolDir = Path.Combine(localAppData, @"HIOps\spool");
                if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
            }

            try
            {
                if (!Directory.Exists(spoolDir)) Directory.CreateDirectory(spoolDir);
            }
            catch { }

            string targetExe = Path.Combine(targetDir, "HIOps.EndpointSensor.exe");
            Log(string.Format("安装目标目录: {0}", targetDir));
            Log(string.Format("离线缓冲目录: {0}", spoolDir));

            // 1. 关闭正在运行的旧版本探针进程，防止文件占用锁死报错
            Log("检查并关闭可能已运行的旧版本探针进程...");
            KillRunningSensors();

            // 2. 从内嵌资源提取 HIOps.EndpointSensor.exe (具备智能提权降级与进程占用热更重命名能力)
            Log("正在释放探针核心二进制文件...");
            var asm = Assembly.GetExecutingAssembly();
            byte[] sensorBytes;
            using (var stream = asm.GetManifestResourceStream("SensorPayload") ?? asm.GetManifestResourceStream("HIOps.EndpointSensor.exe"))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("未找到内嵌探针二进制资源 (SensorPayload / HIOps.EndpointSensor.exe)。");
                }
                sensorBytes = new byte[stream.Length];
                stream.Read(sensorBytes, 0, sensorBytes.Length);
            }

            // 安全写入二进制文件：如遇权限不足自动平滑降级，如遇文件锁占用自动改名热更
            targetExe = SafeWriteBinary(targetDir, "HIOps.EndpointSensor.exe", sensorBytes, ref targetDir);
            Log(string.Format("探针核心写入成功: {0} (大小: {1} 字节)", targetExe, sensorBytes.Length));

            // 3. 写入或更新 config.ini 配置文件
            string targetConfig = Path.Combine(targetDir, "config.ini");
            if (!File.Exists(targetConfig))
            {
                Log("目标机尚无 config.ini，释放默认连接配置...");
                using (var cstream = asm.GetManifestResourceStream("ConfigPayload") ?? asm.GetManifestResourceStream("config.ini"))
                {
                    if (cstream != null)
                    {
                        byte[] cbuf = new byte[cstream.Length];
                        cstream.Read(cbuf, 0, cbuf.Length);
                        File.WriteAllBytes(targetConfig, cbuf);
                    }
                    else
                    {
                        string defaultIni = "# HIOps Client Configuration\r\nServerUrl=http://192.168.2.17:5080\r\nAgentKey=hiops_3a2f5033c247fb06d2c8867fee93205fe46bd416d44c1d42d9f3fc2aa2aadaae\r\nHeartbeatSeconds=60\r\nProbeTargets=Gateway:auto,HIOps_API:192.168.2.17:5080,Zabbix:192.168.2.18:10051\r\n";
                        File.WriteAllText(targetConfig, defaultIni);
                    }
                }
                Log("config.ini 配置文件生成完成。");
            }
            else
            {
                Log("检测到已存在本地 config.ini，保留既有网络配置并自动清理废弃模板探测项...");
                SanitizeExistingConfigIni(targetConfig);
            }
            string commonConfig = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"HIOps\config.ini");
            if (File.Exists(commonConfig))
            {
                SanitizeExistingConfigIni(commonConfig);
            }

            // 4. 注册自启动看护任务 (优先计划任务，受限自动回退至注册表 Run 键)
            bool autoStartRegistered = false;
            try
            {
                Log("正在通过 schtasks 注册自启动看护计划任务...");
                string schArgs = isAdmin
                    ? string.Format("/create /tn \"HIOps_Endpoint_Sensor\" /tr \"\\\"{0}\\\"\" /sc onlogon /rl highest /f", targetExe)
                    : string.Format("/create /tn \"HIOps_Endpoint_Sensor\" /tr \"\\\"{0}\\\"\" /sc onlogon /f", targetExe);

                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = schArgs,
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc != null)
                    {
                        string schOut = proc.StandardOutput.ReadToEnd();
                        string schErr = proc.StandardError.ReadToEnd();
                        proc.WaitForExit(5000);
                        if (proc.ExitCode == 0)
                        {
                            autoStartRegistered = true;
                            Log(string.Format("schtasks 注册成功: {0}", schOut.Trim()));
                        }
                        else
                        {
                            Log(string.Format("schtasks 返回错误 (ExitCode={0}): {1}", proc.ExitCode, schErr.Trim()));
                        }
                    }
                }
            }
            catch (Exception schEx)
            {
                Log(string.Format("schtasks 发生异常: {0}", schEx.Message));
            }

            // 若计划任务受限失败，自动回退写入 HKCU Run 注册表键
            if (!autoStartRegistered)
            {
                try
                {
                    Log("计划任务受限，启用注册表 HKCU Run 启动键通道...");
                    using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    {
                        if (rk != null)
                        {
                            rk.SetValue("HIOps_Endpoint_Sensor", "\"" + targetExe + "\"");
                            autoStartRegistered = true;
                            Log("已成功在当前用户注册表注册自启动。");
                        }
                    }
                }
                catch (Exception regEx)
                {
                    Log(string.Format("注册表写入告警: {0}", regEx.Message));
                }
            }

            // 4.1 写入 Windows 控制面板“卸载或更改程序”注册表项 (彻底免除 PCA 程序兼容性助手弹窗)
            try
            {
                RegistryKey arpBase = isAdmin ? Registry.LocalMachine : Registry.CurrentUser;
                using (var arpKey = arpBase.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\HIOps_Endpoint_Sensor"))
                {
                    if (arpKey != null)
                    {
                        arpKey.SetValue("DisplayName", "HIOps 医院智能终端运维看护探针");
                        arpKey.SetValue("DisplayVersion", "2.2.0");
                        arpKey.SetValue("Publisher", "HIOps 信息运维中心");
                        arpKey.SetValue("InstallLocation", targetDir);
                        arpKey.SetValue("DisplayIcon", targetExe);
                        arpKey.SetValue("UninstallString", "\"" + targetExe + "\" /u");
                        arpKey.SetValue("NoModify", 1, RegistryValueKind.DWord);
                        arpKey.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                        Log("已成功写入系统安装登记项 (已阻断 PCA 兼容性助手误报)。");
                    }
                }
            }
            catch (Exception arpEx)
            {
                Log(string.Format("登记安装信息告警: {0}", arpEx.Message));
            }

            // 5. 启动探针进程
            Log("正在拉起探针后台常驻服务...");
            try
            {
                var runPsi = new ProcessStartInfo
                {
                    FileName = targetExe,
                    WorkingDirectory = targetDir,
                    UseShellExecute = true
                };
                Process.Start(runPsi);
                Log("探针主进程拉起成功！");
            }
            catch (Exception startEx)
            {
                Log(string.Format("启动探针主进程时告警: {0}", startEx.Message));
            }

            if (!isSilent)
            {
                MessageBox.Show(
                    "HIOps 医院智能终端看护探针已成功安装并启动！\n\n• 任务栏右下角已加载运维小助手。\n• 客户端遇假死、卡顿或闪退将自动感知并上报信息中心。",
                    "HIOps 探针安装成功",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            return 0;
        }

        static int PerformUninstall(bool isSilent)
        {
            Log("开始执行卸载流程...");
            // 杀死正在运行的探针
            foreach (var p in Process.GetProcessesByName("HIOps.EndpointSensor"))
            {
                try
                {
                    Log(string.Format("终止进程 PID={0}...", p.Id));
                    p.Kill();
                    p.WaitForExit(3000);
                }
                catch { }
            }

            // 1. 删除开机计划任务
            try
            {
                Log("正在删除系统自启动看护任务计划...");
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = "/delete /tn \"HIOps_Endpoint_Sensor\" /f",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc != null) proc.WaitForExit(5000);
                }
            }
            catch { }

            // 2. 清理注册表 Run 键与卸载登记项
            try
            {
                using (var rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (rk != null && rk.GetValue("HIOps_Endpoint_Sensor") != null)
                    {
                        rk.DeleteValue("HIOps_Endpoint_Sensor", false);
                        Log("已移除注册表自启动项。");
                    }
                }
                Registry.LocalMachine.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\HIOps_Endpoint_Sensor", false);
                Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\HIOps_Endpoint_Sensor", false);
                Log("已清理系统控制面板卸载登记项。");
            }
            catch { }

            // 3. 删除可能存在的两个安装目录 (ProgramFiles 或 LocalAppData) 及残留 config.ini
            try
            {
                string commonConfig = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"HIOps\config.ini");
                if (File.Exists(commonConfig)) File.Delete(commonConfig);
            }
            catch { }

            string[] dirs = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"HIOps\Sensor"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"HIOps\Sensor")
            };

            foreach (var targetDir in dirs)
            {
                try
                {
                    if (Directory.Exists(targetDir))
                    {
                        Log(string.Format("删除安装文件目录: {0}", targetDir));
                        Directory.Delete(targetDir, true);
                    }
                }
                catch (Exception ex)
                {
                    Log(string.Format("清理目录时发生告警: {0}", ex.Message));
                }
            }

            if (!isSilent)
            {
                MessageBox.Show("HIOps 终端看护探针已完全卸载并移除系统服务。", "HIOps 卸载成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            return 0;
        }

        static void SanitizeExistingConfigIni(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                string content = File.ReadAllText(path, System.Text.Encoding.UTF8);
                if (content.IndexOf("192.168.2.17:1521", StringComparison.OrdinalIgnoreCase) < 0) return;

                var lines = File.ReadAllLines(path, System.Text.Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string trimmed = lines[i].Trim();
                    int eq = trimmed.IndexOf('=');
                    if (eq > 0)
                    {
                        string k = trimmed.Substring(0, eq).Trim().ToLowerInvariant();
                        if (k == "probetargets" || k == "probes" || k == "targets")
                        {
                            string v = trimmed.Substring(eq + 1).Trim();
                            var parts = v.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
                            var kept = new System.Collections.Generic.List<string>();
                            foreach (var p in parts)
                            {
                                string item = p.Trim();
                                if (!string.IsNullOrEmpty(item) && item.IndexOf("192.168.2.17:1521", StringComparison.OrdinalIgnoreCase) < 0)
                                    kept.Add(item);
                            }
                            lines[i] = trimmed.Substring(0, eq).Trim() + "=" + (kept.Count > 0 ? string.Join(",", kept.ToArray()) : "Gateway:auto,HIOps_API:192.168.2.17:5080,Zabbix:192.168.2.18:10051");
                        }
                    }
                }
                File.WriteAllLines(path, lines, System.Text.Encoding.UTF8);
                Log("已自动从既有 config.ini 中移除废弃模板项 192.168.2.17:1521: " + path);
            }
            catch { }
        }

        static void KillRunningSensors()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("HIOps.EndpointSensor"))
                {
                    try
                    {
                        Log(string.Format("终止旧探针进程 PID={0}...", p.Id));
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                    catch { }
                }
            }
            catch { }

            // 补充使用 taskkill 强杀，突破非提权进程句柄归属限制
            try
            {
                var psi = new ProcessStartInfo("taskkill.exe", "/f /im HIOps.EndpointSensor.exe")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc != null) proc.WaitForExit(3000);
                }
            }
            catch { }
        }

        static string SafeWriteBinary(string targetDir, string fileName, byte[] content, ref string actualTargetDir)
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string fallbackDir = Path.Combine(localAppData, @"HIOps\Sensor");

            string currentDir = targetDir;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (!Directory.Exists(currentDir))
                    {
                        Directory.CreateDirectory(currentDir);
                    }

                    string destFile = Path.Combine(currentDir, fileName);
                    if (File.Exists(destFile))
                    {
                        try
                        {
                            File.Delete(destFile);
                        }
                        catch (IOException)
                        {
                            // 进程锁定或释放延迟，Windows 允许重命名被占用的执行体
                            string oldFile = destFile + "." + DateTime.Now.Ticks + ".old";
                            File.Move(destFile, oldFile);
                        }
                    }

                    File.WriteAllBytes(destFile, content);
                    actualTargetDir = currentDir;
                    return destFile;
                }
                catch (Exception ex)
                {
                    Log(string.Format("写入目录 {0} 遇到异常 ({1})，正在尝试自愈...", currentDir, ex.Message));
                    // 权限受限或当前路径无法写入时，平滑降级至用户 LocalAppData
                    currentDir = fallbackDir;
                    System.Threading.Thread.Sleep(500);
                }
            }

            // 终极保底：写入 LocalAppData
            if (!Directory.Exists(fallbackDir)) Directory.CreateDirectory(fallbackDir);
            string finalDest = Path.Combine(fallbackDir, fileName);
            File.WriteAllBytes(finalDest, content);
            actualTargetDir = fallbackDir;
            return finalDest;
        }

        static bool IsAdministrator()
        {
            try
            {
                var identity = WindowsIdentity.GetCurrent();
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch
            {
                return false;
            }
        }

        static void Log(string msg)
        {
            string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] {1}\r\n", DateTime.Now, msg);
            try
            {
                string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                string logDir = Path.Combine(programData, "HIOps");
                if (!Directory.Exists(logDir)) Directory.CreateDirectory(logDir);
                File.AppendAllText(Path.Combine(logDir, "install.log"), line);
            }
            catch { }

            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "hiops_install.log"), line);
            }
            catch { }
        }
    }
}
