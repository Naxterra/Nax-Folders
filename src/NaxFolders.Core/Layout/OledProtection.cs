namespace NaxFolders.Core.Layout;

/// <summary>Fade static desktop content after a minute and make it fully transparent after ninety seconds.</summary>
public static class OledProtection
{
    public static int Opacity(bool enabled, TimeSpan idle)
    {
        if (!enabled || idle.TotalSeconds <= 60) return 255;
        return (int)Math.Clamp(Math.Round(255 * (90 - idle.TotalSeconds) / 30), 0, 255);
    }
}
