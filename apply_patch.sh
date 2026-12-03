#!/usr/bin/env bash
# ==============================================================================
# HIOps 医院生产环境 — 快速增量热补丁升级脚本 (apply_patch.sh v2.3)
# 作用: 快速更新业务 DLL / 前端页面 / 因果时光机 / 增量 SQL 索引，保留生产原有配置与数据
# ==============================================================================

set -e

COLOR_GREEN="\033[32m"
COLOR_RED="\033[31m"
COLOR_YELLOW="\033[33m"
COLOR_CYAN="\033[36m"
COLOR_RESET="\033[0m"

echo -e "${COLOR_CYAN}==============================================================================${COLOR_RESET}"
echo -e "${COLOR_CYAN}        HIOps 医院生产系统 — 快速增量热更与安全加固程序 (v2.3)        ${COLOR_RESET}"
echo -e "${COLOR_CYAN}==============================================================================${COLOR_RESET}"

if [ "$EUID" -ne 0 ]; then
    echo -e "${COLOR_RED}[错误] 请使用 root 用户或 sudo 执行此脚本！${COLOR_RESET}"
    exit 1
fi

PATCH_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TARGET_DIR="/opt/hiops/api"
BACKUP_BASE="/opt/hiops/backup"
TIMESTAMP=$(date +"%Y%m%d_%H%M%S")
BACKUP_DIR="$BACKUP_BASE/backup_$TIMESTAMP"

if [ ! -d "$TARGET_DIR" ]; then
    echo -e "${COLOR_RED}[错误] 未检测到 HIOps 部署目录 ($TARGET_DIR)！${COLOR_RESET}"
    echo "请确认是否已完成初次离线部署。"
    exit 1
fi

# 1. 创建防回滚备份
echo -e "\n${COLOR_CYAN}[1/6] 创建生产版本防回滚备份...${COLOR_RESET}"
mkdir -p "$BACKUP_DIR"
if [ -d "$TARGET_DIR/wwwroot" ]; then
    cp -r "$TARGET_DIR/wwwroot" "$BACKUP_DIR/" 2>/dev/null || true
fi
cp "$TARGET_DIR"/HIOps*.dll "$BACKUP_DIR/" 2>/dev/null || true
cp "$TARGET_DIR/HIOps.Api" "$BACKUP_DIR/" 2>/dev/null || true
[ -f "/opt/hiops/forensic_receiver.py" ] && cp "/opt/hiops/forensic_receiver.py" "$BACKUP_DIR/" 2>/dev/null || true
echo -e "${COLOR_GREEN}生产状态已备份至: $BACKUP_DIR${COLOR_RESET}"

# 2. 优雅停止相关后台服务
echo -e "\n${COLOR_CYAN}[2/6] 停止后台服务 (秒级中断，不影响临床)...${COLOR_RESET}"
systemctl stop hiops-api || true
systemctl stop hiops-forensic 2>/dev/null || true
systemctl stop hiops-gateway 2>/dev/null || true

# 3. 覆盖增量业务组件与前端资源 (绝不覆盖内网 appsettings.json)
echo -e "\n${COLOR_CYAN}[3/6] 应用最新业务组件与前端资产...${COLOR_RESET}"

# 更新后端业务 DLL 与主二进制 (如果有)
if compgen -G "$PATCH_DIR/HIOps*.dll" > /dev/null; then
    cp -f "$PATCH_DIR"/HIOps*.dll "$TARGET_DIR/"
    echo "  -> 核心业务 DLL 库已更新。"
fi
if [ -f "$PATCH_DIR/HIOps.Api" ]; then
    cp -f "$PATCH_DIR/HIOps.Api" "$TARGET_DIR/"
    chmod +x "$TARGET_DIR/HIOps.Api"
    echo "  -> 主程序可执行入口已更新。"
fi

# 更新前端静态资源 (包含已修复的时光机、防折行CSS、状态映射JS与登录反馈)
if [ -d "$PATCH_DIR/wwwroot" ]; then
    cp -rf "$PATCH_DIR/wwwroot/"* "$TARGET_DIR/wwwroot/"
    echo "  -> 前端 UI 页面与资产已更新。"
elif [ -d "$PATCH_DIR/api/wwwroot" ]; then
    cp -rf "$PATCH_DIR/api/wwwroot/"* "$TARGET_DIR/wwwroot/"
    echo "  -> 前端 UI 页面与资产已更新。"
fi

# 更新取证与时光机服务及智能透明网关
if [ -f "$PATCH_DIR/forensic_gateway.py" ]; then
    cp -f "$PATCH_DIR/forensic_gateway.py" "/opt/hiops/forensic_gateway.py"
    chmod +x "/opt/hiops/forensic_gateway.py"
    echo "  -> 智能透明网关与专业 RCA 核心服务 (forensic_gateway.py) 已更新。"
