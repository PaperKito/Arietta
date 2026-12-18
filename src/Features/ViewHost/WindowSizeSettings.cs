namespace Arietta.Features.ViewHost;

public enum WindowSizeTier
{

    Small,

    Medium,

    Large,
}

public static class WindowSizeSettings
{

    public const string ConfigKey = "WindowSize";

    public static (int Width, int Height) GetSize(WindowSizeTier tier) => tier switch
    {
        WindowSizeTier.Small => (1200, 676),
        WindowSizeTier.Medium => (1280, 720),
        _ => (1400, 788),
    };

    public static WindowSizeTier Current => AppConfig.GetConfig(ConfigKey) switch
    {
        "Medium" => WindowSizeTier.Medium,
        "Large" => WindowSizeTier.Large,
        _ => WindowSizeTier.Small,
    };

    public static void Apply(WindowSizeTier tier)
    {
        var (width, height) = GetSize(tier);
        MainWindow.Current?.CenterInScreen(width, height);
    }

    public static void Set(WindowSizeTier tier)
    {
        AppConfig.SetConfig(ConfigKey, tier.ToString());
        Apply(tier);
    }

}
