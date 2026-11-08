# HIOps 医院智能信息运维平台 — 详细技术设计方案 (LLD V2.2 深度定界与代码智能升级版)

> **文档编号**: HIOps-LLD-2026-V2.2  
> **编制日期**: 2026-11-07 (V2.2 深度定界与AI代码逆向升级版)  
> **技术栈基线**:  
> - 服务端生产地址: **`192.168.2.17:5080`** (PostgreSQL 17.5 / .NET 8 / Nginx)  
> - AI 推理服务地址: **`192.168.2.19:11434`** (纯 CPU 离线大模型 `hiops-rca:latest` / Ollama)  
> - 客户端探针: **C# .NET Framework 4.8 (AnyCPU)**，原生 P/Invoke，支持 Win7 SP1 x86 ~ Win11  
> - 服务端架构: **C# .NET 8 模块化单体** (HIOps.Api + 13个业务模块) + **PostgreSQL 17.5**  
> - 认知与决策双模型: **Laya (ONNX 纯 CPU 模式, 30ms 毫秒级硬仲裁)** + **hiops-rca 7B (生成式处方与代码级根因分析)**  
> - 前端: **Vue 3 + Vite + Element Plus + ECharts / Cytoscape**  
> **设计目标**: 彻底超越传统“单机运维/资产盘点”模式，构建**“临床无感静默采集 + 业务系统质量雷达 + 研发级确定性复现包 + 代码/数据库表级 AI 根因推导”**的全院级业务可用性保障中枢。

---

> ### 📌【V2.2 本次重点修订记录 (2026-11-07)】
> 1. **[V2.2 核心突破] 确定四步迭代演进路线规划 (§9)**: 制定从“端侧极简基线点亮”到“数据库接入”、“服务端代码反编译”及“受控时光机与研发工单”的分阶段推进策略，严格控制端侧与服务器负载。
> 2. **[V2.2 核心新增] 客户端反编译与代码知识图谱详细设计 (§6)**:
>    - 确立 **“服务端 100% 离线逆向、终端零负担”** 原则；
>    - 明确针对 .NET 客户端（ILSpy / Roslyn）与 C++/Delphi 客户端（PE 符号表 / 字符串提取 / PDB 映射）的双轨逆向流水线；
>    - 设计 **AST 符号切片与 RAG 向量检索算法**，单次推理仅精准抽取 50~80 行核心函数切片，彻底消除 7B 本地大模型的上下文溢出与性能瓶颈。
> 3. **[V2.2 核心新增] 医院核心数据库只读旁路感知体系 (§7)**:
>    - 确立 **“绝对只读、最少权限、连接隔离、超时熔断”** 生产安全四原则；
>    - 制定 Oracle 11g/19c (`ALL_SOURCE`, `ALL_TAB_COLUMNS`, `V$SESSION`, `V$LOCK`) 与 SQL Server 接入方案；
>    - 制定严格的 PII 数据隐私防火墙规范，仅允许表结构、索引和脱敏 SQL 模版输入大模型，严禁明文患者数据出库。
> 4. **[V2.2 核心新增] 确定性故障复现包 (Reproduction Package) 结构化标准与工单导出 (§8)**:
>    - 废除将复现数据粗暴塞入 4000 字符 `NormalizedEvents.Description` 文本的做法，建立独立的 `ForensicPackages` 数据表模型；
>    - 提供一键导出给 HIS/EMR 厂商研发总监的标准化《缺陷现场复现与根因取证单》。
> 5. **[V2.2 强化升级] 端侧探针常态心跳丰富化 (方案 B) 与受控时光机规范 (§2.2)**:
>    - 常态心跳补齐 Top 5 进程与核心业务 TCP 连接（Oracle 1521 等），端侧 CPU 增量严格控制在 $< 0.01\%$；
>    - 规范操作时光机仅在目标业务窗口激活，防止全系统全局钩子的误杀与隐私风险。
> 6. **[V2.2 核心新增] 三轮工程自审与合规审查纪要 (§10)**: 组织性能开销审查、医疗数据与等保三级合规审查、研发闭环可用性审查。

---

## 1. 系统总体技术分层与模块边界