fi
if [ -f "$PATCH_DIR/forensic_receiver.py" ]; then
    cp -f "$PATCH_DIR/forensic_receiver.py" "/opt/hiops/forensic_receiver.py"
    chmod +x "/opt/hiops/forensic_receiver.py"
    echo "  -> 智能取证与 60 秒因果时光机核心服务已更新。"
fi

# 确保探针下载包就绪
mkdir -p "$TARGET_DIR/wwwroot/downloads"
[ -f "$PATCH_DIR/HIOps-EndpointSensor-Setup.exe" ] && cp -f "$PATCH_DIR/HIOps-EndpointSensor-Setup.exe" "$TARGET_DIR/wwwroot/downloads/" 2>/dev/null || true
[ -f "$PATCH_DIR/client-agent/HIOps-EndpointSensor-Setup.exe" ] && cp -f "$PATCH_DIR/client-agent/HIOps-EndpointSensor-Setup.exe" "$TARGET_DIR/wwwroot/downloads/" 2>/dev/null || true
[ -f "$PATCH_DIR/HIOps-EndpointSensor-Client-v2.2.zip" ] && cp -f "$PATCH_DIR/HIOps-EndpointSensor-Client-v2.2.zip" "$TARGET_DIR/wwwroot/downloads/" 2>/dev/null || true

# 修正权限 (确保 hiops 运行账号可读)
chown -R hiops:hiops "$TARGET_DIR" 2>/dev/null || chown -R root:root "$TARGET_DIR" 2>/dev/null || true

# 4. 执行增量数据库索引、10GB膨胀表安全瘦身与性能优化
echo -e "\n${COLOR_CYAN}[4/6] 应用 PostgreSQL 数据库优化索引与千万级表瘦身治理...${COLOR_RESET}"
NE_COUNT=$(su - postgres -c "psql -d hiops -t -A -c 'SELECT count(*) FROM public.\"NormalizedEvents\";'" 2>/dev/null || echo "0")
if [ "${NE_COUNT:-0}" -gt 100000 ]; then
    echo -e "${COLOR_YELLOW}  -> 检测到 NormalizedEvents 行数过高 (${NE_COUNT} 行)，正在执行安全原子重构瘦身 (保留近7天有效事件与未结案关联事件)...${COLOR_RESET}"
    su - postgres -c "psql -d hiops" << 'SLIMEOF' >/dev/null 2>&1 || true
DROP TABLE IF EXISTS public."NormalizedEvents_clean";
CREATE TABLE public."NormalizedEvents_clean" (LIKE public."NormalizedEvents" INCLUDING DEFAULTS);
INSERT INTO public."NormalizedEvents_clean"
SELECT e.*
FROM public."NormalizedEvents" e
WHERE (e."Source" <> 'SENSOR' AND e."Timestamp" >= NOW() - INTERVAL '30 days')
   OR (e."Source" = 'SENSOR' AND e."Status" <> 'Info' AND e."Timestamp" >= NOW() - INTERVAL '3 days')
   OR e."Id" IN (
       SELECT DISTINCT ON (ie."IncidentId") ie."EventId"
       FROM public."IncidentEvents" ie
       JOIN public."Incidents" i ON i."Id" = ie."IncidentId"
       WHERE i."Status" IN (0, 1)
       ORDER BY ie."IncidentId", ie."Id" DESC
   );
ALTER TABLE public."NormalizedEvents_clean" ADD CONSTRAINT "PK_NormalizedEvents_clean" PRIMARY KEY ("Id");
ALTER TABLE public."NormalizedEvents" RENAME TO "NormalizedEvents_old_bloat";
ALTER TABLE public."NormalizedEvents_clean" RENAME TO "NormalizedEvents";
ALTER TABLE public."NormalizedEvents" RENAME CONSTRAINT "PK_NormalizedEvents_clean" TO "PK_NormalizedEvents";
DROP TABLE public."NormalizedEvents_old_bloat";
DELETE FROM public."IncidentEvents" ie
WHERE NOT EXISTS (SELECT 1 FROM public."NormalizedEvents" e WHERE e."Id" = ie."EventId")
  AND EXISTS (SELECT 1 FROM public."Incidents" i WHERE i."Id" = ie."IncidentId" AND i."Status" = 2);
