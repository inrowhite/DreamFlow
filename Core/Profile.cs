namespace DreamFlow.Core;

public record Profile(string Root)
{
    internal TimeProvider ClockTime { get; init; } = TimeProvider.System;
    public string Database => Path.Combine(Root, "Database", "dreamflow.db");

    public static Profile Current
    {
        get
        {
            var path=Environment.GetEnvironmentVariable("DREAMFLOW_DATA");
            var local=Environment.GetEnvironmentVariable("LOCALAPPDATA");
            if(string.IsNullOrEmpty(local))local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#if DEBUG
            path ??= Path.Combine(local,"DreamFlow.Dev");
#else
            path ??= Path.Combine(local,"DreamFlow");
#endif
            if(!Path.IsPathFullyQualified(path))throw new IOException("请使用绝对资料目录。");
            return new(Path.GetFullPath(path));
        }
    }
}
