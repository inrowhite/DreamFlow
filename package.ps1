$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $target = Join-Path $PWD "artifacts/DreamFlow-$version-win-x64"
    if (Test-Path -LiteralPath "$target.zip") {
        throw '已存在同版本 ZIP，请从独立新副本打包，保留原包。'
    }
    $stage = Join-Path $PWD "artifacts/$([guid]::NewGuid().ToString('N'))/DreamFlow-$version-win-x64"
    npm.cmd --prefix Web run build
    if ($LASTEXITCODE) { throw '前端构建失败' }
    dotnet publish Desktop -c Release --self-contained true -p:RestoreLockedMode=true -p:NuGetAudit=false -p:UseSharedCompilation=false -o $stage
    if ($LASTEXITCODE) { throw '发布失败' }
    Copy-Item -LiteralPath 'portable.md','LICENSE','THIRD-PARTY-NOTICES.md' -Destination $stage
    Copy-Item -LiteralPath 'licenses' -Destination $stage -Recurse
    $report = Join-Path (Split-Path $stage) 'smoke.log'
    $errors = Join-Path (Split-Path $stage) 'smoke-errors.log'
    $process = Start-Process -FilePath "$stage/DreamFlow.exe" -ArgumentList '--smoke' -WindowStyle Hidden -Wait -PassThru -RedirectStandardOutput $report -RedirectStandardError $errors
    if ($process.ExitCode) {
        Get-Content $report -Tail 6
        Get-Content $errors -Tail 6
        throw "便携版启动验证失败，退出码 $($process.ExitCode)。详见 $report 和 $errors"
    }
    Write-Output "便携版启动验证通过，报告位于 $report"
    Compress-Archive -Path $stage -DestinationPath "$target.zip"
    Get-FileHash "$target.zip"
}
finally { Pop-Location }
