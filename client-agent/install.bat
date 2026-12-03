@echo off
setlocal EnableDelayedExpansion
cd /d "%~dp0"

:: 1. 创建日志目录并记录开始
if not exist "%ProgramData%\HIOps" mkdir "%ProgramData%\HIOps" >nul 2>&1
echo ======================================================== >> "%ProgramData%\HIOps\install.log"
echo [%DATE% %TIME%] [install.bat] 开始执行 HIOps 终端探针静默升级与部署... >> "%ProgramData%\HIOps\install.log"

:: 2. 彻底终止运行中的旧版本探针进程，释放文件锁
echo [%DATE% %TIME%] [install.bat] 正在停止运行中的探针进程... >> "%ProgramData%\HIOps\install.log"
taskkill /f /im HIOps.EndpointSensor.exe >nul 2>&1
taskkill /f /im HIOps-EndpointSensor-Setup.exe >nul 2>&1

:: 使用 ping 进行跨平台静默延时 (2秒)，避免 timeout 在非交互 Session 0 下报错
ping -n 3 127.0.0.1 >nul

:: 3. 准备目标安装目录与离线缓冲目录
set "TARGET_DIR=%ProgramFiles%\HIOps\Sensor"
if not exist "%TARGET_DIR%" mkdir "%TARGET_DIR%" >nul 2>&1
if not exist "%ProgramData%\HIOps\spool" mkdir "%ProgramData%\HIOps\spool" >nul 2>&1

:: 4. 拷贝最新二进制文件 (带 3 次重试保障，确保文件句柄释放完毕)
set "COPY_SUCCESS=0"
for /l %%i in (1,1,3) do (
    if "!COPY_SUCCESS!"=="0" (
        copy /Y "HIOps.EndpointSensor.exe" "%TARGET_DIR%\" >> "%ProgramData%\HIOps\install.log" 2>&1
        if not errorlevel 1 (
            set "COPY_SUCCESS=1"
        ) else (
            echo [%DATE% %TIME%] [install.bat] 第 %%i 次复制被占用，重试中... >> "%ProgramData%\HIOps\install.log"
            taskkill /f /im HIOps.EndpointSensor.exe >nul 2>&1
            ping -n 2 127.0.0.1 >nul
        )
    )
)

if "!COPY_SUCCESS!"=="0" (
    echo [%DATE% %TIME%] [install.bat] [错误] 复制 HIOps.EndpointSensor.exe 失败，文件可能被持续锁定！ >> "%ProgramData%\HIOps\install.log"
    exit /b 1
)

:: 5. 配置文件部署 (若目标机已有 config.ini 则保留既有地址，但自动剔除废弃模板 192.168.2.17:1521)
if exist "config.ini" (
    if not exist "%TARGET_DIR%\config.ini" (
        copy /Y "config.ini" "%TARGET_DIR%\" >> "%ProgramData%\HIOps\install.log" 2>&1
    ) else (
        powershell -NoProfile -Command "if (Test-Path '%TARGET_DIR%\config.ini') { (Get-Content '%TARGET_DIR%\config.ini') -replace ',?Oracle_DB:192\.168\.2\.17:1521,?', '' -replace '192\.168\.2\.17:1521,?', '' | Set-Content '%TARGET_DIR%\config.ini' -Encoding UTF8 }" >nul 2>&1
    )
    if not exist "%ProgramData%\HIOps\config.ini" (
        copy /Y "config.ini" "%ProgramData%\HIOps\" >> "%ProgramData%\HIOps\install.log" 2>&1
    ) else (
        powershell -NoProfile -Command "if (Test-Path '%ProgramData%\HIOps\config.ini') { (Get-Content '%ProgramData%\HIOps\config.ini') -replace ',?Oracle_DB:192\.168\.2\.17:1521,?', '' -replace '192\.168\.2\.17:1521,?', '' | Set-Content '%ProgramData%\HIOps\config.ini' -Encoding UTF8 }" >nul 2>&1
    )
)

:: 6. 注册高权限自启动任务计划
schtasks /create /tn "HIOps_Endpoint_Sensor" /tr "\"%TARGET_DIR%\HIOps.EndpointSensor.exe\"" /sc onlogon /rl highest /f >> "%ProgramData%\HIOps\install.log" 2>&1

:: 7. 立即在后台异步拉起新探针进程
start "" "%TARGET_DIR%\HIOps.EndpointSensor.exe"
echo [%DATE% %TIME%] [install.bat] 探针静默部署成功并已拉起。 >> "%ProgramData%\HIOps\install.log"
exit /b 0
