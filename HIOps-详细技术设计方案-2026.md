# HIOps 医院智能信息运维平台 — 详细技术设计方案 (LLD V2.1 生产强化版)

> **文档编号**: HIOps-LLD-2026-V2.1  
> **编制日期**: 2026-11-06 (V2.1 强化修订)  
> **技术栈基线**:  
> - 服务端生产地址: **`192.168.2.17:5080`** (PostgreSQL 17.5 / .NET 8 / Nginx)
> - 客户端: **C# .NET Framework 4.8 (AnyCPU)**，原生 P/Invoke，支持 Win7 SP1 x86 ~ Win11  
> - 服务端: **C# .NET 8 模块化单体** (HIOps.Api + 13个业务模块) + **PostgreSQL 17.5**  
> - 决策与认知双模型: **Laya (ONNX 纯 CPU 模式, 30ms 毫秒级硬仲裁)** + **Qwen2.5/DeepSeek (生成式处方与解释)**  
> - 前端: **Vue 3 + Vite + Element Plus + ECharts / Cytoscape**  
> **设计目标**: 提供类图级别、线程模型级别、算法伪代码级别与接口契约级别的落地实施图纸，确保研发人员 100% 还原业务与技术设想。

---

> ### 📌【V2.1 本次重点修订记录 (2026-11-06)】
> 1. **生产基准地址切换**: 全面将服务端中台目标通信地址统一修正为 **`192.168.2.17:5080`**（原 114.X 为测试过渡网段，已全面平移至内网核心运维区）。
> 2. **消除伪根因与受害者循环治理**: 彻底废除将前台活动窗口标题写入 `RootCause` 及虚标 `0.95` 置信度的旧实现；增加 `VictimImmunityFilter`，受害终端不得被推举为根因。
> 3. **新增【终端多业务动态上下文识别器 (BusinessContextResolver)】(§3.2)**: 针对单台临床 PC 混跑多业务现状，依据前台活动进程和窗口特征库在端侧和入库网关动态推导业务归属。
> 4. **新增【Laya 决策模型硬仲裁器 (LayaDecisionArbiter)】(§3.3)**: 引入轻量非自回归决策模型，30~50ms 内完成多候选人校准后验概率打分，消除传统大模型幻觉与延迟。
> 5. **新增【智能处置建议处方引擎 (ActionPlaybookGenerator)】(§3.4)**: 诊断出根因的同时自动输出【应急止血】、【排障验证】、【根本预防】三段式结构化处方。
> 6. **新增【测试阶段最小化算力部署方案】(§5)**: 规范单台 32GB 内存 CPU 测试机 0 元跑通全流程的实施步骤。

---

## 1. 系统总体技术分层与模块边界

```mermaid
graph TD
    subgraph ClientLayer["终端探针层 (HIOps Endpoint Sensor .NET 4.8)"]
        direction TB
        C1["UiHangWatchdogWorker (UI 假死看门狗)"]
        C2["CrashEventLogWatcher (Event 1000/1001 监听)"]
        C3["ActionTrailTracker (前序 60s 操作时光机)"]
        C4["SyntheticNetProbeWorker (微探针 TCP RTT)"]
        C5["PiiMaskingEngine (敏感数据截屏脱敏)"]
        C6["EgressSpoolerDispatcher (离线缓冲与背压出站)"]
        C7["SysTrayCompanion (托盘助手与一键自愈)"]
    end

    subgraph ServerLayer["服务端中台 (.NET 8 模块化单体)"]
        direction TB
        S1["Ingress Gateway (数据接收与指纹去重)"]
        S2["SlidingWindowCorrelator (120s 滑动窗口聚类引擎)"]
        S3["TopologicalInhibitionEngine (拓扑依赖抑制引擎)"]
        S4["PrincipalRcaArbiter (主要矛盾因果分析器)"]
        S5["SyntheticJobScheduler (假人仿真拨测调度)"]
        S6["PlungeAnomalyDetector (业务量断崖突变检测)"]
    end

    ClientLayer -->|HTTP POST JSON (纯出站)| S1
    S1 --> S2 --> S3 --> S4
    S5 & S6 --> S2
```

---

## 2. 端侧智能探针 (HIOps Sensor) 内部架构与详细实现

### 2.1 客户端多线程并发模型与资源隔离
Sensor 严禁拖慢医生电脑，核心常驻采用**高内聚、低耦合的多工作线程模型**：

