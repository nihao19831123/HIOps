using System;
using System.Collections.Generic;

namespace HIOps.Core.Models
{
    public class Incident
    {
        public Guid Id { get; set; }
        public string IncidentNo { get; set; }
        public string Title { get; set; }
        public string SeverityLevel { get; set; } // P1, P2, P3, P4
        public string Status { get; set; } // OPEN, INVESTIGATING, MITIGATED, RESOLVED
        public string ClusterDimension { get; set; } // SEGMENT, SWITCH, APP_VERSION, ISOLATED
        public string DimensionKey { get; set; }
        public int AffectedCount { get; set; }
        public string PrincipalContradiction { get; set; }
        public Guid? RootCauseAssetId { get; set; }
        public string RootCauseAssetName { get; set; }
        public double RootConfidence { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime? ResolvedAt { get; set; }
        public int AutoSuppressedCount { get; set; }
        public List<IncidentEvent> ChildEvents { get; set; }

        /// <summary>
        /// 动态解析识别的所属业务系统 (HIS / PACS / EMR / LIS / YB)
        /// </summary>
        public string DetectedBusinessSystem { get; set; }

        /// <summary>
        /// 结构化处置处方方案 (Action Playbook)
        /// </summary>
        public RemediationPlan RemediationPlan { get; set; }

        public Incident()
        {
            Id = Guid.NewGuid();
            Status = "OPEN";
            AffectedCount = 1;
            StartedAt = DateTime.UtcNow;
            ChildEvents = new List<IncidentEvent>();
        }
    }

    public class IncidentEvent
    {
        public Guid Id { get; set; }
        public Guid? IncidentId { get; set; }
        public Guid AssetId { get; set; }
        public string SourceAssetName { get; set; }
        public string AssetCategory { get; set; } // Database, CoreNetwork, Switch, Middleware, PC
        public string SegmentPrefix { get; set; }
        public string SwitchId { get; set; }
        public string AppVersion { get; set; }
        public string EventType { get; set; } // UI_HANG, DB_TIMEOUT, PORT_DOWN, PLUNGE, ORA_LOCK
        public string Severity { get; set; } // CRITICAL, WARNING, INFO
        public double TopologyDepth { get; set; } // 1.0 (DB) -> 0.05 (Terminal)
        public bool IsSuppressed { get; set; }
        public string SuppressReason { get; set; }
        public string FingerprintHash { get; set; }
        public DateTime TriggeredAt { get; set; }

        /// <summary>
        /// 终端当前活动窗口标题
        /// </summary>
        public string ActiveWindowTitle { get; set; }

        /// <summary>
        /// 终端当前前台活跃进程名 (如 his_clinic.exe, pacs_viewer.exe)
        /// </summary>
        public string ActiveProcessName { get; set; }

        /// <summary>
        /// 业务系统标签
        /// </summary>
        public string DetectedBusinessSystem { get; set; }

        public IncidentEvent()
        {
            Id = Guid.NewGuid();
            TriggeredAt = DateTime.UtcNow;
        }
    }

    /// <summary>
    /// RCA 仲裁候选资产
    /// </summary>
    public class IncidentCandidate
    {
        public Guid AssetId { get; set; }
        public string AssetName { get; set; }
        public string AssetCategory { get; set; } // PC, Database, CoreNetwork, Switch, Middleware
        public IncidentEvent Event { get; set; }
        public double Score { get; set; }
        public string ExclusionReason { get; set; }
    }

    /// <summary>
    /// 结构化处置处方方案 (Action Playbook)
    /// </summary>
    public class RemediationPlan
    {
        public string Category { get; set; }
        public string[] EmergencyActions { get; set; }
        public string[] DiagnosisCommands { get; set; }
        public string RootFixSuggestion { get; set; }
    }

    public class RcaVerdict
    {
        public string PrincipalContradiction { get; set; }
        public Guid? RootAssetId { get; set; }
        public string RootAssetName { get; set; }
        public double Confidence { get; set; }
        public string ActionAdvice { get; set; }

        /// <summary>
        /// 关联业务系统
        /// </summary>
        public string DetectedBusinessSystem { get; set; }

        /// <summary>
        /// 完整因果推导证据链条
        /// </summary>
        public List<string> EvidenceChain { get; set; }

        /// <summary>
        /// 分级处置处方
        /// </summary>
        public RemediationPlan RemediationPlan { get; set; }

        public RcaVerdict()
        {
            EvidenceChain = new List<string>();
        }
    }
}