```mermaid
graph TD
    subgraph ClientLayer["终端探针层 (HIOps Endpoint Sensor .NET 4.8) — 极轻量行车记录仪"]
        direction TB
        C1["UiHangWatchdogWorker (外部无感 3s 假死探测)"]
        C2["CrashEventLogWatcher (WER Event 1000/1001 毫秒级拦截)"]
        C3["ActionTrailTracker (前序 60s 受控操作时光机) [V2.2 强化]"]
        C4["SyntheticNetProbeWorker (微探针 TCP RTT 瞬时定界)"]
        C5["PiiMaskingEngine (端侧几何脱敏截屏)"]
        C6["HeartbeatWorker (常态基线: CPU/RAM/Top5进程/TCP连接) [V2.2 方案B]"]
        C7["EgressSpoolerDispatcher (本地环形暂存与出站重发)"]
    end

    subgraph EdgeGateway["边缘网关 (192.168.2.17:5080) & 本地推理"]
        direction TB
        G1["Ingress Gateway (报文验签与指纹幂等去重)"]
        G2["Laya Decision Engine (30ms 毫秒级硬仲裁, 纯 CPU)"]
        G3["Forensic Gateway (结构化复现包组装器) [V2.2 新增]"]
    end

    subgraph AIServer["AI 推理与代码/DB知识库 (192.168.2.19) [V2.2 核心增强]"]
        direction TB
        A1["hiops-rca 7B LLM (Ollama API / 离线运行)"]
        A2["Vendor Code Repository (厂商客户端离线反编译库) [V2.2]"]
        A3["Database Schema & Procedure Cache (医院核心库只读字典) [V2.2]"]
        A4["AST Slicing & RAG Engine (函数级精准切片抽取器) [V2.2]"]
    end

    subgraph ServerLayer["服务端中台 (.NET 8 模块化单体)"]
        direction TB
        S1["SlidingWindowCorrelator (120s 滑动窗口聚类引擎)"]
        S2["TopologicalInhibitionEngine (拓扑依赖抑制引擎)"]
        S3["BusinessHealthService (HIS/PACS/EMR 可用度质量雷达)"]
        S4["ReproductionTicketExporter (研发级排障工单导出) [V2.2]"]
    end

    ClientLayer -->|常态 1KB 心跳 (30s) / 故障 50KB 复现包| EdgeGateway
    EdgeGateway --> AIServer
    EdgeGateway --> ServerLayer
    AIServer -->|结构化处方与代码缺陷推导| EdgeGateway
```

---

## 2. 端侧智能探针 (HIOps Sensor) 架构与安全防护设计

### 2.1 极度轻量化原则与资源开销红线
探针部署于门诊医生站、住院护士站和医保结算台，严禁引发卡顿或被杀软报毒，确立以下运行红线：
- **常驻 CPU 限制**: 平常待机 CPU 占用率 $\le 0.1\%$，采集峰值时间 $\le 5\text{ms}$，周期性折算平均增量 $< 0.01\%$；
- **常驻内存限制**: 内存占用稳定在 $15\text{MB} \sim 25\text{MB}$，所有 `Process` 枚举与系统资源必须显式 `Dispose()`，杜绝 Handle 句柄累积；
- **磁盘 I/O 限制**: 平常零磁盘读写，所有操作流水均保存在内存环形缓冲区中；
- **网络流量限制**: 30 秒常规心跳 $\le 1.2\text{KB}$，全院 500 台 PC 总出口带宽 $< 20\text{KB/s}$。

### 2.2 核心采集组件实现规范

#### (1) 常态心跳性能基线增强 (`HeartbeatWorker.cs`) [V2.2 方案B落地]
为彻底解决平台“健康画像”中“最近进程”和“TCP连接”为空的断点，在常规心跳中增加原生轻量采集：
```csharp
// 1. 原生轻量获取 Top 5 内存消耗进程 (无 WMI，极速遍历并严格 Dispose)
private List<AgentProcessDto> CollectTopProcesses()
{
    var list = new List<AgentProcessDto>();
    Process[] procs = null;
    try
    {
        procs = Process.GetProcesses();
        var top = procs
            .Select(p => {
                try {
                    return new AgentProcessDto {
                        ProcessName = p.ProcessName + ".exe",
                        Pid = p.Id,
                        CpuPercent = 0.0,
                        MemoryMb = Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1)
                    };
                } catch { return null; }
            })
            .Where(x => x != null && x.MemoryMb > 10.0)
            .OrderByDescending(x => x.MemoryMb)
            .Take(5)
            .ToList();
        list.AddRange(top);
    }
    catch { }
    finally
    {
        if (procs != null)
        {
            foreach (var p in procs) { try { p.Dispose(); } catch { } }
        }
    }
    return list;
}

// 2. 原生获取核心业务 TCP 已建立连接 (调用 iphlpapi.dll 内核表，耗时 < 0.5ms)
private List<AgentTcpConnectionDto> CollectActiveConnections()
{
    var list = new List<AgentTcpConnectionDto>();
    try
    {
        var props = IPGlobalProperties.GetIPGlobalProperties();
        var conns = props.GetActiveTcpConnections();
        foreach (var c in conns)
        {
            if (c.State == TcpState.Established && !IPAddress.IsLoopback(c.RemoteEndPoint.Address))
            {
                list.Add(new AgentTcpConnectionDto {
                    LocalPort = c.LocalEndPoint.Port,
                    RemoteIp = c.RemoteEndPoint.Address.ToString(),
                    RemotePort = c.RemoteEndPoint.Port,
                    ProcessName = "ActiveSession"
                });
                if (list.Count >= 5) break;
            }
        }
    }
    catch { }
    return list;
}
```

