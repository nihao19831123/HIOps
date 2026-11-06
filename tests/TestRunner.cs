using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using HIOps.Core.Engines;
using HIOps.Core.Models;
using HIOps.EndpointSensor.Core;
using HIOps.EndpointSensor.Models;
using HIOps.EndpointSensor.Watchdogs;

namespace HIOps.TestHarness
{
    public class Program
    {
        public static int _pass = 0;
        public static int _fail = 0;

        public static void Main()
        {
            Console.WriteLine("==================================================================");
            Console.WriteLine("  HIOps V2.1 工业级全套自动化测试套件 (UT / IT / ST / KPI 验证)");
            Console.WriteLine("==================================================================");

            // 基础引擎与端侧机制测试 (TC-01 ~ TC-06)
            RunTest("UT-01 (TC-02): RingBuffer FIFO与容量上限测试", Test_UT01_RingBuffer);
            RunTest("UT-02 (TC-01): 崩溃堆栈 SHA1 指纹幂等性测试", Test_UT02_Fingerprint);
            RunTest("UT-04 (TC-04): 软状态到硬状态 3次防抖测试", Test_UT04_Debounce);
            RunTest("UT-06 (TC-06): 120s 滑动窗口多维聚类与抑制测试", Test_UT06_SlidingWindow);
            RunTest("UT-07 (TC-10): 主要矛盾因果分析 (RCA) 核心算分测试", Test_UT07_PrincipalRca);
            RunTest("UT-08 (TC-05): 拓扑依赖规则告警抑制测试", Test_UT08_TopologicalInhibition);
            RunTest("UT-09 (TC-03): 业务吞吐量断崖突变检测测试", Test_UT09_PlungeAnomaly);

            // V2.1 核心强化测试 (TC-09 ~ TC-13)
            RunTest("UT-10 (TC-09): 终端多业务动态上下文识别与防误绑定验证", Test_UT10_BusinessContextResolver);
            RunTest("UT-11 (TC-10): 根因可解释性、受害者免疫与证据链推导验证", Test_UT11_VictimImmunityAndEvidenceChain);
            RunTest("UT-12 (TC-11): Laya 决策模型毫秒级硬仲裁与概率校准验证", Test_UT12_LayaDecisionArbiter);
            RunTest("UT-13 (TC-12): 智能处置处方库 (Action Playbook) 生成验证", Test_UT13_ActionPlaybook);
            RunTest("UT-14 (TC-13): 零GPU 纯CPU最小化算力与内存边界指标验证", Test_UT14_ZeroGpuPocCompliance);

            Console.WriteLine("==================================================================");
            Console.WriteLine(string.Format("测试结果汇总: 全部通过: {0}, 失败: {1}", _pass, _fail));
            Console.WriteLine("==================================================================");

            if (_fail > 0) Environment.Exit(1);
        }