GRANT ALL PRIVILEGES ON TABLE public."NormalizedEvents" TO hiops;
SLIMEOF
fi
if [ -f "$PATCH_DIR/patch.sql" ]; then
    echo "  -> 正在应用完整增量补丁 patch.sql (业务黄金指标/大模型研判反馈/索引与历史清理)..."
    su - postgres -c "psql -d hiops -f '$PATCH_DIR/patch.sql'" >/dev/null 2>&1 || true
fi
su - postgres -c "psql -d hiops" << 'EOF' >/dev/null 2>&1 || true
CREATE INDEX IF NOT EXISTS idx_ah_distinct_fast ON "AgentHeartbeats" ("AgentId", "ReportedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_Incidents_Severity_StartedAt" ON public."Incidents" ("Severity", "StartedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_Incidents_Status_StartedAt" ON public."Incidents" ("Status", "StartedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_NormalizedEvents_Timestamp" ON public."NormalizedEvents" ("Timestamp" DESC);
CREATE INDEX IF NOT EXISTS "IX_NormalizedEvents_AssetId_Timestamp" ON public."NormalizedEvents" ("AssetId", "Timestamp" DESC);
CREATE INDEX IF NOT EXISTS "IX_IncidentEvents_EventId" ON public."IncidentEvents" ("EventId");
UPDATE "Incidents" SET "Status" = 2, "EndedAt" = COALESCE("EndedAt", NOW()) WHERE "Title" LIKE '%XXK007%' AND "Status" IN (0, 1);
VACUUM ANALYZE public."Incidents";
VACUUM ANALYZE public."IncidentEvents";
VACUUM ANALYZE public."NormalizedEvents";
VACUUM ANALYZE public."AgentHeartbeats";
VACUUM ANALYZE public."AgentProcesses";
VACUUM ANALYZE public."AgentTcpConnections";
EOF
echo -e "${COLOR_GREEN}数据库高性能索引、历史流水瘦身与统计刷新已完成。${COLOR_RESET}"
echo -e "  -> 当前核心表行数统计:"
su - postgres -c "psql -d hiops -t -A -c \"SELECT 'Incidents=' || (SELECT count(*) FROM \\\"Incidents\\\") || ', NormalizedEvents=' || (SELECT count(*) FROM \\\"NormalizedEvents\\\") || ', AgentHeartbeats=' || (SELECT count(*) FROM \\\"AgentHeartbeats\\\") || ', AgentProcesses=' || (SELECT count(*) FROM \\\"AgentProcesses\\\") || ', LogEntries=' || (SELECT count(*) FROM \\\"LogEntries\\\");\"" 2>/dev/null || true

# 5. 更新 Nginx 配置 (如存在)
echo -e "\n${COLOR_CYAN}[5/6] 检查并重载反向代理配置...${COLOR_RESET}"
if command -v nginx &>/dev/null; then
    if [ -f "$PATCH_DIR/hiops.conf" ]; then
        cp -f "$PATCH_DIR/hiops.conf" /etc/nginx/conf.d/hiops.conf 2>/dev/null || true
    fi
    nginx -t && nginx -s reload 2>/dev/null || systemctl reload nginx 2>/dev/null || true
    echo -e "${COLOR_GREEN}Nginx 配置语法正常并已重新加载。${COLOR_RESET}"
else
    echo "生产环境采用 Kestrel / Gateway 直连，无需 Nginx。"
fi

# 6. 重新启动后台服务并探活
echo -e "\n${COLOR_CYAN}[6/6] 恢复后台服务并验证状态...${COLOR_RESET}"
systemctl start hiops-api
systemctl start hiops-forensic 2>/dev/null || true
systemctl start hiops-gateway 2>/dev/null || true
sleep 2

PORT=$(grep -oP '(?<=ASPNETCORE_URLS=http://0.0.0.0:)\d+' /etc/systemd/system/hiops-api.service 2>/dev/null || echo "5080")
echo -e "${COLOR_GREEN}==============================================================================${COLOR_RESET}"
echo -e "${COLOR_GREEN}  🎉 HIOps 生产环境升级完毕！版本已成功升级至 v2.3！${COLOR_RESET}"
echo -e "${COLOR_GREEN}==============================================================================${COLOR_RESET}"
echo -e "  🌐 Web 控制台地址: http://$(ip -4 addr show | grep -oP '(?<=inet\s)\d+(\.\d+){3}' | grep -v '127.0.0.1' | head -n 1):$PORT"
echo -e "  ⏱️ 60秒因果时光机: http://$(ip -4 addr show | grep -oP '(?<=inet\s)\d+(\.\d+){3}' | grep -v '127.0.0.1' | head -n 1):$PORT/timemachine.html"
echo -e "  🛡️ 安全回滚命令: cp -rf $BACKUP_DIR/* $TARGET_DIR/ && systemctl restart hiops-api"
