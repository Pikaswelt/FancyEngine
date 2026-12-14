using System;

namespace FancyEngine;

internal static class PerformanceManager
{
    public static bool PauseWallpaper => ProfileManager.Current.PauseWallpaper;
    public static bool ReduceMotion => ProfileManager.Current.ReduceMotion;
    public static bool ReduceScenes => Config.Current.Profiles.AdaptiveScenes &&
        (ReduceMotion || Native.BatterySaverOn() || Native.GetSystemPowerStatus(out var power) && power.ACLineStatus == 0);

    public static TimeSpan EdgeInterval(bool near, bool moving) =>
        TimeSpan.FromMilliseconds(near ? 16 : moving ? 40 : 100);

    static readonly object gameLock = new();
    static long until;
    static string? game;

    public static string? ForegroundGame()
    {
        lock (gameLock)
        {
            long now = Environment.TickCount64;
            if (now >= until)
            {
                game = RgbEngine.DetectFullscreenGame();
                until = now + 150;
            }
            return game;
        }
    }
}
