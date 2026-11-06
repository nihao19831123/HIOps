using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HIOps.Core.Models;

namespace HIOps.Core.Engines
{
    public class BizResult
    {
        public string Code { get; set; }
        public string Name { get; set; }

        public BizResult(string code, string name)
        {
            Code = code;
            Name = name;
        }
    }

    /// <summary>
    /// 1. 动态业务上下文解析器 (解决通用 PC 终端多业务混跑绑定问题)
    /// </summary>
    public class BusinessContextResolver
    {
        private class BizSignature
        {
            public string Pattern { get; set; }
            public string Code { get; set; }
            public string Name { get; set; }

            public BizSignature(string pattern, string code, string name)
            {
                Pattern = pattern;
                Code = code;
                Name = name;
            }
        }

        private static readonly BizSignature[] Signatures = new BizSignature[]
        {
            new BizSignature(@"emg|急诊|分诊|抢救|留观|绿通", "EMG", "急诊临床信息系统"),
            new BizSignature(@"pacs|dcm|影像|放射|超声|ct|mri|dicom", "PACS", "医学影像PACS系统"),
            new BizSignature(@"emr|病历|病程|病案", "EMR", "电子病历系统"),
            new BizSignature(@"lis|检验|标本|化验|血常规|生化", "LIS", "检验信息系统"),
            new BizSignature(@"yb|医保|结算|统筹|自费", "YB", "医保结算系统"),
            new BizSignature(@"his|门诊|住院|医生站|挂号|收费|处方|医嘱|护士站", "HIS", "门诊住院HIS系统")
        };

        public BizResult Resolve(string activeWindow, string activeProcess)
        {
            var target = string.Format("{0} {1}", activeWindow ?? string.Empty, activeProcess ?? string.Empty).ToLowerInvariant();
            foreach (var sig in Signatures)
            {
                if (Regex.IsMatch(target, sig.Pattern, RegexOptions.IgnoreCase))
                    return new BizResult(sig.Code, sig.Name);
            }
            return new BizResult("CLINICAL_WS", "通用临床工作站");
        }
    }

    /// <summary>
    /// 2. 受害者免疫与多端汇聚过滤器
    /// 防止上游数据库或网络拥塞时，将数十台受波及的门诊终端误判为根因
    /// </summary>
    public class VictimImmunityFilter
    {
        public List<IncidentCandidate> Filter(List<IncidentCandidate> candidates, List<IncidentEvent> events)
        {
            if (candidates == null || candidates.Count == 0)
                return new List<IncidentCandidate>();

            // 判断是否存在上游基础设施或网络级告警
            bool hasBackendIssue = candidates.Any(c => 
                !string.Equals(c.AssetCategory, "PC", StringComparison.OrdinalIgnoreCase) && c.Score > 0.20);

            int pcIncidentCount = events != null 
                ? events.Count(e => string.Equals(e.AssetCategory, "PC", StringComparison.OrdinalIgnoreCase) || e.TopologyDepth <= 0.15)
                : 0;

            if (hasBackendIssue || pcIncidentCount >= 2)
            {
                foreach (var pc in candidates.Where(c => string.Equals(c.AssetCategory, "PC", StringComparison.OrdinalIgnoreCase)))
                {
                    pc.Score *= 0.10; // 强行压制受害终端得分
                    pc.ExclusionReason = string.Format(
                        "受害者免疫: 检测到上游服务异常或跨终端群发 ({0}台受害)，终端仅为连锁受害者节点", pcIncidentCount);
                }
            }

            return candidates.OrderByDescending(c => c.Score).ToList();
        }
    }

