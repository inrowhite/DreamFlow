namespace DreamFlow.Core;

public record Profile(string Root)
{
    public string Database => Path.Combine(Root, "Database", "dreamflow.db");

    public static Profile Current => new(Path.GetFullPath(
        Environment.GetEnvironmentVariable("DREAMFLOW_DATA") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
#if DEBUG
            "DreamFlow.Dev"
#else
            "DreamFlow"
#endif
        )));
}
