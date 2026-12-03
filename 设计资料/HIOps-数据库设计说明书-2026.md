# HIOps 医院智能信息运维平台 — 数据库设计说明书 (DBD V2.5 三甲生产版)

> **文档编号**: HIOps-DBD-2026-V2.5-PROD  
> **适用版本**: PostgreSQL 17.5 + EF Core 8.0 (Npgsql)  
> **编制日期**: 2026-11-30 (三甲医院生产级全面升级版)  
> **设计目标**: 支撑全院 3000+ 临床终端高频微探针、微卡顿与秒级假死心跳、因果时光机大对象（JSONB/脱敏截屏）、分钟级业务黄金指标时序、三级告警抑制、真实Zero-Mock取证与大模型处置闭环审计，保证在持续高并发写入下**千万级数据量毫秒级响应、零死锁、自动归档与淘汰**。

---

## 1. 数据库架构与物理存储设计

### 1.1 数据库选型与物理规划
- **数据库引擎**: PostgreSQL 17.5 (64-bit)
- **字符编码**: UTF-8, Collation: `zh_CN.utf8`
- **命名空间 (Schema)**: 采用模块化单体单库模式，核心业务表统一归属于 `public` 模式（各模块通过表名前缀物理隔离：`cmdb_`, `telemetry_`, `forensics_`, `incident_`, `ops_`, `audit_`）。

### 1.2 高性能表分区策略 (Partitioning Strategy)
3000 台终端每 5 秒上报微探针、每 30 秒上报基础心跳，全院一天产生逾 **4500 万条**时序数据。必须对高频写入表实施**PostgreSQL 原生声明式范围分区 (Declarative Range Partitioning)**：
- **`telemetry_terminal_probes` (端侧网络微探针表)**: 按**天 (Daily)** 进行分区。
- **`telemetry_terminal_heartbeats` (基础心跳表)**: 按**周 (Weekly)** 进行分区。
- **冷热数据生命周期**: 生产库仅保留最近 **7 天**的原始微探针高频分区；系统部署每日定时任务（pg_cron 或后台 HostedService），自动创建未来 3 天的分区，并自动 `DROP TABLE` 过期的历史分区，防止磁盘膨胀。

### 1.3 实体关系图 (ER Diagram)

```mermaid
erDiagram
    cmdb_assets ||--o{ telemetry_terminal_probes : "reports"
    cmdb_assets ||--o{ forensics_snapshots : "captures"
    cmdb_assets ||--o{ incident_events : "triggers"
    cmdb_network_segments ||--o{ cmdb_assets : "contains"
    
    forensics_snapshots ||--|| crash_fingerprints : "matches"
    forensics_snapshots ||--o{ incident_events : "attaches"
    
    incident_incidents ||--o{ incident_events : "clusters"
    incident_incidents ||--o{ ops_self_healing_logs : "executes"
    incident_incidents ||--o{ ops_tickets : "dispatches"
    incident_incidents ||--o{ audit_semantic_adjudications : "audits"

    cmdb_assets {
        uuid id PK
        varchar asset_code UK
        varchar ip_address
        varchar mac_address
        varchar host_name
        uuid segment_id FK
        varchar department_name
        varchar os_version
        varchar client_version
        timestamp created_at
    }

    forensics_snapshots {
        uuid id PK
        varchar fingerprint_hash FK
        uuid asset_id FK
        timestamp occurred_at
        varchar trigger_type
        text ocr_error_text
        jsonb action_trail
        jsonb dependency_timeline
        varchar hmac_signature
        int hit_count
        boolean is_zero_mock
    }

    audit_semantic_adjudications {
        uuid id PK
        uuid incident_id FK
        text raw_telemetry_input
        jsonb structured_json_response
        text[] evidence_citations
        int tokens_generated
        boolean is_accepted
        text engineer_feedback
    }
```

---

## 2. 核心数据表结构定义 (DDL 规范)

### 2.1 资产与拓扑域 (CMDB & Topology)

#### (1) `cmdb_network_segments` (终端网段字典表)
```sql
CREATE TABLE cmdb_network_segments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    segment_prefix VARCHAR(32) NOT NULL UNIQUE,  -- 如 '192.168.20.'
    segment_name VARCHAR(64) NOT NULL,           -- 如 '门诊西区收费与急诊网段'
    gateway_ip VARCHAR(32) NOT NULL,             -- 网关 IP
    switch_ip VARCHAR(32) NOT NULL,              -- 核心接入交换机 IP
    switch_port VARCHAR(32),                     -- 交换机端口
    physical_location VARCHAR(128),              -- 物理位置: 门诊楼2层弱电井
    is_monitored BOOLEAN DEFAULT TRUE,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);
COMMENT ON TABLE cmdb_network_segments IS '医院物理终端网段及交换机拓扑字典表';
```

