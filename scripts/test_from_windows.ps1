$body = @{ username = 'admin'; password = 'Admin@123' } | ConvertTo-Json
$login = Invoke-RestMethod -Uri 'http://192.168.114.30:5080/api/v1/auth/login' -Method Post -Body $body -ContentType 'application/json'
$token = $login.data.token
Write-Host "Login OK, token length: $($token.Length)"

$headers = @{ Authorization = "Bearer $token" }
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$cov = Invoke-RestMethod -Uri 'http://192.168.114.30:5080/api/v1/dlp/coverage' -Method Get -Headers $headers
$sw.Stop()

Write-Host "Coverage API Success in $($sw.ElapsedMilliseconds) ms!"
Write-Host "Expected: $($cov.data.expected)"
Write-Host "Installed: $($cov.data.installed)"
Write-Host "Online: $($cov.data.online)"
Write-Host "CoveragePercent: $($cov.data.coveragePercent)%"
Write-Host "OfflineList Count: $($cov.data.offlineList.Count)"