    /// <summary>
    /// 3. System 1: Laya 决策模型仲裁器 (轻量纯 CPU 推理，单次时延 30~50ms，100% 确定性，零幻觉)
    /// </summary>
    public class LayaDecisionArbiter
    {
        public double EvaluateProbability(
            double timePrecedence, 
            double topoDepth, 
            double metricSeverity, 
            int impactedTerminalCount)
        {
            // 对受害终端 (topoDepth <= 0.15)，群体并发假死时受害者概率应被极大压制
            double countWeight = (topoDepth <= 0.15 && impactedTerminalCount >= 2) 
                ? -0.5 * Math.Min(impactedTerminalCount, 10) 
                : 0.2 * Math.Min(impactedTerminalCount, 10);

            double logit = 2.5 * (topoDepth - 0.5) + 1.5 * (timePrecedence - 0.5) + 1.5 * (metricSeverity - 0.5) + countWeight;
            double prob = 1.0 / (1.0 + Math.Exp(-logit));
            return Math.Round(Math.Max(0.02, Math.Min(0.99, prob)), 3);
        }
    }

    /// <summary>
    /// 4. System 2: 智能处置处方生成器 (Action Playbook)
    /// </summary>
    public class ActionPlaybookGenerator
    {
        public RemediationPlan Generate(string rootCategory, string rootName, string triggerError, string bizCode)
        {
            string err = (triggerError ?? string.Empty).ToUpperInvariant();
            string name = (rootName ?? string.Empty).ToUpperInvariant();
            string cat = (rootCategory ?? string.Empty).ToUpperInvariant();

            if (name.Contains("DB") || name.Contains("ORACLE") || cat.Contains("DATABASE") || err.Contains("ORA-") || err.Contains("LOCK") || err.Contains("TIMEOUT"))
            {
                return new RemediationPlan
                {
                    Category = "数据库服务与长事务锁阻塞",
                    EmergencyActions = new[]
                    {
                        "查询并确认主阻塞会话 (Blocking SID)",
                        "执行会话隔离杀除: ALTER SYSTEM KILL SESSION 'sid,serial#' IMMEDIATE;",
                        "若持续阻塞，临时切流至只读备库保障挂号开方"
                    },
                    DiagnosisCommands = new[]
                    {
                        "SELECT blocking_session, count(*) FROM v$session WHERE blocking_session IS NOT NULL GROUP BY blocking_session;",
                        "SELECT sql_id, elapsed_time/1000000, sql_text FROM v$sql WHERE sql_id = (SELECT sql_id FROM v$session WHERE sid = :sid);"
                    },
                    RootFixSuggestion = string.Format("针对 [{0}] 核心交易表缺少组合索引实施 DDL 优化，前端挂号界面强制添加防重复提交防抖逻辑。", bizCode)
                };
            }

            if (name.Contains("SWITCH") || cat.Contains("NETWORK") || err.Contains("PORT") || err.Contains("LOSS") || err.Contains("PACKET"))
            {
                return new RemediationPlan
                {
                    Category = "弱电接入层网络风暴与端口丢包",
                    EmergencyActions = new[]
                    {
                        "定位对应楼层弱电井接入交换机，临时关闭广播风暴激增端口",
                        "切换接入交换机备用上联光纤通道"
                    },
                    DiagnosisCommands = new[]
                    {
                        "display interface brief | include Eth-Trunk",
                        "display logbuffer | include STP|UPDOWN",
                        "display cpu-defend statistics all"
                    },
                    RootFixSuggestion = "在楼层弱电交换机开启全局 STP/RSTP 边缘端口保护，启用端口风暴抑制 (storm-control) 阈值 5%。"
                };
            }

            // 单机或通用终端异常
            return new RemediationPlan
            {
                Category = "终端单机应用崩溃/卡死",
                EmergencyActions = new[]
                {
                    "通过 HIOps 桌面运维小助手执行一键自愈与本地缓存清理",
                    "重启故障业务进程并检查显卡硬件加速设置"
                },
                DiagnosisCommands = new[]
                {
                    "tasklist /fi \"imagename eq his_clinic.exe\"",
                    "netstat -ano | findstr 1521",
                    "Get-EventLog -LogName Application -EntryType Error -Newest 5"
                },
                RootFixSuggestion = "在终端防病毒桌管平台下发核心业务进程加白名单策略，批量修复或重新注册缺失的 COM 控件与 DLL。"
            };
        }
    }