```mermaid
sequenceDiagram
    autonumber
    participant Main as Sensor 主服务 (Host)
    participant Watchdog as UI Hang 看门狗线程 (3s)
    participant Action as 因果时光机 RingBuffer (内存)
    participant Net as 微探针线程 (5s)
    participant Spooler as 出站调度与离线缓冲线程

    Main->>Watchdog: 启动独立轻量后台轮询
    Main->>Net: 启动轻量网络探针
    Main->>Action: 注册无侵入按键与焦点监听

    loop 每 5 秒
        Net->>Action: 写入当前网络 RTT (1521/8080)
    end

    Note over Watchdog: 发现 HIS.exe 连续 5 秒未响应
    Watchdog->>Action: 冻结当前前序 60s 操作链
    Watchdog->>Main: 触发快照取证 (脱敏截图 + 堆栈)
    Main->>Spooler: 封装成复现包推入队列
    Spooler->>Spooler: 网络正常? 直接 HTTP POST : 写入本地加密 .spool 暂存
```

### 2.2 核心线程实现规范

#### (1) UI Hang 卡死无侵入检测器 (`UiHangWatchdogWorker.cs`)
- **设计原理**: 外部非注入式探测，避免被 360/火绒拦截。
- **关键 P/Invoke 声明与实现代码**:
```csharp
public class UiHangWatchdogWorker
{
    [DllImport("user32.dll", SetLastError = true, Timeout = 1000)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, 
        uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);

    [DllImport("user32.dll")]
    private static extern bool IsHungAppWindow(IntPtr hWnd);

    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint WM_NULL = 0x0000;
    private readonly HashSet<string> _targetProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase) 
    { 
        "HIS", "EMR", "LIS", "PACSViewer" 
    };

    public void CheckProcessHealth()
    {
        foreach (var proc in Process.GetProcesses())
        {
            if (!_targetProcesses.Contains(proc.ProcessName)) continue;
            IntPtr hWnd = proc.MainWindowHandle;
            if (hWnd == IntPtr.Zero) continue;

            // 超时阈值设为 5000ms
            IntPtr result = SendMessageTimeout(hWnd, WM_NULL, IntPtr.Zero, IntPtr.Zero, 
                SMTO_ABORTIFHUNG, 5000, out UIntPtr lpdwResult);

            if (result == IntPtr.Zero && IsHungAppWindow(hWnd))
            {
                // 确认卡死，触发 0.5s 快照取证流程
                ForensicOrchestrator.CaptureSnapshot(TriggerType.UI_HANG, proc, hWnd);
            }
        }
    }
}
```

#### (2) 因果时光机环形无锁缓冲区 (`RingBuffer<T>.cs`)
- **设计原理**: 平时完全不写磁盘，在内存中保持最近 60 秒的 50 条操作与微环境条目，采用双缓冲或轻量级读写锁。
```csharp
public class ActionTrailRingBuffer
{
    private readonly ActionEntry[] _buffer;
    private readonly int _capacity;
    private int _head = 0;
    private readonly ReaderWriterLockSlim _lock = new ReaderWriterLockSlim();

    public ActionTrailRingBuffer(int capacity = 50)
    {
        _capacity = capacity;
        _buffer = new ActionEntry[capacity];
    }

    public void Enqueue(ActionEntry entry)
    {
        _lock.EnterWriteLock();
        try
        {
            _buffer[_head] = entry;
            _head = (_head + 1) % _capacity;
        }
        finally { _lock.ExitWriteLock(); }
    }

    public List<ActionEntry> FreezeAndDump()
    {
        _lock.EnterReadLock();
        try
        {
            var list = new List<ActionEntry>(_capacity);
            for (int i = 0; i < _capacity; i++)
            {
                int idx = (_head + i) % _capacity;
                if (_buffer[idx] != null) list.Add(_buffer[idx]);
            }
            return list;
        }
        finally { _lock.ExitReadLock(); }
    }
}
```

#### (3) 敏感信息端侧几何脱敏引擎 (`PiiMaskingEngine.cs`)
- **设计原理**: 在客户端 GDI+ 截屏缓冲区中，识别典型窗体几何坐标（患者姓名栏、身份证号栏、医嘱病历正文），直接绘制纯黑矩形（`FillRectangle`）或应用均值模糊，严禁明文患者信息上传。

---

## 3. 服务端中台 (.NET 8) 核心智能算法详细设计

