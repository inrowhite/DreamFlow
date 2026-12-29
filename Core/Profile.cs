namespace DreamFlow.Core;

public record Profile(string Root)
{
    public string Database => Path.Combine(Root, "Database", "dreamflow.db");

    public static Profile Current => new(Path.GetFullPath(
        Environment.GetEnvironmentVariable("DREAMFLOW_DATA") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
#if ALPHA5_PREVIEW5 && DEBUG
            "DreamFlow.Dev.Alpha5Preview5"
#elif ALPHA5_PREVIEW5
            "DreamFlow.Alpha5Preview5"
#elif DEBUG
            "DreamFlow.Dev"
#else
            "DreamFlow"
#endif
        )));
}
