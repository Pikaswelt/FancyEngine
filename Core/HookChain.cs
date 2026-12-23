using System;
using System.Collections.Immutable;

namespace FancyEngine;

/// <summary>
/// Reihenfolge wie bei Windows-Hooks: wer zuletzt dazukam, wird zuerst gefragt, und wer ein Ereignis schluckt, beendet die Kette.
/// An- und Abmelden geht aus jedem Thread, auch während gerade ein Ereignis verteilt wird.
/// </summary>
public sealed class HookChain<T> where T : struct
{
    /// <returns>true = Ereignis schlucken</returns>
    public delegate bool Handler(int message, in T info);

    ImmutableArray<Handler> _handlers = ImmutableArray<Handler>.Empty;

    public bool IsEmpty => _handlers.IsEmpty;

    public void Add(Handler handler) =>
        ImmutableInterlocked.Update(ref _handlers, list => list.Contains(handler) ? list : list.Insert(0, handler));

    public void Remove(Handler handler) =>
        ImmutableInterlocked.Update(ref _handlers, list => list.Remove(handler));

    public bool Dispatch(int message, in T info, Action<Exception> onError)
    {
        foreach (var handler in _handlers)
        {
            try { if (handler(message, info)) return true; }
            catch (Exception ex) { onError(ex); } // ein defekter Empfänger darf die Maus nicht lahmlegen
        }
        return false;
    }
}