#### (2) `cmdb_assets` (资产与终端台账表)
```sql
CREATE TABLE cmdb_assets (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    asset_code VARCHAR(64) NOT NULL UNIQUE,     -- 资产指纹/编码 (MAC+UUID计算)
    host_name VARCHAR(128) NOT NULL,            -- 计算机名 (如 MZ-W-021)
    ip_address VARCHAR(32) NOT NULL,
    mac_address VARCHAR(32) NOT NULL,
    segment_id UUID REFERENCES cmdb_network_segments(id),
    department_name VARCHAR(64),                -- 所属物理科室 (如 '门诊收费处')
    location_desc VARCHAR(128),                 -- 具体工位 (如 '门诊大厅收费窗口 3 号')
    os_version VARCHAR(64),                     -- 'Windows 7 SP1 x86', 'Windows 10 x64'
    client_version VARCHAR(32),                 -- 探针版本 (如 'v2.5.0')
    is_sensor_active BOOLEAN DEFAULT FALSE,     -- 探针是否正常在线心跳
    last_heartbeat_at TIMESTAMP WITH TIME ZONE,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX idx_assets_ip ON cmdb_assets(ip_address);
CREATE INDEX idx_assets_segment ON cmdb_assets(segment_id);
```

---

### 2.2 故障指纹与因果时光机域 (Forensics & Breadcrumbs)

#### (3) `crash_fingerprints` (故障堆栈指纹知识库表)
```sql
CREATE TABLE crash_fingerprints (
    fingerprint_hash VARCHAR(64) PRIMARY KEY,   -- SHA1(Process + Module + Code + Stack)
    process_name VARCHAR(128) NOT NULL,         -- 如 HIS.exe
    faulting_module VARCHAR(128) NOT NULL,      -- 如 oraoci.dll
    exception_code VARCHAR(32) NOT NULL,        -- 如 0xc0000005
    first_seen_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP,
    last_seen_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP,
    occurrence_count INT DEFAULT 1,
    known_solution TEXT,                        -- 知识库维护的已知解决预案
    suggested_action VARCHAR(64)                -- AUTO_RESTART_SPOOLER, RE_REGISTER_COM
);
```

#### (4) `forensics_snapshots` (确定性复现包与现场快照主表)
承载前序因果时光机、报错截屏与微环境时序，生产级增加防伪签名与零Mock字段：
```sql
CREATE TABLE forensics_snapshots (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    fingerprint_hash VARCHAR(64) REFERENCES crash_fingerprints(fingerprint_hash),
    asset_id UUID NOT NULL REFERENCES cmdb_assets(id),
    occurred_at TIMESTAMP WITH TIME ZONE NOT NULL,
    trigger_type VARCHAR(32) NOT NULL,          -- UI_HANG, MICRO_HANG, CRASH_WER, MANUAL_HOTKEY
    hang_duration_ms INT DEFAULT 0,             -- 卡死/微卡顿毫秒数
    active_window_title VARCHAR(256),           -- 故障前台窗口标题
    ocr_error_text TEXT,                        -- 从报错弹窗 OCR 提取的文字 (如 ORA-00054)
    action_trail JSONB NOT NULL,                -- 前序 60s 操作序列 (点击/扫码/切窗)
    dependency_timeline JSONB NOT NULL,         -- 前序接口依赖时序 (耗时/状态码)
    net_rtt_timeline JSONB NOT NULL,            -- 前序 3 分钟 TCP RTT 曲线
    stack_trace TEXT,                           -- 线程调用栈
    screenshot_thumb BYTEA,                     -- 经过脱敏处理的缩略图 (Web 快速预览)
    screenshot_path VARCHAR(256),               -- 高清完整脱敏截图存储路径
    hmac_signature VARCHAR(64) NOT NULL,        -- HMAC-SHA256 证据防伪签名
    hit_count INT DEFAULT 1 NOT NULL,           -- 端侧限流周期内累计命中次数
    is_zero_mock BOOLEAN DEFAULT TRUE NOT NULL, -- 是否通过生产真实性检验 (严禁假数据)
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX idx_forensics_asset_time ON forensics_snapshots(asset_id, occurred_at DESC);
CREATE INDEX idx_forensics_fingerprint ON forensics_snapshots(fingerprint_hash);
CREATE INDEX idx_forensics_action_trail ON forensics_snapshots USING gin(action_trail);
```