### 3.1 120 秒多维滑动窗口聚类算法 (`SlidingWindowCorrelator.cs`)

```mermaid
flowchart TD
    In["新事件流入 (Event)"] --> Queue["加入内存缓冲队列 (带有触发绝对时间戳)"]
    Queue --> Prune["剔除超出 120s 窗口的过期事件"]
    Prune --> GroupBy["多维聚类 Hash 桶划分:<br/>Key = (Segment, SwitchId, AppVersion)"]
    
    GroupBy --> Check{"该桶内 60s 内事件数 >= 3 ?"}
    Check -- 是 --> Correlate["创建或追加至活跃事故 (Incident)"]
    Check -- 否 --> Standalone["标记为 P4 单机故障"]

    Correlate --> LevelCheck{"跨网段蔓延 / 涉及核心系统?"}
    LevelCheck -- 是 --> P1["升级为 P1 全院级重大事故"]
    LevelCheck -- 否 --> P2["降级或确认为 P2 局部网络/科室事故"]
    
    P1 & P2 --> Suppress["设置子事件 is_suppressed = true (抑制次生刷屏)"]
```

#### 算法伪代码实现：
```csharp
public class SlidingWindowCorrelator : BackgroundService
{
    private readonly Channel<IncidentEvent> _inputChannel;
    private readonly List<IncidentEvent> _slidingWindow = new();
    private readonly TimeSpan _windowDuration = TimeSpan.FromSeconds(120);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var ev in _inputChannel.Reader.ReadAllAsync(stoppingToken))
        {
            DateTime now = ev.TriggeredAt;
            _slidingWindow.Add(ev);
            
            // 1. 剪枝：清理 120s 以前的陈旧事件
            _slidingWindow.RemoveAll(e => now - e.TriggeredAt > _windowDuration);

            // 2. 多维分组：按网段与接入交换机聚合
            var groups = _slidingWindow.GroupBy(e => new { e.SegmentPrefix, e.SwitchId });

            foreach (var g in groups)
            {
                // 如果同网段 60 秒内聚合事件数 >= 3，触发聚类收敛
                if (g.Count() >= 3)
                {
                    var parentIncident = await IncidentRepository.GetOrCreateActiveIncidentAsync(
                        g.Key.SegmentPrefix, g.Key.SwitchId);

                    foreach (var childEvent in g)
                    {
                        if (childEvent.IncidentId == null)
                        {
                            childEvent.IncidentId = parentIncident.Id;
                            childEvent.IsSuppressed = true; // 自动抑制，防止重复推警
                            await EventRepository.UpdateAsync(childEvent);
                        }
                    }
                    await NotificationDispatcher.BroadcastIncidentUpdateAsync(parentIncident);
                }
            }
        }
    }
}
```

---

### 3.2 主要矛盾因果分析算法 (RCA Arbiter)

#### 判定得分数学模型：
对滑动窗口内的每一个候选资产故障事件 $A$，计算其作为“主要矛盾根因”的得分：
$$\text{Score}(A) = 0.35 \cdot T_{\text{precedence}} + 0.30 \cdot D_{\text{topology}} + 0.20 \cdot E_{\text{metric}} + 0.15 \cdot L_{\text{laya\_prob}}$$

- **$T_{\text{precedence}}$ (时间先发性)**: 在窗口内最先发生异常者得 1.0 分，滞后于终端假死者强行剪枝置 0；
- **$D_{\text{topology}}$ (拓扑深度权重)**: 核心数据库/存储 = 1.0，核心汇聚网络 = 0.85，业务中间件 = 0.70，接入交换机 = 0.40，受害者终端 PC = 0.05（受害者免疫降级）；
- **$E_{\text{metric}}$ (时序变点检测得分)**: Zabbix 指标产生突增突降变点者加分；
- **$L_{\text{laya\_prob}}$ (Laya 决策模型校准概率)**: System 1 决策模型单次前向输出的校准概率 $P(A)$。

#### 核心判定引擎代码实现架构：