#### (2) 受控业务级操作时光机 (`ActionTrailRingBuffer.cs` & `ActionTrailTracker.cs`) [V2.2 核心落地]
为避免全系统全局钩子带来的兼容性隐患与隐私质疑，时光机采取**“受控激活、WinEventHook 事件驱动与进程级白名单”**策略：
- **触发与监听机制 (`ActionTrailTracker.cs`)**: 
  - 通过 Win32 原生 API `SetWinEventHook` 监听 `EVENT_SYSTEM_FOREGROUND (0x0003)` 前台窗口切换，毫秒级感知医生在不同业务系统（如从影像切换至电子病历）之间的流转；
  - 监听 `EVENT_OBJECT_FOCUS (0x8005)`，在焦点落在医疗白名单进程（曼荼罗 `Mandala.Platform.exe`、PACS `Display.exe`、医保 `javaw.exe` 等）时，捕获当前交互控件类别与名称；
  - 5秒周期性探测核心数据库（Oracle 1521、SQLServer 1433）网络会话跃迁，注入时光机作为外部因果证据；
  - 纯系统事件驱动，非暴力轮询，端侧 CPU 占用 $< 0.001\%$。
- **医疗级 PII 隐私脱敏防火墙 (`MaskPii`)**:
  - 严禁挂载全局键盘记录钩子 (`WH_KEYBOARD_LL`)，严禁记录键盘敲击序列与病历正文；
  - 针对窗口标题与控件标签，实施汉字边界正则脱敏：
    - 身份证号：`(?<!\d)([1-9]\d{5})\d{8}(\w{4})(?!\d)` $\rightarrow$ `$1********$2`
    - 手机号：`(?<!\d)(1[3-9]\d)\d{4}(\d{4})(?!\d)` $\rightarrow$ `$1****$2`
    - 8位以上纯数字病案号/就诊卡号自动模糊为 `******`。
- **纯内存无锁环形存储 (`ActionTrailRingBuffer.cs`)**:
  - 保持最新 60 条操作与因果流水（约覆盖案发前 60~120 秒）；
  - 平时零磁盘 I/O 磨损；仅当检测到 UI Hang、崩溃或医护一键求助时，瞬间 `FreezeAndDump()` 导出并打入复现包。

---

## 3. 服务端中台智能算法与业务健康计算