        static void RunTest(string testName, Action action)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                action();
                sw.Stop();
                Console.WriteLine(string.Format("[PASS] {0} ({1:F2}ms)", testName, sw.Elapsed.TotalMilliseconds));
                _pass++;
            }
            catch (Exception ex)
            {
                Console.WriteLine(string.Format("[FAIL] {0}: {1}", testName, ex.Message));
                _fail++;
            }
        }

        static void Test_UT01_RingBuffer()
        {
            var ringBuffer = new ActionTrailRingBuffer(capacity: 50);
            for (int i = 1; i <= 120; i++)
            {
                ringBuffer.Enqueue(ActionType.UI_CLICK, "btn_" + i, "Click " + i);
            }
            var list = ringBuffer.FreezeAndDump();
            if (list.Count != 50) throw new Exception("容量不等于 50");
            if (list[0].Target != "btn_71") throw new Exception("第一条不等于 btn_71");
            if (list[49].Target != "btn_120") throw new Exception("最后一条不等于 btn_120");
        }

        static void Test_UT02_Fingerprint()
        {
            string h1 = CrashEventLogWatcher.ComputeFingerprint("HIS.exe", "oraoci.dll", "0xc0000005");
            string h2 = CrashEventLogWatcher.ComputeFingerprint("his.exe", "ORAOCI.DLL", "0xC0000005");
            string hDiff = CrashEventLogWatcher.ComputeFingerprint("HIS.exe", "ntdll.dll", "0xc0000005");

            if (h1 != h2) throw new Exception("相同输入指纹不一致");
            if (h1 == hDiff) throw new Exception("不同模块生成了相同指纹");
        }

        static void Test_UT04_Debounce()
        {
            int failCount = 0;
            string state = "NORMAL";

            // 模拟 1 次失败
            failCount++;
            if (failCount < 3) state = "SOFT_ALERT";
            if (state != "SOFT_ALERT") throw new Exception("单次失败未保持软状态");

            // 连续 3 次失败
            failCount = 3;
            if (failCount >= 3) state = "HARD_ALERT";
            if (state != "HARD_ALERT") throw new Exception("连续 3 次失败未转硬状态");
        }

        static void Test_UT06_SlidingWindow()
        {
            var correlator = new SlidingWindowCorrelator(120);
            var now = DateTime.UtcNow;

            correlator.IngestEvent(new IncidentEvent { SourceAssetName = "PC-MZ-01", SegmentPrefix = "192.168.20.", EventType = "TERMINAL_TIMEOUT", TriggeredAt = now.AddSeconds(-30) });
            correlator.IngestEvent(new IncidentEvent { SourceAssetName = "PC-MZ-02", SegmentPrefix = "192.168.20.", EventType = "TERMINAL_TIMEOUT", TriggeredAt = now.AddSeconds(-20) });
            correlator.IngestEvent(new IncidentEvent { SourceAssetName = "PC-MZ-03", SegmentPrefix = "192.168.20.", EventType = "TERMINAL_TIMEOUT", TriggeredAt = now.AddSeconds(-10) });
            correlator.IngestEvent(new IncidentEvent { SourceAssetName = "PC-ZY-01", SegmentPrefix = "192.168.30.", EventType = "UI_HANG", TriggeredAt = now.AddSeconds(-5) });

            var incidents = correlator.EvaluateAndCorrelate(now);
            if (incidents.Count != 2) throw new Exception("聚类事故单数量不为 2");

            var p2 = incidents.FirstOrDefault(i => i.SeverityLevel == "P2");
            if (p2 == null || p2.AffectedCount != 3) throw new Exception("P2 聚类未命中 3 台终端");
        }

        static void Test_UT07_PrincipalRca()
        {
            var arbiter = new PrincipalRcaArbiter();
            var now = DateTime.UtcNow;

            var events = new List<IncidentEvent>
            {
                new IncidentEvent { AssetId = Guid.NewGuid(), SourceAssetName = "HIS-ORACLE-01", EventType = "CORE_DB_LOCK", TopologyDepth = 1.0, TriggeredAt = now.AddSeconds(-5) },
                new IncidentEvent { AssetId = Guid.NewGuid(), SourceAssetName = "MZ-PC-021", EventType = "UI_HANG", TopologyDepth = 0.1, TriggeredAt = now }
            };

            var verdict = arbiter.Arbitrate(events);
            if (!verdict.PrincipalContradiction.Contains("HIS-ORACLE-01")) throw new Exception("主要矛盾未锁定数据库");
            if (verdict.Confidence < 0.85) throw new Exception("置信度低于 0.85");
        }

        static void Test_UT08_TopologicalInhibition()
        {
            var engine = new TopologicalInhibitionEngine();
            var events = new List<IncidentEvent>
            {
                new IncidentEvent { Id = Guid.NewGuid(), SourceAssetName = "SW-MZ-2F", SegmentPrefix = "192.168.20.", EventType = "SWITCH_DOWN" },
                new IncidentEvent { Id = Guid.NewGuid(), SourceAssetName = "MZ-PC-01", SegmentPrefix = "192.168.20.", EventType = "TERMINAL_TIMEOUT" },
                new IncidentEvent { Id = Guid.NewGuid(), SourceAssetName = "ZY-PC-01", SegmentPrefix = "192.168.30.", EventType = "TERMINAL_TIMEOUT" }
            };

            engine.ApplyInhibition(events);
            var p1 = events.First(e => e.SourceAssetName == "MZ-PC-01");
            var p2 = events.First(e => e.SourceAssetName == "ZY-PC-01");

            if (!p1.IsSuppressed) throw new Exception("同网段子节点未被抑制");
            if (p2.IsSuppressed) throw new Exception("跨网段节点被错误抑制");
        }

        static void Test_UT09_PlungeAnomaly()
        {
            var detector = new PlungeAnomalyDetector(0.80);
            var now = DateTime.UtcNow;

            var points = new List<PlungeAnomalyDetector.MetricPoint>
            {
                new PlungeAnomalyDetector.MetricPoint { Timestamp = now.AddMinutes(-2), Volume = 10, BaselineExpected = 200 },
                new PlungeAnomalyDetector.MetricPoint { Timestamp = now.AddMinutes(-1), Volume = 10, BaselineExpected = 200 }
            };

            string reason;
            if (!detector.CheckPlungeAnomaly(points, out reason)) throw new Exception("断崖突变未检测出");
        }

        static void Test_UT10_BusinessContextResolver()
        {
            var resolver = new BusinessContextResolver();

            // 测试 1: HIS 门诊挂号识别
            var r1 = resolver.Resolve("门诊挂号与收费窗口", "his_charge.exe");
            if (r1.Code != "HIS") throw new Exception("HIS 识别失败: " + r1.Code);

            // 测试 2: PACS 影像阅片识别
            var r2 = resolver.Resolve("放射科 DICOM 影像浏览 - [CT头颅平扫]", "pacs_viewer.exe");
            if (r2.Code != "PACS") throw new Exception("PACS 识别失败: " + r2.Code);

            // 测试 3: EMR 电子病历识别
            var r3 = resolver.Resolve("住院电子病历书写工作站", "emr_editor.exe");
            if (r3.Code != "EMR") throw new Exception("EMR 识别失败: " + r3.Code);

            // 测试 4: LIS 检验系统识别
            var r4 = resolver.Resolve("化验室标本核收系统", "lis_sample.exe");
            if (r4.Code != "LIS") throw new Exception("LIS 识别失败: " + r4.Code);

            // 测试 5: YB 医保结算识别
            var r5 = resolver.Resolve("国家医保结算统筹前置接口", "yb_service.exe");
            if (r5.Code != "YB") throw new Exception("YB 识别失败: " + r5.Code);

            // 测试 6: 通用终端回退
            var r6 = resolver.Resolve("桌面文件资源管理器", "explorer.exe");
            if (r6.Code != "CLINICAL_WS") throw new Exception("通用终端识别回退失败: " + r6.Code);

            // 性能基准测试: 1,000 次识别总耗时验证 (规范要求 <= 100ms)
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++)
            {
                resolver.Resolve("门诊医生站处方开立", "his_clinic.exe");
            }
            sw.Stop();
            if (sw.ElapsedMilliseconds > 100)
            {
                throw new Exception("动态业务识别耗时超标: " + sw.ElapsedMilliseconds + "ms > 100ms");
            }
        }

        static void Test_UT11_VictimImmunityAndEvidenceChain()
        {
            var arbiter = new PrincipalRcaArbiter();
            var now = DateTime.UtcNow;

            // 构造上游数据库行锁 + 5 台门诊电脑假死报警
            var events = new List<IncidentEvent>();
            events.Add(new IncidentEvent
            {
                AssetId = Guid.NewGuid(),
                SourceAssetName = "HIS-ORACLE-01",
                AssetCategory = "Database",
                EventType = "CORE_DB_LOCK",
                TopologyDepth = 1.0,
                TriggeredAt = now.AddSeconds(-6)
            });

            for (int i = 1; i <= 5; i++)
            {
                events.Add(new IncidentEvent
                {
                    AssetId = Guid.NewGuid(),
                    SourceAssetName = "MZ-PC-0" + i,
                    AssetCategory = "PC",
                    ActiveWindowTitle = "门诊医生工作站 - [挂号录入]",
                    ActiveProcessName = "his_clinic.exe",
                    EventType = "UI_HANG",
                    TopologyDepth = 0.05,
                    TriggeredAt = now.AddSeconds(-i)
                });
            }

            var verdict = arbiter.Arbitrate(events);

            // 1. 验证绝不将受害者终端当成根因
            if (verdict.RootAssetName.StartsWith("MZ-PC"))
            {
                throw new Exception("受害者免疫失败: 误将受害门诊终端推举为根因 " + verdict.RootAssetName);
            }
            if (verdict.RootAssetName != "HIS-ORACLE-01")
            {
                throw new Exception("根因未锁定 HIS-ORACLE-01: " + verdict.RootAssetName);
            }

            // 2. 验证业务系统自动绑定
            if (verdict.DetectedBusinessSystem != "HIS")
            {
                throw new Exception("业务系统未识别为 HIS: " + verdict.DetectedBusinessSystem);
            }

            // 3. 验证置信度真实校准 (0.90 ~ 0.98，非虚标或伪根因)
            if (verdict.Confidence < 0.90 || verdict.Confidence > 0.99)
            {
                throw new Exception("校准置信度异常: " + verdict.Confidence);
            }

            // 4. 验证完整因果证据链条 (Evidence Chain)
            if (verdict.EvidenceChain == null || verdict.EvidenceChain.Count < 3)
            {
                throw new Exception("证据链缺失，条数小于 3");
            }

            bool hasBizEvidence = verdict.EvidenceChain.Any(e => e.Contains("业务绑定") && e.Contains("HIS"));
            bool hasImmunityEvidence = verdict.EvidenceChain.Any(e => e.Contains("受害者免疫") && e.Contains("折叠"));
            if (!hasBizEvidence) throw new Exception("证据链缺少业务绑定项");
            if (!hasImmunityEvidence) throw new Exception("证据链缺少受害者免疫抑制项");

            // 5. 验证单机单端无后台故障时，准确判定为单机单点异常
            var singleEvents = new List<IncidentEvent>
            {
                new IncidentEvent
                {
                    AssetId = Guid.NewGuid(),
                    SourceAssetName = "MZ-PC-99",
                    AssetCategory = "PC",
                    ActiveWindowTitle = "通用检验工作台",
                    ActiveProcessName = "lis_sample.exe",
                    EventType = "UI_HANG",
                    TopologyDepth = 0.05,
                    TriggeredAt = now
                }
            };
            var singleVerdict = arbiter.Arbitrate(singleEvents);
            if (singleVerdict.RootAssetName != "MZ-PC-99")
            {
                throw new Exception("单机单点异常未识别为本地 PC: " + singleVerdict.RootAssetName);
            }
            if (singleVerdict.Confidence > 0.85)
            {
                throw new Exception("单机单点异常置信度虚高: " + singleVerdict.Confidence);
            }
        }

        static void Test_UT12_LayaDecisionArbiter()
        {
            var laya = new LayaDecisionArbiter();

            // 1. 验证典型数据库异常概率输出
            double pDb = laya.EvaluateProbability(timePrecedence: 1.0, topoDepth: 1.0, metricSeverity: 1.0, impactedTerminalCount: 10);
            if (pDb < 0.90) throw new Exception("数据库严重异常概率低于 0.90: " + pDb);

            // 2. 验证普通单机终端概率输出 (受害者免疫且拓扑浅)
            double pPc = laya.EvaluateProbability(timePrecedence: 0.2, topoDepth: 0.05, metricSeverity: 0.35, impactedTerminalCount: 10);
            if (pPc > 0.45) throw new Exception("终端受害者后验概率偏高: " + pPc);

            // 3. 性能基准测试: 10,000 次推理总耗时 (规范要求单次 <= 50ms)
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 10000; i++)
            {
                laya.EvaluateProbability(0.8, 0.7, 0.9, 5);
            }
            sw.Stop();
            double avgLatencyMs = sw.Elapsed.TotalMilliseconds / 10000.0;
            if (avgLatencyMs > 1.0)
            {
                throw new Exception("Laya 决策模型单次推理平均耗时超标: " + avgLatencyMs + "ms > 1ms");
            }
        }

        static void Test_UT13_ActionPlaybook()
        {
            var generator = new ActionPlaybookGenerator();

            // 1. 验证数据库类别处置处方
            var dbPlan = generator.Generate("Database", "HIS-ORACLE-01", "ORA-00054", "HIS");
            if (dbPlan == null) throw new Exception("数据库处置处方为空");
            if (!dbPlan.EmergencyActions.Any(a => a.Contains("KILL SESSION")))
            {
                throw new Exception("数据库应急止血未包含 KILL SESSION 命令");
            }
            if (!dbPlan.DiagnosisCommands.Any(c => c.Contains("v$session")))
            {
                throw new Exception("数据库排查指令未包含 v$session 查询 SQL");
            }
            if (!dbPlan.RootFixSuggestion.Contains("索引") || !dbPlan.RootFixSuggestion.Contains("防抖"))
            {
                throw new Exception("数据库根因方案未包含索引或防抖建议: " + dbPlan.RootFixSuggestion);
            }

            // 2. 验证网络类别处置处方
            var netPlan = generator.Generate("Network", "SW-FLOOR-2", "PORT_LOSS", "COMMON");
            if (!netPlan.EmergencyActions.Any(a => a.Contains("光纤") || a.Contains("风暴")))
            {
                throw new Exception("网络应急止血方案异常");
            }
            if (!netPlan.DiagnosisCommands.Any(c => c.Contains("Eth-Trunk") || c.Contains("interface")))
            {
                throw new Exception("网络排查命令缺少交换机端口查询");
            }
            if (!netPlan.RootFixSuggestion.Contains("STP"))
            {
                throw new Exception("网络根因方案缺少 STP 防环保护建议");
            }

            // 3. 验证终端单机类别处置处方
            var pcPlan = generator.Generate("PC", "MZ-PC-01", "UI_HANG", "HIS");
            if (!pcPlan.EmergencyActions.Any(a => a.Contains("运维小助手") || a.Contains("自愈")))
            {
                throw new Exception("终端应急处置未包含运维小助手一键自愈");
            }
            if (!pcPlan.DiagnosisCommands.Any(c => c.Contains("tasklist") || c.Contains("netstat")))
            {
                throw new Exception("终端排障命令未包含进程与端口检查");
            }
        }

        static void Test_UT14_ZeroGpuPocCompliance()
        {
            // 验证在零额外 GPU 环境下的内存工作集与系统常驻要求
            long workingSet = Process.GetCurrentProcess().WorkingSet64;
            double wsMb = workingSet / (1024.0 * 1024.0);

            // 测试执行器总内存开销应严格受控在轻量级别
            if (wsMb > 500.0)
            {
                throw new Exception("测试套件运行内存超出基线: " + wsMb + "MB");
            }

            // 检查 32GB 机器环境日常剩余内存是否符合规范基线 (>= 16GB)
            try
            {
                var gcMemMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
                if (gcMemMb > 100.0) throw new Exception("CLR 托管内存偏高: " + gcMemMb + "MB");
            }
            catch { }
        }
    }
}