```csharp
// 1. 动态业务上下文解析器 (解决通用 PC 多业务混跑)
public class BusinessContextResolver
{
    private static readonly (string Pattern, string Code, string Name)[] Signatures = new[]
    {
        (@"his|门诊|住院|医生站|挂号", "HIS", "门诊住院HIS系统"),
        (@"pacs|dcm|影像|放射|超声", "PACS", "医学影像PACS系统"),
        (@"emr|病历", "EMR", "电子病历系统"),
        (@"lis|检验|标本|化验", "LIS", "检验信息系统"),
        (@"yb|医保|结算", "YB", "医保结算系统")
    };

    public (string Code, string Name) Resolve(string activeWindow, string activeProcess)
    {
        var target = $"{activeWindow} {activeProcess}".ToLower();
        foreach (var (pattern, code, name) in Signatures)
        {
            if (Regex.IsMatch(target, pattern, RegexOptions.IgnoreCase))
                return (code, name);
        }
        return ("UNKNOWN", "通用临床工作站");
    }
}

// 2. 受害者免疫与多端汇聚过滤器
public class VictimImmunityFilter
{
    public List<IncidentCandidate> Filter(List<IncidentCandidate> candidates, List<IncidentEvent> events)
    {
        // 若存在上游基础设施或网络告警，受害者终端严禁推举为根因
        bool hasBackendIssue = candidates.Any(c => c.AssetCategory != "PC" && c.Score > 0.2);
        if (hasBackendIssue)
        {
            foreach (var pc in candidates.Where(c => c.AssetCategory == "PC"))
            {
                pc.Score *= 0.1; // 强行压制受害终端得分
                pc.ExclusionReason = "受害者免疫: 存在上游服务异常，终端仅为受害节点";
            }
        }
        return candidates.OrderByDescending(c => c.Score).ToList();
    }
}

// 3. System 1: Laya 决策模型硬仲裁器 (纯 CPU / ONNX 模式, 30~50ms)
public class LayaDecisionArbiter
{
    private readonly InferenceSession _session; // 加载 laya_decision.onnx

    public LayaDecisionArbiter(string onnxPath)
    {
        var options = new SessionOptions();
        options.AppendExecutionProvider_CPU();
        _session = new InferenceSession(onnxPath, options);
    }

    public Dictionary<string, float> Arbitrate(float[] features, List<string> candidateAssetIds)
    {
        // 传入时序、拓扑特征向量，单次前向输出严格类型安全的校准概率分布
        // 耗时: 30ms ~ 50ms, 100% 确定性, 绝无幻觉
        return PredictProbabilities(features, candidateAssetIds);
    }
}

// 4. System 2: 智能处置处方生成器 (Action Playbook)
public class ActionPlaybookGenerator
{
    public RemediationPlan Generate(string rootCategory, string rootName, string triggerError)
    {
        if (rootName.Contains("DB") || triggerError.Contains("ORA-"))
        {
            return new RemediationPlan
            {
                Category = "数据库服务阻塞",
                EmergencyActions = new[] { "终止长事务锁源会话", "切流至只读备库" },
                DiagnosisCommands = new[] { "SELECT blocking_session, count(*) FROM v$session GROUP BY blocking_session;" },
                RootFixSuggestion = "优化慢 SQL，前端挂号界面增加防重复提交防抖机制。"
            };
        }
        if (rootName.Contains("Switch") || rootCategory == "Network")
        {
            return new RemediationPlan
            {
                Category = "接入网络抖动",
                EmergencyActions = new[] { "临时关闭广播风暴端口", "切换备用光纤链路" },
                DiagnosisCommands = new[] { "display interface brief | include Eth-Trunk" },
                RootFixSuggestion = "开启交换机 STP 防环保护与端口风暴抑制。"
            };
        }
        return new RemediationPlan
        {
            Category = "终端单机异常",
            EmergencyActions = new[] { "小助手一键清理缓存与重启服务" },
            DiagnosisCommands = new[] { "netstat -ano | findstr 1521" },
            RootFixSuggestion = "下发防病毒终端白名单，检查显卡网卡驱动版本。"
        };
    }
}
```

---

## 4. 关键 API 接口契约规范 (Interface Contract)

### 4.1 终端出站取证上报接口 (`http://192.168.2.17:5080/api/v1/sensors/forensics/report`)
- **Method**: `POST`
- **Request Headers**:
  - `Content-Type`: `application/json`
  - `X-HIOps-Sensor-Token`: `HIOps-Auth-2026-X9`
