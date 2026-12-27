namespace DreamFlow.Core;

public record Profile(string Root)
{
    public string Database => Path.Combine(Root, "Database", "dreamflow.db");

    public static Profile Current => new(Path.GetFullPath(
        Environment.GetEnvironmentVariable("DREAMFLOW_DATA") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
#if ALPHA4_PREVIEW4 && DEBUG
            "DreamFlow.Dev.Alpha4Preview4"
#elif ALPHA4_PREVIEW4
            "DreamFlow.Alpha4Preview4"
#elif DEBUG
            "DreamFlow.Dev"
#else
            "DreamFlow"
#endif
        )));
}
