@echo off
chcp 936 >nul
setlocal EnableDelayedExpansion
title HIOps 终端看护探针 — 一键链路诊断排查工具
color 0F

echo ==============================================================================
echo       HIOps 医院智能信息运维平台 (Endpoint Sensor) — 链路与状态诊断工具
echo ==============================================================================
echo 当前计算机名: %COMPUTERNAME%
echo 当前系统时间: %DATE% %TIME%
echo.

set FAIL_COUNT=0

:: 1. 管理员权限检查
echo [1/6] 检查当前运行权限...
net session >nul 2>&1
if %errorlevel% == 0 (
    echo       [通过] 已具备本地管理员权限。
) else (
    echo       [提示] 当前为标准用户模式，探针将以用户级自愈模式运行于 LocalAppData。
)

:: 2. 检查 .NET Framework 运行时
echo.
echo [2/6] 检查 .NET Framework 运行时版本...
reg query "HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" /v Release >nul 2>&1
if %errorlevel% == 0 (
    for /f "tokens=3" %%a in ('reg query "HKLM\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full" /v Release 2^>nul') do set /a REL=%%a
    echo       当前 .NET 4.x Release 版本号: !REL!
    if !REL! GEQ 394802 (
        echo       [通过] 符合 .NET Framework 4.6.2 / 4.7 / 4.8 运行要求。
    ) else (
        echo       [警告] .NET Framework 版本低于 4.6 (Release: !REL!)，建议升级 .NET 4.8。
        set /a FAIL_COUNT+=1
    )
) else (
    echo       [失败] 未检测到 .NET Framework 4.0+ 运行时。
    set /a FAIL_COUNT+=1
)

:: 3. 检查探针安装目录 (兼容 Program Files 与 LocalAppData)
echo.
echo [3/6] 检查探针核心文件与安装目录...
set "SENSOR_EXE="
if exist "%ProgramFiles%\HIOps\Sensor\HIOps.EndpointSensor.exe" (
    set "SENSOR_EXE=%ProgramFiles%\HIOps\Sensor\HIOps.EndpointSensor.exe"
) else if exist "%LOCALAPPDATA%\HIOps\Sensor\HIOps.EndpointSensor.exe" (
    set "SENSOR_EXE=%LOCALAPPDATA%\HIOps\Sensor\HIOps.EndpointSensor.exe"
)
if defined SENSOR_EXE (
    for %%F in ("%SENSOR_EXE%") do echo       [通过] 已就绪: %%F (大小: %%~zF 字节)
) else (
    echo       [失败] 未在 Program Files 或 LocalAppData 下找到 HIOps.EndpointSensor.exe。
    set /a FAIL_COUNT+=1
)

:: 4. 检查开机自启动项 (计划任务或 HKCU Run)
echo.
echo [4/6] 检查开机自启动注册状态...
schtasks /query /tn "HIOps_Endpoint_Sensor" >nul 2>&1
if %errorlevel% == 0 (
    echo       [通过] 计划任务 HIOps_Endpoint_Sensor 已注册。
) else (
    reg query "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "HIOps_Endpoint_Sensor" >nul 2>&1
    if !errorlevel! == 0 (
        echo       [通过] 当前用户注册表开机自启动项已注册。
    ) else (
        echo       [警告] 未检测到开机自启动注册，请运行安装程序初始化。
        set /a FAIL_COUNT+=1
    )
)

:: 5. 检查探针进程运行状态
echo.
echo [5/6] 检查探针后台守护进程 (HIOps.EndpointSensor.exe)...
tasklist /fi "imagename eq HIOps.EndpointSensor.exe" | find /i "HIOps.EndpointSensor.exe" >nul 2>&1
if %errorlevel% == 0 (
    echo       [通过] 探针正在后台稳定运行中。
) else (
    echo       [提示] 当前未运行，正在尝试自动拉起...
    if defined SENSOR_EXE (
        start "" "%SENSOR_EXE%"
        ping -n 3 127.0.0.1 >nul
        tasklist /fi "imagename eq HIOps.EndpointSensor.exe" | find /i "HIOps.EndpointSensor.exe" >nul 2>&1
        if !errorlevel! == 0 (
            echo       [通过] 探针拉起成功。
        ) else (
            echo       [失败] 探针无法拉起，请检查权限或杀软拦截记录。
            set /a FAIL_COUNT+=1
        )
    )
)

:: 6. 检查到 HIOps 网关端口连通性 (192.168.2.17:5080)
echo.
echo [6/6] 检查到 HIOps 中心网关链路连通性 (192.168.2.17:5080)...
powershell -NoProfile -Command "try { $r = Invoke-WebRequest -Uri 'http://192.168.2.17:5080/api/health' -TimeoutSec 4 -UseBasicParsing; if ($r.StatusCode -eq 200) { exit 0 } else { exit 1 } } catch { exit 1 }" >nul 2>&1
if %errorlevel% == 0 (
    echo       [通过] HIOps 中心网关 API 连通正常 (HTTP 200 OK)。
) else (
    echo       [提示] 当前网络未直连 192.168.2.17:5080 (若在院内请排查防火墙/路由)。
)

echo.
echo ==============================================================================
echo 最近安装运行日志 (install.log):
echo ==============================================================================
if exist "%ProgramData%\HIOps\install.log" (
    powershell -NoProfile -Command "Get-Content '%ProgramData%\HIOps\install.log' | Select-Object -Last 12"
) else if exist "%temp%\hiops_install.log" (
    powershell -NoProfile -Command "Get-Content '%temp%\hiops_install.log' | Select-Object -Last 12"
) else (
    echo [无日志] 尚未生成 install.log。
)

echo.
echo ==============================================================================
if %FAIL_COUNT% == 0 (
    color 0A
    echo [诊断结论] 终端环境与 HIOps 探针状态健康，全部通过检查！
) else (
    color 0C
    echo [诊断结论] 发现 %FAIL_COUNT% 项异常，请根据上方提示核查处理。
)
echo ==============================================================================
echo 按任意键关闭窗口...
pause >nul