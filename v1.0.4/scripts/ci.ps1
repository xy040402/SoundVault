# 本地 CI（和 .github/workflows/ci.yml 跑同一套，方便没网/没 GitHub 时自检）
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\ci.ps1
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Push-Location $root

$fail = 0

function Step([string]$name, [scriptblock]$body) {
    Write-Host ""
    Write-Host "=== $name" -ForegroundColor Cyan

    try {
        & $body
        if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) { throw "退出码 $LASTEXITCODE" }
    }
    catch {
        Write-Host "✗ $name 失败：$_" -ForegroundColor Red
        $script:fail++
    }
}

Step "编译（Release）" { dotnet build "src\SoundVault.App\SoundVault.App.csproj" -c Release --nologo -v q }
Step "单测" { dotnet run --project "tests\SoundVault.Tests" -c Release --nologo }
Step "UI 硬指标" { python "tools\ui-audit\ui-audit.py"; if ($LASTEXITCODE -ne 0) { throw "硬门槛未过" } }

Write-Host ""
if ($fail -eq 0) {
    Write-Host "全部通过 ✓" -ForegroundColor Green
}
else {
    Write-Host "$fail 项失败" -ForegroundColor Red
}

Pop-Location
exit $fail
