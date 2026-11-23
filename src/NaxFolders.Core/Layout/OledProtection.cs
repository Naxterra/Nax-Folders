namespace NaxFolders.Core.Layout;

/// <summary>Fade static desktop content after the fade delay and make it fully transparent at the hide delay.</summary>
public static class OledProtection
{
    public const int DefaultFadeSeconds = 60;
    public const int DefaultHideSeconds = 90;
    public const int MinFadeSeconds = 5;
    public const int MaxFadeSeconds = 3600;
    public const int MaxHideSeconds = 7200;

    public static (int FadeSeconds, int HideSeconds) NormalizeDelays(int fadeSeconds, int hideSeconds)
    {
        int fade = Math.Clamp(fadeSeconds, MinFadeSeconds, MaxFadeSeconds);
        int hide = Math.Clamp(hideSeconds, fade + 5, MaxHideSeconds);
        return (fade, hide);
    }

    public static int Opacity(bool enabled, TimeSpan idle) => Opacity(enabled, idle, DefaultFadeSeconds, DefaultHideSeconds);

    public static int Opacity(bool enabled, TimeSpan idle, int fadeSeconds, int hideSeconds)
    {
        if (!enabled) return 255;
        var (fade, hide) = NormalizeDelays(fadeSeconds, hideSeconds);
        if (idle.TotalSeconds <= fade) return 255;
        return (int)Math.Clamp(Math.Round(255 * (hide - idle.TotalSeconds) / (hide - fade)), 0, 255);
    }
}