---

### 2.3 事故、聚类与三级告警治理域 (Incidents & Governance)

#### (5) `incident_incidents` (事故单与主要矛盾表)
```sql
CREATE TABLE incident_incidents (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    incident_no VARCHAR(32) NOT NULL UNIQUE,    -- 编号如: INC-20261130-0001
    title VARCHAR(256) NOT NULL,                -- 如: [P2-局部网络事故] 门诊西区接入交换机丢包
    severity_level VARCHAR(8) NOT NULL,         -- P1, P2, P3, P4
    status VARCHAR(16) NOT NULL DEFAULT 'OPEN', -- OPEN, INVESTIGATING, MITIGATED, RESOLVED
    cluster_dimension VARCHAR(32) NOT NULL,     -- SEGMENT, SWITCH, APP_VERSION, ISOLATED
    dimension_key VARCHAR(64) NOT NULL,         -- 如 192.168.20.X
    affected_count INT DEFAULT 1,               -- 波及终端数量
    blast_radius INT DEFAULT 1,                 -- 评估影响的在线医护人数
    principal_contradiction TEXT,               -- 主要矛盾描述: "核心数据库行锁争用，非终端故障"
    root_cause_asset_id UUID REFERENCES cmdb_assets(id), -- 根因发起资产 (如 HIS-DB-01)
    root_confidence FLOAT DEFAULT 0.0,          -- 根因置信度 (0.00 ~ 1.00)
    started_at TIMESTAMP WITH TIME ZONE NOT NULL,
    resolved_at TIMESTAMP WITH TIME ZONE,
    auto_suppressed_count INT DEFAULT 0,        -- 本次事故自动抑制的次生告警数
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX idx_incidents_status_level ON incident_incidents(status, severity_level);
CREATE INDEX idx_incidents_started ON incident_incidents(started_at DESC);
```

#### (6) `incident_events` (事件明细与抑制绑定表)
```sql
CREATE TABLE incident_events (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    incident_id UUID REFERENCES incident_incidents(id) ON DELETE SET NULL,
    asset_id UUID NOT NULL REFERENCES cmdb_assets(id),
    snapshot_id UUID REFERENCES forensics_snapshots(id),
    event_type VARCHAR(64) NOT NULL,            -- UI_HANG, MICRO_HANG, DB_TIMEOUT, PORT_DOWN, PLUNGE
    severity VARCHAR(16) NOT NULL,              -- CRITICAL, WARNING, INFO
    is_suppressed BOOLEAN DEFAULT FALSE,        -- 是否被拓扑或滑动窗口抑制
    suppress_reason VARCHAR(64),                -- CLIENT_THROTTLE, TOPOLOGY_PARENT_DOWN, SLIDING_WINDOW_ROLLUP
    raw_payload JSONB,                          -- 原始上报数据快照
    triggered_at TIMESTAMP WITH TIME ZONE NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX idx_events_incident_id ON incident_events(incident_id);
CREATE INDEX idx_events_asset_time ON incident_events(asset_id, triggered_at DESC);
```

#### (7) `incident_fingerprint_throttles` (端侧指纹滑动限流状态表)
记录端侧 5 分钟滑动窗口内的指纹聚合状态，杜绝单机刷屏风暴：
```sql
CREATE TABLE incident_fingerprint_throttles (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    asset_id UUID NOT NULL REFERENCES cmdb_assets(id),
    fingerprint_hash VARCHAR(64) NOT NULL,
    first_seen_at TIMESTAMP WITH TIME ZONE NOT NULL,
    last_reported_at TIMESTAMP WITH TIME ZONE NOT NULL,
    hit_count INT DEFAULT 1 NOT NULL,
    window_expires_at TIMESTAMP WITH TIME ZONE NOT NULL,
    is_throttled BOOLEAN DEFAULT TRUE NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX idx_throttles_asset_fp ON incident_fingerprint_throttles(asset_id, fingerprint_hash);
```

---

### 2.4 时序监控与业务黄金指标域 (Telemetry & Golden Signals)