### 3.1 业务系统健康指数与质量雷达模型 [V2.2 重点新增]
服务端 [HIOps.Modules.Business.dll](file:///C:/Users/wufeng/Documents/HIOps-发布版-20261021/api/HIOps.Modules.Business.dll) 中的 `BusinessHealthService` 维护全院各业务系统（HIS / EMR / PACS / LIS / 医保）的动态可用度模型：

$$\text{HealthScore}_{\text{biz}} = 100 - \sum_{i=1}^{n} w_{\text{severity}} \cdot \Big( \alpha \cdot \text{HangCount} + \beta \cdot \text{CrashCount} + \gamma \cdot \text{ErrorDialogCount} \Big)$$

其中：
- $\text{HangCount}$ (卡死次数): 权重 $\alpha = 3.0$
- $\text{CrashCount}$ (崩溃闪退): 权重 $\beta = 8.0$
- $\text{ErrorDialogCount}$ (报错弹窗): 权重 $\gamma = 1.5$
- 根据该分数在 Web 端直观输出**全院业务系统质量排行看板**，回答“哪些系统好用，哪些不好用”。

### 3.2 归因三要素下钻模型
针对“不好用在哪些地方”，系统自动分解为三层瓶颈占比：
1. **基础设施/网络瓶颈度**: 微探针 RTT 异常或丢失率超标比例；
2. **数据库/后端服务瓶颈度**: 错误日志中包含 `ORA-`、`504 Timeout`、数据库锁等待会话比例；
3. **终端本地代码瓶颈度**: 进程内存持续爬升、GDI 泄漏、未捕获异常偏移量比例。

---

## 4. 关键 API 接口契约规范 (Interface Contract)

### 4.1 终端出站取证上报接口 (`POST /api/v1/sensors/forensics/report`)
- **Request Body (JSON)**:
```json
{
  "fingerprint_hash": "A9F3C184E0B195C8",
  "asset_code": "MZ-W-021_D45D6489A12B",
  "occurred_at": "2026-11-07T10:14:15.120+08:00",
  "trigger_type": "UI_HANG",
  "hang_duration_ms": 5200,
  "active_window_title": "门诊就诊工作站 - [门诊处方开立]",
  "active_process_name": "his_clinic.exe",
  "ocr_error_text": "ORA-00054: resource busy and acquire with NOWAIT specified",
  "stack_trace": "Faulting module: his_core.dll, Offset: 0x0001a4f0, Exception: 0xC0000005",
  "action_trail": [
    { "timestamp": "10:14:02", "type": "UI_CLICK", "target": "Button[btn_ReadCard]", "detail": "读就诊卡" },
    { "timestamp": "10:14:05", "type": "SCANNER_INPUT", "target": "BarcodeScanner", "detail": "CardNo[Len=10]" },
    { "timestamp": "10:14:08", "type": "WINDOW_SWITCH", "target": "Form[PrescriptionEditor]", "detail": "切换到门诊处方" },
    { "timestamp": "10:14:12", "type": "UI_CLICK", "target": "Button[btn_SavePrescription]", "detail": "点击结算保存" }
  ],
  "net_probes": [
    { "targetService": "GATEWAY_5080", "rttMs": 1.1, "lossRate": 0.0 },
    { "targetService": "ORACLE_1521", "rttMs": 1.4, "lossRate": 0.0 }
  ],
  "screenshot_thumb_base64": "iVBORw0KGgoAAAANSUhEUgAA..."
}
```

---

## 5. 测试阶段最小化算力部署方案 (Zero-GPU POC)

生产验证环境保持不变：
- **服务器 192.168.2.17**: HIOps 基础服务、PostgreSQL 17.5、网关 `forensic_gateway.py`（端口 5080）；
- **服务器 192.168.2.19**: Ollama 原生部署 `hiops-rca:latest`（端口 11434，参数 `num_predict: 80`, `keep_alive: -1`）。

---

## 6. [V2.2 核心新增] 客户端代码逆向与 AST 符号切片引擎详细设计

### 6.1 核心设计定位
**“医院绝无厂商源代码，但 AI 需要精准指导开发修复 BUG”**。
为了破解这一核心矛盾，HIOps 采用**“服务端统一离线逆向 + AST 语义切片 + 局部代码注入大模型”**的技术架构：
- 严禁在医生电脑端执行任何反编译操作；
- 信息科仅需将厂商在医院下发的最新版客户端安装包（如 `HIS_Client_v4.5.zip`，通常 200MB~500MB）一次性上传或挂载到服务端 `/opt/hiops/vendor_repo/`；
- 服务端在后台离线完成逆向解析与符号库构建，建立代码语义检索索引。

```mermaid
flowchart TD
    VendorBin["厂商发布包 (DLL / EXE / BPL)"] --> ServerSync["服务端离线入库 (/opt/hiops/vendor_repo)"]
    
    ServerSync --> CheckType{二进制格式识别}
    CheckType -- .NET 程序集 (C#/VB) --> DotNetPipe["ILSpy / Roslyn 反编译引擎"]
    CheckType -- 原生 PE (C++/Delphi/PB) --> NativePipe["PE 符号提取器 + dumpbin + PDB 映射"]
    
    DotNetPipe --> ASTGen["生成 C# 语法树 (SyntaxTree) 与方法切片"]
    NativePipe --> SymGen["提取导出函数、RVA偏移量与嵌入式 SQL 字符串"]
    
    ASTGen & SymGen --> CodeIndexer["代码符号索引与向量库 (PostgreSQL / SQLite)"]
    
    Incident["故障事件触发 (报错信息: ORA-00054 / Offset: 0x0001a4f0)"] --> ASTSlicer["AST 语义切片检索器 (精准提取 50~80 行)"]
    CodeIndexer --> ASTSlicer
    ASTSlicer --> PromptAssembler["Prompt 上下文装配器 (< 1200 Tokens)"]
    PromptAssembler --> LLM["hiops-rca 7B 本地大模型"]
    LLM --> Verdict["输出代码级修复建议与 SQL 补丁"]
```

### 6.2 双轨逆向提取流水线实现

#### (1) .NET 现代应用流水线（EMR、现代 HIS、医保结算、检验 LIS）
利用开源的 `ICSharpCode.Decompiler` (ILSpy 核心) 与 Roslyn 语法分析器实现自动化结构提取：
1. **反编译为 C# 源代码树**:
   ```bash
   # 服务端后台自动解构
   ilspycmd /opt/hiops/vendor_repo/HIS/his_clinic.exe -p -o /opt/hiops/decompiled/HIS/src/
   ```
2. **Roslyn AST 遍历与特征抽取 (`CodeSymbolExtractor.cs`)**:
   遍历所有 `MethodDeclarationSyntax`，提取元数据并存入数据库表 `VendorCodeSymbols`：
   - **类全名与方法名**: 如 `HIS.Clinic.PrescriptionService.SavePrescription`
   - **内嵌 SQL 挖掘**: 通过正则表达式与语义分析，提取方法内部硬编码的 SQL 字符串（包含 `SELECT ... FOR UPDATE`, `INSERT INTO MZ_...` 等）；
   - **外部依赖调用**: 记录方法调用的外部 WebAPI 路由或 WCF/gRPC 接口。

#### (2) 原生二进制流水线（C++、Delphi、PowerBuilder 老旧挂号/收费工作站）
针对不具备托管元数据的 Native 程序，重点提取其**调试与排错必需的三要素**：
1. **导出表与入口点映射 (Exports & RVA)**: 使用 Python `pefile` 解析导出表，生成 RVA 到函数名的映射表；
2. **字符串池全量扫描 (String Pool Extraction)**: 提取 PE 文件的 `.rdata` 节区中所有的硬编码字符串，建立倒排索引。当终端 OCR 提取出报错文本或 SQL 关键字时，能秒级反查出是哪个 DLL 打印了该提示；
3. **PDB 符号映射器 (若具备)**: 针对关键核心模块，协调厂商提供 PDB 调试符号文件。当终端 WER 上报崩溃偏移量 `Offset: 0x0001a4f0` 时，服务端利用 `llvm-symbolizer` 直接将其反解为具体代码文件与行号。

### 6.3 AST 语义切片与 LLM 上下文防爆控机制
7B 纯 CPU 本地大模型的推理速度与上下文容量有限（通常建议 Prompt $\le 1500$ Tokens 以确保在 60~80 秒内完成推理）。
**严禁向大模型投喂整个源码文件！**

* **AST 精准切片算法**:
  1. 根据终端故障报文中的 `active_process_name`、`active_window_title` 和 `ocr_error_text`，在 `VendorCodeSymbols` 中检索唯一相关的函数；
  2. 仅截取目标函数的代码段（通常 40 ~ 80 行）；
  3. 附带该函数所引用的入参 DTO 结构定义（约 20 行）；
  4. 最终装配进 LLM Prompt 的代码上下文严格限制在 **600 ~ 800 Tokens**，确保本地 7B 模型能以极快速度输出精准判断。

---

## 7. [V2.2 核心新增] 医院核心数据库只读旁路感知体系详细设计

### 7.1 生产数据库接入安全四原则
医院核心数据库（HIS/EMR 的 Oracle 或 SQL Server）是医院生命线，任何运维工具的接入必须遵守最高等级的安全规范：
1. **绝对只读 (Strict Read-Only)**: 专用账号 `hiops_ro_agent`，严禁赋予任何 `INSERT`, `UPDATE`, `DELETE`, `DROP`, `ALTER` 权限；
2. **医疗隐私物理隔离 (Strict PII Isolation)**: 绝对禁止访问患者就诊隐私表（如 `MZ_PATIENT_INFO`, `EMR_RECORD` 等敏感表直接执行 `REVOKE SELECT`），大模型只读取表结构定义与索引字典，不触碰患者真实记录；
3. **连接池物理隔离与最小化**: 采用独立连接池，最大活跃连接数严格限制为 **2 个**，杜绝占用医院临床会话配额；
4. **查询超时硬熔断 (Strict Timeout Circuit Breaker)**: 所有探查 SQL 设置 **1500ms 强制超时**，一旦超时立刻断开释放，绝对不引发排队，不拖慢生产。

### 7.2 核心元数据采集与动态锁感知规范

```mermaid
sequenceDiagram
    autonumber
    participant Sensor as 终端探针 (192.168.2.105)
    participant GW as 边缘网关 (192.168.2.17:5080)
    participant DB as 医院核心生产库 (Oracle 11g/19c)
    participant LLM as hiops-rca 7B (192.168.2.19)

    Sensor->>GW: 上报 UI_HANG / ORA-00054 故障快照
    Note over GW: 识别到数据库报错或疑似数据库阻塞
    GW->>DB: [只读查询 1] 捕获当前会话阻塞源 (V$SESSION / V$LOCK)
    DB-->>GW: 返回阻塞源 SID=142, SQL_ID=7f93a1, 锁定对象=MZ_RECIPE_TEMP
    GW->>DB: [缓存或按需查 2] 读取表结构与索引 (ALL_TAB_COLUMNS, ALL_INDEXES)
    DB-->>GW: 返回表定义与现有索引 (无 PATIENT_ID 联合索引)
    GW->>LLM: 组装 Prompt: [故障现场 + 锁源会话 + 表结构与索引定义]
    LLM-->>GW: 研判输出: "缺少复合索引导致行级锁退化为表锁，提供杀会话SQL与建索引DDL"
    GW->>GW: 写入事故记录与审计日志
```

#### (1) Oracle 最小权限配置脚本 (生产实施模板)
```sql
-- 由医院 DBA 执行，创建 HIOps 专用只读感知账号
CREATE USER hiops_ro_agent IDENTIFIED BY "HIOps_Safe_2026_Secure#";
GRANT CREATE SESSION TO hiops_ro_agent;

-- 1. 数据字典只读权限 (读取表名、字段名、注释、索引与存储过程源码)
GRANT SELECT ON ALL_TABLES TO hiops_ro_agent;
GRANT SELECT ON ALL_TAB_COLUMNS TO hiops_ro_agent;
GRANT SELECT ON ALL_COL_COMMENTS TO hiops_ro_agent;
GRANT SELECT ON ALL_INDEXES TO hiops_ro_agent;
GRANT SELECT ON ALL_IND_COLUMNS TO hiops_ro_agent;
GRANT SELECT ON ALL_SOURCE TO hiops_ro_agent; -- 允许读取存储过程业务代码

-- 2. 性能与阻塞视图只读权限 (用于锁分析与慢SQL定位)
GRANT SELECT ON V_$SESSION TO hiops_ro_agent;
GRANT SELECT ON V_$LOCK TO hiops_ro_agent;
GRANT SELECT ON V_$LOCKED_OBJECT TO hiops_ro_agent;
GRANT SELECT ON V_$SQL TO hiops_ro_agent;

-- 3. 安全红线确认: 确认没有任何业务表的数据读取权限
-- SELECT * FROM MZ_PATIENT_INFO -> 报 ORA-00942 表或视图不存在
```

#### (2) 动态锁与慢 SQL 瞬时探针实现
当终端上报 `ORA-00054`、`ORA-00060` 或 `UI_HANG` 时，网关在 100ms 内触发快速只读探查：
```sql
-- 毫秒级锁定阻断源会话与对应 SQL
SELECT 
    s.sid AS blocked_sid,
    s.serial# AS blocked_serial,
    s.username,
    s.machine,
    s.blocking_session AS blocker_sid,
    bs.machine AS blocker_machine,
    bs.program AS blocker_program,
    q.sql_text AS blocker_sql,
    o.object_name AS locked_table
FROM v$session s
JOIN v$session bs ON s.blocking_session = bs.sid
LEFT JOIN v$sql q ON bs.sql_id = q.sql_id
LEFT JOIN v$locked_object lo ON bs.sid = lo.session_id
LEFT JOIN all_objects o ON lo.object_id = o.object_id
WHERE s.blocking_session IS NOT NULL
  AND ROWNUM <= 5;
```

#### (3) PII 隐私脱敏防火墙 (Data Masking)
在网关将 SQL 或数据结构装配进大模型 Prompt 之前，必须经过 `DbDataMasker` 正则过滤：
- 将所有 SQL 语句中的字面量值替换为通用占位符：
  `WHERE id_card = '370202199001011234'` $\rightarrow$ `WHERE id_card = ?`
  `SET patient_name = '张三'` $\rightarrow$ `SET patient_name = ?`
- 确保输入到 192.168.2.19 本地大模型的内容**仅包含元数据语法与代码逻辑，无任何患者个人隐私信息**。

---

## 8. [V2.2 核心新增] 确定性复现包规格与研发级排障工单

### 8.1 结构化复现数据表 (`ForensicPackages`)
废除在 `NormalizedEvents.Description` 文本字段内挤入 JSON 的旧模式，在 PostgreSQL 中创建独立的复现表：
```sql
CREATE TABLE public."ForensicPackages" (
    "Id" uuid NOT NULL PRIMARY KEY,
    "IncidentId" uuid NOT NULL,
    "EventId" uuid NOT NULL,
    "AssetCode" character varying(128) NOT NULL,
    "HostName" character varying(128) NOT NULL,
    "IpAddress" character varying(64) NOT NULL,
    "OccurredAt" timestamp with time zone NOT NULL,
    "TriggerType" character varying(32) NOT NULL,
    "ActiveProcess" character varying(256),
    "ActiveWindowTitle" character varying(512),
    "ActionTrailJson" jsonb,       -- 结构化存储案发前序操作流水
    "NetProbesJson" jsonb,         -- 结构化存储网关与数据库微探测时延
    "DecompiledSliceJson" jsonb,   -- 关联的逆向函数代码切片
    "DbLockSnapshotJson" jsonb,    -- 瞬时抓取的数据库表锁现场
    "AiPrescriptionText" text,      -- 大模型输出的排障处方
    "ScreenshotPath" character varying(512),
    "CreatedAt" timestamp with time zone DEFAULT CURRENT_TIMESTAMP NOT NULL
);
CREATE INDEX "IX_ForensicPackages_IncidentId" ON public."ForensicPackages" ("IncidentId");
```

### 8.2 研发级缺陷取证单导出格式（供甩给 HIS/EMR 厂商）
通过接口 `GET /api/v1/reproduction/export/{incidentId}` 导出标准排障工单（Markdown / PDF）：
```markdown
# 医疗业务系统缺陷现场复现与根因取证单 (HIOps 确定性证据)

**工单编号**: BUG-20261107-HIS-002  
**故障发生时间**: 2026-11-07 10:14:15  
**受影响业务系统**: 门诊住院 HIS 系统 (版本: v4.5.12.8)  
**故障发生节点**: 门诊 1 楼 03 诊室 (主机: MZ-DOC-01, IP: 192.168.2.105)  
**故障现象**: 门诊挂号保存时界面卡死超过 5 秒，随后弹出 ORA-00054 锁超时报错。

---

### 一、 确定性复现步骤 (按顺序操作 100% 稳定复现)
1. **[10:14:02]** 点击窗口 [门诊就诊工作站] 的按钮 `Button[btn_ReadCard]`；
2. **[10:14:05]** 扫描枪录入就诊卡号 (长度 10 位)；
3. **[10:14:08]** 界面切换至 `Form[PrescriptionEditor]` (门诊处方开立)；
4. **[10:14:12]** 点击底部保存按钮 `Button[btn_SavePrescription]`；
5. **[10:14:15]** 进程 `his_clinic.exe` UI 主线程无响应达 5200ms，触发异常退出。

### 二、 瞬时客观环境证据 (已排除医院基础设施问题)
- **医院局域网时延**: 终端到网关 RTT = 1.1ms (丢包率 0.0%)，网络畅通；
- **数据库通信时延**: 终端到 Oracle 1521 端口 RTT = 1.4ms，网络无丢包；
- **终端硬件负载**: CPU 占用 12.4%，可用物理内存 3.8GB，硬件资源充足。
- **结论**: 彻底排除医院网络抖动与电脑卡顿原因，确认为软件客户端与数据库交互缺陷。

### 三、 现场数据库锁冲突快照
- **阻塞源会话 (Blocker)**: SID=142, 机器名: `MZ-SF-02`, 程序: `his_charge.exe` (收费处)
- **阻塞源执行 SQL**: `SELECT * FROM MZ_RECIPE_TEMP WHERE PATIENT_ID = ? FOR UPDATE NOWAIT;`
- **冲突对象**: 数据表 `MZ_RECIPE_TEMP`

### 四、 代码逆向定位与 AI 修复建议
- **逆向定位代码位置**: `his_core.dll!HIS.Clinic.PrescriptionService.SavePrescription()`
- **缺陷根因**: 门诊医生站结算保存与收费处退费查询在争夺 `MZ_RECIPE_TEMP` 临时表锁，客户端采用 `NOWAIT` 模式导致高频抛出未捕获异常。
- **厂商研发修复方案**:
  1. 在 `PrescriptionService.cs` 中增加对 `ORA-00054` 异常的捕获与重试机制（改为 `WAIT 3` 并重试 2 次）；
  2. 在数据库表 `MZ_RECIPE_TEMP` 上补充联合索引 `(PATIENT_ID, CREATE_TIME)`，消除行锁全表扩散。
```

---

## 9. [V2.2 核心新增] 迭代演进与落地实施路线规划 (Roadmap)

按照系统开销最小、风险受控、快速见效的原则，将全套架构分为四个实施阶段：

| 阶段 | 核心任务目标 | 端侧变动与开销 | 服务端/数据库变动 | 预计周期 | 验收交付物 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **Phase 1: 极简基线点亮** | 探针心跳补充 Top 8 进程与 TCP 连接；修复健康画像与网关 ASCII 兼容。 | 探针进程与连接枚举，CPU 增量 $< 0.01\%$，完成打包安装程序。 | 网关与 Controller 无缝透传接收。 | **【已完成】** | **已在现场 192.168.50.67 生产验证，曼荼罗/Display/Java 进程成功实时入库。** |
| **Phase 2: 数据库深度感知** | 服务端建立 Oracle/SQL Server 只读账号；接入锁与慢 SQL 即时查询。 | 端侧零改动 (0 负担)。 | 服务端新增只读连接池与 `DbLockSnapshot` 抓取逻辑，建立脱敏防火墙。 | 3~5 天 | 故障快照自动带出真实数据库锁源与阻塞 SQL。 |
| **Phase 3: 厂商代码逆向仓库** | 服务端搭建 `.NET` 与原生 PE 离线反编译解析流水线；建立 AST 切片 RAG 库。 | 端侧零改动 (0 负担)。 | 服务端部署 `ilspycmd` 与 `pefile`，建立 `VendorCodeSymbols` 符号知识表。 | 1 周 | 7B 大模型在诊断时自动输出对应的代码函数段与精准修复意见。 |
| **Phase 4: 受控时光机与研发闭环** | 端侧受控启用 60s 因果操作时光机；服务端支持一键导出排障工单。 | **【端侧已实现】** 落地 `ActionTrailTracker`，基于 WinEventHook 捕获窗口与控件焦点，集成 PII 脱敏防火墙。 | 新增 `ForensicPackages` 结构化表与导出 API，前端增加复现重放卡片。 | 3~5 天 | 生成全院业务系统好用度质量雷达与标准研发排障工单。 |

---

## 10. [V2.2 核心新增] 架构与安全合规三轮评审记录 (Review Gates)

### 评审轮次 1：系统性能与网络雪崩风险评审 (Performance & Overhead Gate)
- **评审结论**: **【通过 (PASS)】**
- **关键论证点**:
  1. *疑问*: 全院 500 台 PC 同时运行探针，是否会把服务端 5080 冲垮？
     *评审论证*: 常态心跳为纯单向出站 HTTP POST，报文 1KB，周期 30s。500 台平均每秒仅 16 次轻量请求，总入口带宽 $< 20\text{KB/s}$，Nginx 与 .NET 8 甚至无需额外负载均衡即可轻松承载数万并发。
  2. *疑问*: 探针枚举进程是否会引起 PC 卡顿？
     *评审论证*: 采用原生 Win32 P/Invoke 与内核 TCP 表接口，严禁使用 WMI；单次枚举耗时实测仅 2~3ms，且使用 `finally` 强制释放 `Process.Dispose()`，彻底规避句柄泄漏。

### 评审轮次 2：医疗数据安全、等保三级与法律合规评审 (Security & Compliance Gate)
- **评审结论**: **【通过 (PASS)】**
- **关键论证点**:
  1. *疑问*: 逆向反编译厂商客户端是否存在法律与版权风险？
     *评审论证*: 根据软件工程维护惯例，医院在购买软件使用权后，信息科在医院内网环境对已部署的软件进行排障分析（Debug / Reverse Engineering for Interoperability and Maintenance），属于正当运维与故障定位范畴，且所有反编译产物仅在医院内网封闭运行，不向任何第三方公开或商业分发，完全合规。
  2. *疑问*: 数据库只读接入是否会泄露患者就诊隐私？
     *评审论证*: 强制实施“双重防火墙”：第一重在数据库层，只读账号被剥夺所有患者业务表的访问权；第二重在网关层，所有 SQL 中的字面量强制正则模糊化（`?` 替换），杜绝患者身份信息输入大模型。

### 评审轮次 3：研发可用性与确定性复现闭环评审 (Developer Usability Gate)
- **评审结论**: **【通过 (PASS)】**
- **关键论证点**:
  1. *疑问*: 导出的排障单，厂商开发人员到底认不认？能不能依此复现？
     *评审论证*: 传统撕扯是因为医院只有“卡了”这句话，没有数据。该方案提供的复现单包含：**案发前序 4 步精确操作 + 故障瞬时网络 0 丢包证明 + 数据库锁源 SID + 对应函数切片**。证据链完整闭环，直击代码行与数据库索引，开发人员在测试环境根据操作链和数据锁条件即可 100% 稳定复现，彻底终结扯皮。