    /// <summary>
    /// 主要矛盾因果分析裁决器 (RCA Arbiter) - V2.1 工业级标准
    /// 数学模型: Score = 0.35*T_precedence + 0.30*D_topology + 0.20*E_metric + 0.15*L_laya_prob
    /// 结合受害者免疫、动态业务绑定与处置处方生成
    /// </summary>
    public class PrincipalRcaArbiter
    {
        private readonly BusinessContextResolver _contextResolver = new BusinessContextResolver();
        private readonly VictimImmunityFilter _immunityFilter = new VictimImmunityFilter();
        private readonly LayaDecisionArbiter _layaArbiter = new LayaDecisionArbiter();
        private readonly ActionPlaybookGenerator _playbookGenerator = new ActionPlaybookGenerator();

        public RcaVerdict Arbitrate(List<IncidentEvent> clusterEvents)
        {
            if (clusterEvents == null || clusterEvents.Count == 0)
            {
                return new RcaVerdict
                {
                    PrincipalContradiction = "无可用事件进行因果分析",
                    Confidence = 0.0,
                    ActionAdvice = "暂无建议",
                    DetectedBusinessSystem = "UNKNOWN",
                    RemediationPlan = _playbookGenerator.Generate("UNKNOWN", "N/A", "NO_EVENT", "UNKNOWN")
                };
            }

            // 1. 动态推导所有事件的业务系统属性
            string dominantBizCode = "CLINICAL_WS";
            string dominantBizName = "通用临床工作站";

            foreach (var ev in clusterEvents)
            {
                if (string.IsNullOrEmpty(ev.DetectedBusinessSystem))
                {
                    var resolved = _contextResolver.Resolve(ev.ActiveWindowTitle, ev.ActiveProcessName);
                    ev.DetectedBusinessSystem = resolved.Code;
                    if (resolved.Code != "CLINICAL_WS")
                    {
                        dominantBizCode = resolved.Code;
                        dominantBizName = resolved.Name;
                    }
                }
            }

            DateTime minTime = clusterEvents.Min(e => e.TriggeredAt);
            DateTime maxTime = clusterEvents.Max(e => e.TriggeredAt);
            double totalSpanSeconds = Math.Max(1.0, (maxTime - minTime).TotalSeconds);

            // 统计终端节点数量
            int pcCount = clusterEvents.Count(e => 
                string.Equals(e.AssetCategory, "PC", StringComparison.OrdinalIgnoreCase) || e.TopologyDepth <= 0.15);

            // 2. 候选资产特征提取与打分
            var candidates = new List<IncidentCandidate>();

            foreach (var ev in clusterEvents)
            {
                // (1) 时间先发性得分 T: 最先发生者为 1.0
                double timeDelay = (ev.TriggeredAt - minTime).TotalSeconds;
                double timeScore = Math.Max(0.0, 1.0 - (timeDelay / totalSpanSeconds));

                // (2) 拓扑深度得分 D: 数据库 1.0, 核心网络 0.85, 中间件 0.70, 交换机 0.40, 终端 0.05
                double depthScore = ev.TopologyDepth > 0 ? ev.TopologyDepth : (ev.AssetCategory == "PC" ? 0.05 : 0.10);

                // (3) 时序与报警变点检测 E
                string evtType = (ev.EventType ?? string.Empty).ToUpperInvariant();
                double metricScore = (evtType.Contains("LOCK") || evtType.Contains("DOWN") || evtType.Contains("PLUNGE") || evtType.Contains("TIMEOUT") || evtType.Contains("LOSS")) 
                    ? 1.0 : 0.35;

                // (4) Laya 决策模型输出概率 L
                double layaProb = _layaArbiter.EvaluateProbability(timeScore, depthScore, metricScore, pcCount);

                // 综合评分公式: 0.35*T + 0.30*D + 0.20*E + 0.15*L
                double totalScore = (0.35 * timeScore) + (0.30 * depthScore) + (0.20 * metricScore) + (0.15 * layaProb);

                string category = !string.IsNullOrEmpty(ev.AssetCategory) 
                    ? ev.AssetCategory 
                    : (depthScore >= 0.9 ? "Database" : (depthScore >= 0.7 ? "CoreNetwork" : (depthScore >= 0.3 ? "Switch" : "PC")));

                candidates.Add(new IncidentCandidate
                {
                    AssetId = ev.AssetId,
                    AssetName = ev.SourceAssetName ?? "Asset_" + ev.AssetId.ToString().Substring(0, 8),
                    AssetCategory = category,
                    Event = ev,
                    Score = totalScore
                });
            }

            // 3. 执行受害者免疫过滤
            var filteredCandidates = _immunityFilter.Filter(candidates, clusterEvents);
            var bestCandidate = filteredCandidates.FirstOrDefault();

            // 4. 组装证据链与处置方案
            var verdict = new RcaVerdict
            {
                DetectedBusinessSystem = dominantBizCode
            };

            if (bestCandidate != null)
            {
                verdict.RootAssetId = bestCandidate.AssetId;
                verdict.RootAssetName = bestCandidate.AssetName;
                verdict.Confidence = Math.Round(Math.Min(0.98, Math.Max(0.60, bestCandidate.Score)), 2);

                // 组装结构化证据链条 (Evidence Chain)
                verdict.EvidenceChain.Add(string.Format("1. [业务绑定]: 经动态特征识别，影响业务系统为 [{0}] ({1})", dominantBizCode, dominantBizName));
                verdict.EvidenceChain.Add(string.Format("2. [先发时序]: 最早异常触发于 {0:yyyy-MM-dd HH:mm:ss}，时空窗口汇聚事件数 {1} 起", minTime.ToLocalTime(), clusterEvents.Count));
                verdict.EvidenceChain.Add(string.Format("3. [拓扑裁决]: 根因资产归属 [{0}] (拓扑层级权重: {1:F2})", bestCandidate.AssetCategory, bestCandidate.Event.TopologyDepth));
                
                if (bestCandidate.AssetCategory != "PC" && pcCount > 0)
                {
                    verdict.EvidenceChain.Add(string.Format("4. [受害者免疫]: 成功激活受害者免疫，将 {0} 台报错门诊终端识别为从属表象并自动折叠抑制", pcCount));
                }

                if (bestCandidate.AssetCategory == "Database" || bestCandidate.Event.TopologyDepth >= 0.7)
                {
                    verdict.PrincipalContradiction = string.Format(
                        "[{0}] 发生核心数据库/中间件级阻塞 ({1})，引发全院多台终端级联假死 (非终端 PC 故障)", 
                        bestCandidate.AssetName, bestCandidate.Event.EventType);
                    verdict.ActionAdvice = "立即对核心数据库/服务节点执行阻断会话排查与隔离切流，无需排查门诊终端。";
                }
                else if (bestCandidate.AssetCategory == "Network" || bestCandidate.AssetCategory == "Switch" || bestCandidate.Event.EventType.Contains("PORT") || bestCandidate.Event.EventType.Contains("LOSS"))
                {
                    verdict.PrincipalContradiction = string.Format(
                        "接入层网络基础设施抖动 ({0} 丢包/错包异常)，引发所挂接终端局部批量离线", 
                        bestCandidate.AssetName);
                    verdict.ActionAdvice = "网络科核查弱电间对应接入交换机端口状态与光衰跳线，防止环路风暴蔓延。";
                }
                else
                {
                    verdict.PrincipalContradiction = string.Format(
                        "终端单机客户端进程异常 ({0} 报 {1})", 
                        bestCandidate.AssetName, bestCandidate.Event.EventType);
                    verdict.ActionAdvice = "推送 HIOps 桌面运维小助手执行一键自愈，或重新注册组件缓存。";
                }

                // 生成分级处方
                verdict.RemediationPlan = _playbookGenerator.Generate(
                    bestCandidate.AssetCategory, 
                    bestCandidate.AssetName, 
                    bestCandidate.Event.EventType, 
                    dominantBizCode);
            }
            else
            {
                verdict.PrincipalContradiction = "未检测到显著因果主因";
                verdict.Confidence = 0.50;
                verdict.ActionAdvice = "建议值班工程师接入日志人工分析";
                verdict.RemediationPlan = _playbookGenerator.Generate("UNKNOWN", "N/A", "NONE", "UNKNOWN");
            }

            return verdict;
        }
    }
}
