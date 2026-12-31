#requires -Version 7.0
param([string]$VerifyOnly)
$ErrorActionPreference = 'Stop'

# 通过 Windows 的窗口和菜单验证普通启动，只操作本次启动的独立进程。
function Test-DreamFlowPortable([string]$Folder, [string]$OutputRoot) {
    Add-Type -AssemblyName UIAutomationTypes,UIAutomationClient
    if (-not ('DreamFlowWindow' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class DreamFlowWindow {
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr window, bool revert);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")] static extern uint GetMenuItemID(IntPtr menu, int position);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetMenuString(IntPtr menu, uint position, StringBuilder text, int size, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr command, IntPtr source);

    public static bool Quit(IntPtr window, uint pid) {
        uint owner;
        if (GetWindowThreadProcessId(window, out owner) == 0 || owner != pid) return false;
        IntPtr menu = GetSystemMenu(window, false);
        for (int i=0; i<GetMenuItemCount(menu); i++) {
            var text = new StringBuilder(128);
            GetMenuString(menu, (uint)i, text, text.Capacity, 0x400);
            if (text.ToString() != "完全退出 DreamFlow") continue;
            uint item = GetMenuItemID(menu, i);
            return item > 0 && item < 0xf000 && GetWindowThreadProcessId(window, out owner) != 0 &&
                owner == pid && PostMessage(window, 0x112, (IntPtr)item, IntPtr.Zero);
        }
        return false;
    }
}
'@
    }
    $exe = Join-Path $Folder 'DreamFlow.exe'
    if (!(Test-Path -LiteralPath "$Folder/wwwroot/index.html") -or !(Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw '请指定包含完整程序和 Web 界面的解压目录。'
    }
    $assembly = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead("$Folder/DreamFlow.dll"))
    try {
        $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($assembly)
        $entries = @(
            foreach ($type in $reader.TypeDefinitions) { $reader.GetString($reader.GetTypeDefinition($type).Name) }
            foreach ($resource in $reader.ManifestResources) { $reader.GetString($reader.GetManifestResource($resource).Name) }
        )
        if ($entries -match 'Smoke|RegenerationProbe|MockDirectory') { throw '便携宿主仍包含测试类型或验证脚本。' }
    }
    finally { $assembly.Dispose() }
    $library = Join-Path $OutputRoot 'test-data'
    New-Item -ItemType Directory -Path $library | Out-Null
    $previous = $env:DREAMFLOW_DATA
    try {
        $env:DREAMFLOW_DATA = $library
        # 此处验收可交互的桌面主窗口。隐藏启动会让系统辅助功能树无法定位 WebView2。
        $process = Start-Process -FilePath $exe -WorkingDirectory $Folder -WindowStyle Normal -PassThru
    }
    finally { $env:DREAMFLOW_DATA = $previous }
    $report = Join-Path $OutputRoot 'startup.log'
    try {
        "PASS portable metadata, pid=$($process.Id) arguments=0" | Set-Content -LiteralPath $report
        $ready = $false
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $scope = [System.Windows.Automation.TreeScope]::Descendants
        $name = [System.Windows.Automation.AutomationElement]::NameProperty
        $create = [System.Windows.Automation.PropertyCondition]::new($name,'创建第一个世界')
        $clock = [System.Windows.Automation.PropertyCondition]::new($name,'后台未运行，查看状态')
        while ($watch.Elapsed.TotalSeconds -lt 60) {
            Start-Sleep -Milliseconds 300
            $process.Refresh()
            if ($process.HasExited) { throw "便携程序提前退出，退出码 $($process.ExitCode)" }
            $handle = $process.MainWindowHandle
            if ($handle -eq [IntPtr]::Zero) { continue }
            try {
                $window = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
                if (!$window -or $window.Current.ProcessId -ne $process.Id -or $window.Current.Name -ne 'DreamFlow') { continue }
                $button = $window.FindFirst($scope,$create)
                $status = $window.FindFirst($scope,$clock)
                if ($button -and $status -and $button.Current.IsEnabled -and $status.Current.IsEnabled) {
                    $ready = $true
                    break
                }
            }
            catch [System.Windows.Automation.ElementNotAvailableException] { continue }
        }
        if (!$ready -or !(Test-Path -LiteralPath "$library/Database/dreamflow.db") -or
            !(Test-Path -LiteralPath "$library/Browser" -PathType Container)) {
            throw '未能同时确认空库入口、后台状态和独立数据目录。'
        }
        "PASS WebView2 UI Automation, first world, no active branch, isolated database and browser, elapsedMs=$($watch.ElapsedMilliseconds)" | Add-Content -LiteralPath $report
        $process.Refresh()
        if ($process.HasExited -or $process.MainWindowHandle -ne $handle -or
            ![DreamFlowWindow]::Quit($handle,$process.Id) -or !$process.WaitForExit(30000)) {
            throw '无法确认同一进程的系统菜单和退出结果。'
        }
        if ($process.ExitCode -ne 0) { throw "便携程序退出码 $($process.ExitCode)" }
        'PASS normal system menu exit=0' | Add-Content -LiteralPath $report
        Write-Output "便携程序正常启动和退出验证通过，报告位于 $report"
    }
    catch {
        "FAIL $($_.Exception.Message)" | Add-Content -LiteralPath $report
        if (!$process.HasExited) { Write-Warning "已保留本次启动现场 PID $($process.Id)，请核对后从系统菜单或托盘完全退出。" }
        throw
    }
    finally { $process.Dispose() }
}

Push-Location $PSScriptRoot
try {
    $folder = Join-Path $PWD "artifacts/$([guid]::NewGuid().ToString('N'))"
    if ($VerifyOnly) {
        Test-DreamFlowPortable (Resolve-Path -LiteralPath $VerifyOnly).Path $folder
        return
    }
    $version = ([xml](Get-Content Directory.Build.props -Raw)).Project.PropertyGroup.Version
    $target = Join-Path $PWD "artifacts/DreamFlow-$version-win-x64"
    if (Test-Path -LiteralPath "$target.zip") {
        throw '已存在同版本 ZIP，请从独立新副本打包，保留原包。'
    }
    $stage = Join-Path $folder "DreamFlow-$version-win-x64"
    npm.cmd --prefix Web run build
    if ($LASTEXITCODE) { throw '前端构建失败' }
    dotnet publish Desktop -c Release --self-contained true -p:RestoreLockedMode=true -p:NuGetAudit=false -p:UseSharedCompilation=false -p:PortableBuild=true -p:DebugSymbols=false -p:DebugType=None --artifacts-path "$folder/build" -o $stage
    if ($LASTEXITCODE) { throw '发布失败' }
    Copy-Item -LiteralPath 'portable.md','LICENSE','THIRD-PARTY-NOTICES.md' -Destination $stage
    Copy-Item -LiteralPath 'licenses' -Destination $stage -Recurse
    Test-DreamFlowPortable $stage $folder
    Compress-Archive -Path $stage -DestinationPath "$target.zip"
    Get-FileHash "$target.zip"
}
finally { Pop-Location }