#### (8) `telemetry_terminal_probes` (端侧网络微探针时序表 - 每日分区)
```sql
CREATE TABLE telemetry_terminal_probes (
    id BIGINT GENERATED ALWAYS AS IDENTITY,
    asset_id UUID NOT NULL,
    target_service VARCHAR(32) NOT NULL,        -- ORACLE_1521, HIS_GATEWAY_8080
    rtt_ms FLOAT NOT NULL,                      -- TCP SYN 握手延时 (毫秒)
    packet_loss_rate FLOAT DEFAULT 0.0,         -- 丢包率 (0.0 ~ 1.0)
    reported_at TIMESTAMP WITH TIME ZONE NOT NULL,
    PRIMARY KEY (id, reported_at)
) PARTITION BY RANGE (reported_at);

CREATE INDEX idx_probes_asset_time ON telemetry_terminal_probes (asset_id, reported_at DESC);
```

#### (9) `business_golden_metrics` (业务黄金指标分钟级聚合与动态基线表)
```sql
CREATE TABLE business_golden_metrics (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    department VARCHAR(64) NOT NULL,            -- 门诊/急诊/住院/医技
    metric_code VARCHAR(64) NOT NULL,           -- registrations_per_min, prescriptions_per_min, insurance_settle_rate
    metric_value FLOAT NOT NULL,                -- 实时采集数值
    baseline_lower FLOAT NOT NULL,              -- 历史同期动态下限 (μ - 3σ)
    baseline_upper FLOAT NOT NULL,              -- 历史同期动态上限 (μ + 3σ)
    is_cliff_drop BOOLEAN DEFAULT FALSE,        -- 是否触发断崖突变异常
    window_timestamp TIMESTAMP WITH TIME ZONE NOT NULL,
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX idx_golden_code_time ON business_golden_metrics(metric_code, window_timestamp DESC);
```

---

### 2.5 大模型认知审计与采纳反馈闭环域 (LLM Audits & Feedback)

#### (10) `audit_semantic_adjudications` (大模型处置处方与工程师采纳反馈表)
记录每次大模型推理的完整输入、JSON 输出、工程师采纳状态与修正意见：
```sql
CREATE TABLE audit_semantic_adjudications (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    incident_id UUID NOT NULL REFERENCES incident_incidents(id),
    raw_telemetry_input TEXT NOT NULL,          -- 输入大模型的遥测上下文 (<telemetry_data>)
    structured_json_response JSONB NOT NULL,    -- 纯 JSON 结构化诊断处方
    evidence_citations TEXT[] NOT NULL,         -- 显式引用的证据指标清单
    tokens_generated INT NOT NULL,              -- 生成 token 数 (核验 >= 512，拒绝截断)
    is_schema_valid BOOLEAN NOT NULL,           -- 是否通过 JSON Schema 严格校验
    is_accepted BOOLEAN,                        -- 运维工程师是否采纳 (true/false)
    engineer_feedback TEXT,                     -- 工程师实战反馈意见
    executed_prescription TEXT,                 -- 实际执行的处置命令
    created_at TIMESTAMP WITH TIME ZONE DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX idx_adjudications_incident ON audit_semantic_adjudications(incident_id);
```

---

## 3. 分区自动化维护函数与脚本

```sql
CREATE OR REPLACE FUNCTION maintain_telemetry_partitions() RETURNS void AS $$
DECLARE
    today_date DATE := CURRENT_DATE;
    partition_date DATE;
    partition_name TEXT;
    start_ts TEXT;
    end_ts TEXT;
BEGIN
    -- 1. 自动预建未来 3 天的每日分区
    FOR i IN 0..2 LOOP
        partition_date := today_date + i;
        partition_name := 'telemetry_terminal_probes_' || to_char(partition_date, 'YYYYMMDD');
        start_ts := to_char(partition_date, 'YYYY-MM-DD 00:00:00+08');
        end_ts := to_char(partition_date + 1, 'YYYY-MM-DD 00:00:00+08');

        IF NOT EXISTS (SELECT 1 FROM pg_tables WHERE tablename = partition_name) THEN
            EXECUTE format('CREATE TABLE %I PARTITION OF telemetry_terminal_probes FOR VALUES FROM (%L) TO (%L);', 
                           partition_name, start_ts, end_ts);
        END IF;
    END LOOP;

    -- 2. 自动清理 7 天前的历史废弃分区 (防磁盘撑爆)
    FOR partition_name IN 
        SELECT tablename FROM pg_tables 
        WHERE tablename LIKE 'telemetry_terminal_probes_%' 
          AND to_date(substr(tablename, 27), 'YYYYMMDD') < today_date - 7
    LOOP
        EXECUTE format('DROP TABLE IF EXISTS %I;', partition_name);
    END LOOP;
END;
$$ LANGUAGE plpgsql;
```
*(注：该函数由后端 `HostedService` 每天凌晨 02:00 自动执行一次。)*