- **Request Body (JSON)**:
```json
{
  "fingerprint_hash": "A9F3C184E0B195C8",
  "asset_code": "MZ-W-021_D45D6489A12B",
  "occurred_at": "2026-10-22T10:14:15.120+08:00",
  "trigger_type": "UI_HANG",
  "hang_duration_ms": 6200,
  "active_window_title": "门诊电子病历 - [处方开立]",
  "active_process_name": "his_clinic.exe",
  "ocr_error_text": "ORA-00054: resource busy and acquire with NOWAIT specified",
  "stack_trace": "at Oracle.DataAccess.Client.OracleCommand.ExecuteNonQuery()...\nat HIS.Clinic.Prescription.Save()",
  "action_trail": [
    { "t_minus": "45s", "type": "UI_CLICK", "target": "Button[btn_SelectPatient]" },
    { "t_minus": "38s", "type": "SCANNER_INPUT", "target": "BarcodeScanner[Len=16]" },
    { "t_minus": "25s", "type": "UI_CLICK", "target": "Button[btn_InsuranceTrial]" },
    { "t_minus": "17s", "type": "NET_DEP", "target": "POST /insur/gateway Status=504 Latency=8500ms" },
    { "t_minus": "12s", "type": "UI_CLICK", "target": "Button[btn_Save] (DoubleClicked)" }
  ],
  "net_probes": [
    { "service": "ORACLE_1521", "rtt_ms": 0.8, "loss_rate": 0.0 },
    { "service": "HIS_GATEWAY_8080", "rtt_ms": 1.2, "loss_rate": 0.0 }
  ],
  "screenshot_thumb_base64": "iVBORw0KGgoAAAANSUhEUgAA..."
}
```
- **Response (200 OK)**:
```json
{
  "code": 200,
  "message": "Snapshot archived successfully",
  "data": {
    "snapshot_id": "8c411892-7f99-4d89-9a2e-8d2b772c91a0",
    "incident_id": "INC-20261022-0001",
    "detected_business_system": "HIS",
    "rca_status": "ANALYZING",
    "auto_healing_suggested": null
  }
}
```

---

### 4.2 导出确定性复现报告接口 (`http://192.168.2.17:5080/api/v1/reproduction/export/{snapshotId}`)
- **Method**: `GET`
- **Response**: 返回标准 PDF 或 Markdown 格式文档，直接包含：
  1. 现场故障描述与受影响科室；
  2. 故障前序 60 秒人机交互复现步骤清单（1-2-3-4）；
  3. 微环境证明（网络延迟正常证明、接口响应超时记录）；
  4. 报错现场截图与脱敏文字。
  直接作为证据派发给 HIS/EMR 厂商，实现“无法推脱、依步骤 100% 稳定复现”。

---

## 5. 📌 测试验证期最小化算力部署规范 (Zero-GPU POC) (V2.1 重点新增)

为保证在两张生产级 4090 显卡就位前，以最低成本、最快周期完成全套智能 RCA 与处方闭环验证，技术规范制定如下：

### 5.1 硬件与资源开销基线
- **宿主机环境**: 现有开发测试机（Intel CPU + 32GB 内存 + 100GB 硬盘空间），零独立显卡投入；
- **并发与资源隔离**:
  - `Laya 决策模型`: 使用 `onnxruntime` CPU Provider 独立线程池，内存占用 $< 500\text{MB}$，单次判定 $\le 50\text{ms}$；
  - `OCR 服务`: 采用 `RapidOCR-CPU`，内存占用 $< 200\text{MB}$，单图识别 $\le 150\text{ms}$；
  - `处方生成 LLM`: 使用 Ollama 运行 `qwen2.5:7b-instruct-q4_K_M`（占用 $4.8\text{GB}$ 内存）或 `qwen2.5:1.5b`（占用 $1.2\text{GB}$ 内存）；
  - `知识库向量检索`: `bge-small-zh-v1.5` 内存常驻 $150\text{MB}$。
- **总资源开销**: 全部 AI 组件内存常驻合计 $< 6\text{GB}$，系统富余内存 $> 20\text{GB}$，绝不影响操作系统与日常开发。

### 5.2 生产无缝平滑切换机制
1. **统一接口抽象**: C# 服务端对 System 1（Laya）和 System 2（LLM/RAG）均通过标准化接口 `ILayaDecisionService` 与 `ISemanticAdjudicator` 抽象；
2. **测试转生产“零代码修改”**: 
   - 生产环境装入 2x RTX 4090 后，仅需在 `appsettings.json` 中将模型名称由 `qwen2.5:7b` 切换为 `qwen2.5:32b`，将并发参数由 1 调整至 32；
   - 业务逻辑、数据库表结构、前端展示组件与 API 契约 **0 行代码变更**，平滑无缝升级。
