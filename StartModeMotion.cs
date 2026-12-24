using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace FancyEngine;

public partial class StartModeWindow
{
    static bool Motion => !PerformanceManager.ReduceMotion;

    ModeMedia? hero;
    string? heroKey;
    bool heroHasVideo;

    /// <summary>Das Hintergrundvideo ist zu hören – der Ton des Desktop-Wallpapers weicht so lange.</summary>
    internal bool PlaysSound => live && heroHasVideo && options.Sound && options.Volume > 0 && !MusicEngine.Owns(MusicArea.Modes);

    /// <summary>Nach jedem Wechsel von Motiv, Einstellung oder Musik.</summary>
    internal void UpdateSound()
    {
        hero?.SetVolume(PlaysSound ? options.Volume : 0);
        SoundIcon.Text = options.Sound ? "\uE767" : "\uE74F";
        Sound.ToolTip = options.Sound ? "Ton ausschalten" : "Ton einschalten";
        MusicEngine.Update();
    }

    /// <summary>Tauscht den Hintergrund mit weicher Überblendung. Dasselbe Motiv läuft ungestört weiter.</summary>
    void ShowHero(string? path, int artwork)
    {
        var key = $"{artwork}|{path}|{draft.HeroMotion}";
        if (key == heroKey) return;
        heroKey = key;
        bool blend = live && Motion && hero != null;
        hero?.SetVolume(0); // beim Überblenden ist nur das neue Video zu hören
        var next = hero = new ModeMedia(path, Strip(artwork), 1920);
        heroHasVideo = ModeMedia.Usable(path) && WallpaperEngine.IsVideo(path!);
        next.Failed += () =>
        {
            if (next == hero) { heroHasVideo = false; MusicEngine.Update(); }
            Notice("Windows kann dieses Video nicht abspielen. Es bleibt das Standbild – MP4 (H.264) geht immer.");
        };
        UpdateSound();
        Hero.Children.Add(next);
        if (draft.HeroMotion && Motion)
        {
            var zoom = new ScaleTransform(1, 1);
            next.RenderTransform = zoom;
            next.RenderTransformOrigin = new Point(.5, .5);
            var drift = new DoubleAnimation(1, 1.06, TimeSpan.FromSeconds(22)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Timeline.SetDesiredFrameRate(drift, 30);
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, drift);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, drift);
        }
        if (live) next.Play();
        if (!blend) { DropBelow(next); return; }
        var fade = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(450)) { FillBehavior = FillBehavior.Stop };
        fade.Completed += (_, _) => DropBelow(next);
        next.BeginAnimation(OpacityProperty, fade);
    }

    void DropBelow(ModeMedia top)
    {
        if (!Hero.Children.Contains(top)) return;
        while (Hero.Children[0] != top)
        {
            ((ModeMedia)Hero.Children[0]).Dispose();
            Hero.Children.RemoveAt(0);
        }
    }

    static (ScaleTransform Zoom, TranslateTransform Move) Moves(Part p)
    {
        var group = (TransformGroup)p.Element.RenderTransform;
        return ((ScaleTransform)group.Children[1], (TranslateTransform)group.Children[2]);
    }

    /// <summary>Von → Ziel, davor so lange unsichtbar bzw. verschoben warten. Danach gilt wieder der normale Wert.</summary>
    static DoubleAnimationUsingKeyFrames Ease(double from, double to, int delay, int duration = 480)
    {
        var a = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.Zero));
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.FromMilliseconds(delay)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(to, TimeSpan.FromMilliseconds(delay + duration), new CubicEase { EasingMode = EasingMode.EaseOut }));
        return a;
    }

    string AnimationOf(Part p) => ModeMotion.Resolve(State(p).Animation, draft.Entrance);

    void Enter(Part p, int delay)
    {
        if (!Motion || p.Element == Hero || State(p).Hidden) return;
        var kind = AnimationOf(p);
        if (kind == ModeMotion.None) return;
        var (zoom, move) = Moves(p);
        p.Element.BeginAnimation(OpacityProperty, Ease(0, p.Element.Opacity, delay));
        if (kind == "up") move.BeginAnimation(TranslateTransform.YProperty, Ease(34, 0, delay));
        else if (kind == "side") move.BeginAnimation(TranslateTransform.XProperty, Ease(-46, 0, delay));
        else if (kind == "zoom")
        {
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(.88, 1, delay));
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(.88, 1, delay));
        }
    }

    /// <summary>Dauerhafte Bewegung (Schweben, Pulsieren). Im Editor nur einmal, sonst ließe sich nichts greifen.</summary>
    void Loop(Part p, bool once = false)
    {
        if (!Motion || p.Element == Hero || State(p).Hidden) return;
        var kind = AnimationOf(p);
        if (!ModeMotion.IsLoop(kind)) return;
        var (zoom, move) = Moves(p);
        DoubleAnimation Swing(double from, double to, double seconds) => new(from, to, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true, FillBehavior = FillBehavior.Stop,
            RepeatBehavior = once ? new RepeatBehavior(1) : RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        if (kind == "float") move.BeginAnimation(TranslateTransform.YProperty, Swing(0, -12, 1.8));
        else
        {
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, Swing(1, 1.05, 1.1));
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, Swing(1, 1.05, 1.1));
        }
    }

    void PlayEntrance()
    {
        int order = 0;
        foreach (var p in parts)
        {
            if (p.Element == Hero) continue;
            Enter(p, Math.Min(order++, 14) * 40);
            Loop(p, once: preview && !inspecting);
        }
    }

    static void Hover(FrameworkElement el, FrameworkElement area)
    {
        var zoom = new ScaleTransform(1, 1);
        el.RenderTransform = zoom;
        el.RenderTransformOrigin = new Point(.5, .5);
        void To(double value)
        {
            if (!Motion) return;
            var a = new DoubleAnimation(value, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
        area.MouseEnter += (_, _) => To(1.025);
        area.MouseLeave += (_, _) => To(1);
    }
}
