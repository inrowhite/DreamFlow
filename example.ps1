# 在当前 PowerShell 会话点源此示例，使用独立开发目录。
$env:DREAMFLOW_DATA = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'DreamFlow.Example'
