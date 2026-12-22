$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $target = Join-Path $PWD "artifacts/DreamFlow-$version-win-x64"
    $stage = Join-Path $PWD "artifacts/$([guid]::NewGuid().ToString('N'))/DreamFlow-$version-win-x64"
    npm.cmd --prefix Web run build
    if ($LASTEXITCODE) { throw '前端构建失败' }
    dotnet publish Desktop -c Release --self-contained true -p:RestoreLockedMode=true -o $stage
    if ($LASTEXITCODE) { throw '发布失败' }
    Copy-Item portable.md $stage
    $process = Start-Process -FilePath "$stage/DreamFlow.exe" -ArgumentList '--smoke' -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode) { throw '便携版启动验证失败' }
    Compress-Archive -Path $stage -DestinationPath "$target.zip" -Force
    Get-FileHash "$target.zip"
}
finally { Pop-Location }
