using System;
using System.Collections.Generic;
using System.Linq;

namespace FancyEngine;

internal sealed class UsagePeriod
{
    public long EngineMs { get; set; }
    public Dictionary<string, long> Apps { get; set; } = new();

    internal void Add(long elapsed, string? app, long active)
    {
        EngineMs += elapsed;
        if (app != null && active > 0) Apps[app] = Apps.GetValueOrDefault(app) + active;
    }

    internal void Merge(UsagePeriod period)
    {
        EngineMs += period.EngineMs;
        foreach (var (key, value) in period.Apps) Apps[key] = Apps.GetValueOrDefault(key) + value;
    }
}

internal sealed class UsageLedger
{
    public UsagePeriod Total { get; set; } = new();
    public Dictionary<DateOnly, UsagePeriod> Daily { get; set; } = new();
    public HashSet<string> Games { get; set; } = new();
    public Dictionary<string, bool> Categories { get; set; } = new();
    internal bool IsGame(string app) => Categories.TryGetValue(app, out bool game) ? game : Games.Contains(app);

    internal static long ActiveMs(long elapsed, long idleMs, bool wasIdle)
    {
        const long threshold = 300_000;
        if (wasIdle) return idleMs >= threshold ? 0 : Math.Min(elapsed, idleMs);
        return Math.Clamp(elapsed - Math.Max(0, idleMs - threshold), 0, elapsed);
    }

    internal void Record(DateTime now, long elapsed, string? app, long active, bool game, bool atEnd)
    {
        if (elapsed <= 0) return;
        active = app == null ? 0 : Math.Clamp(active, 0, elapsed);
        if (app != null && game && active > 0) Games.Add(app);
        Total.Add(elapsed, app, active);
        // Mitternacht trennt den Zeitraum auch dann, wenn das Fenster offen bleibt.
        var start = now.AddMilliseconds(-elapsed);
        long from = atEnd ? elapsed - active : 0;
        long cursor = 0;
        while (cursor < elapsed)
        {
            var date = DateOnly.FromDateTime(start.AddMilliseconds(cursor));
            long end = Math.Min(elapsed, (long)Math.Ceiling((date.AddDays(1).ToDateTime(TimeOnly.MinValue) - start).TotalMilliseconds));
            if (!Daily.TryGetValue(date, out var day)) Daily[date] = day = new();
            day.Add(end - cursor, app, Math.Max(0, Math.Min(end, from + active) - Math.Max(cursor, from)));
            cursor = end;
        }
    }

    internal void Prune(DateOnly today)
    {
        foreach (var day in Daily.Keys.Where(d => d < today.AddDays(-29)).ToArray()) Daily.Remove(day);
    }

    internal UsagePeriod Summary(DateOnly today, int days)
    {
        if (days == 0) return Total;
        var result = new UsagePeriod();
        for (int i = 0; i < days; i++)
            if (Daily.TryGetValue(today.AddDays(-i), out var day)) result.Merge(day);
        return result;
    }

    internal static string Duration(long ms)
    {
        long minutes = ms / 60_000;
        if (minutes == 0) return $"{ms / 1000} s";
        return minutes < 60 ? $"{minutes} min" : $"{minutes / 60} h {minutes % 60:00} min";
    }
}
