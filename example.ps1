# 在当前 PowerShell 会话点源此示例，使用独立开发目录。
if (-not $env:DREAMFLOW_DATA) {
    $env:DREAMFLOW_DATA = Join-Path $env:LOCALAPPDATA 'DreamFlow.Example'
}
