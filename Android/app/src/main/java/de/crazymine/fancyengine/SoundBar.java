package de.crazymine.fancyengine;

import android.Manifest;
import android.app.AlertDialog;
import android.content.pm.PackageManager;
import android.media.AudioManager;
import android.media.audiofx.Visualizer;
import android.view.KeyEvent;
import android.view.View;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.TextView;

import static android.view.ViewGroup.LayoutParams.*;

/** The Android output mix, not microphone samples. No audio is stored or sent. */
final class SoundBar extends LinearLayout {
    static final int REQUEST_WAVE = 70;
    private final HomeActivity home;
    private final AudioManager audio;
    private final TextView status;
    private final ImageView play;
    private final SeekBar volume;
    private final WaveView wave;
    private final android.graphics.Rect visibleArea = new android.graphics.Rect();
    private Visualizer visualizer;
    private boolean listening, unavailable, active;

    private final Runnable tick = new Runnable() {
        public void run() {
            if (!listening) return;
            update();
            postDelayed(this, 750);
        }
    };

    SoundBar(HomeActivity home, boolean visualizerOnly) {
        super(home);
        this.home = home;
        audio = home.getSystemService(AudioManager.class);
        setOrientation(VERTICAL);
        if (visualizerOnly) {
            status = null;
            play = null;
            volume = null;
            wave = new WaveView(home);
            wave.setContentDescription("Audiowelle einstellen");
            wave.setOnClickListener(v -> configure());
            addView(wave, MATCH_PARENT, MATCH_PARENT);
            return;
        }
        wave = null;
        setPadding(home.dp(14), home.dp(8), home.dp(14), home.dp(6));
        setBackground(home.shape(0xdd161826, 22));
        LinearLayout row = home.box(false);
        status = home.label("Audioausgabe", 14, home.accent());
        row.addView(status, new LayoutParams(0, WRAP_CONTENT, 1));
        row.addView(home.tool("Vorheriger Titel", R.drawable.previous,
                () -> media(KeyEvent.KEYCODE_MEDIA_PREVIOUS)));
        play = home.tool("Wiedergabe", R.drawable.play, () -> media(KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE));
        row.addView(play);
        row.addView(home.tool("Nächster Titel", R.drawable.next_track,
                () -> media(KeyEvent.KEYCODE_MEDIA_NEXT)));
        addView(row, MATCH_PARENT, WRAP_CONTENT);
        volume = home.volumeSlider();
        addView(volume, MATCH_PARENT, home.dp(48));
    }

    private boolean granted() {
        return home.checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED;
    }

    private void configure() {
        LinearLayout form = home.box(true);
        form.setPadding(home.dp(20), home.dp(8), home.dp(20), 0);
        String state = !granted() ? "Musikzugriff aus" : unavailable ? "Geräteausgabe nicht verfügbar"
                : wave.hasSignal() ? "Geräteausgabe aktiv" : "Kein Audiosignal";
        form.addView(home.label(state, 14, home.accent()), MATCH_PARENT, WRAP_CONTENT);
        android.widget.Switch flow = toggle(form, "Fließend statt Zacken", "flow");
        android.widget.Switch idle = toggle(form, "Bewegung in Ruhe", "idle");
        SeekBar points = slider(form, "Punkte", "points", 24, 300, 110);
        SeekBar sensitivity = slider(form, "Empfindlichkeit (%)", "sensitivity", 10, 300, 100);
        AlertDialog.Builder settings = new AlertDialog.Builder(home).setTitle("Audiowelle").setView(form)
                .setPositiveButton("Übernehmen", (d, i) -> {
                    home.saveWave(flow.isChecked(), idle.isChecked(), points.getProgress(), sensitivity.getProgress());
                    wave.configure();
                }).setNegativeButton("Abbrechen", null);
        if (!granted()) settings.setNeutralButton("Audio aktivieren", (d, i) -> permission(home));
        settings.show();
    }

    private android.widget.Switch toggle(LinearLayout form, String title, String key) {
        android.widget.Switch option = new android.widget.Switch(home);
        option.setText(title);
        option.setChecked(home.waveValue(key, 1) == 1);
        form.addView(option, MATCH_PARENT, home.dp(48));
        return option;
    }

    private SeekBar slider(LinearLayout form, String title, String key, int min, int max, int value) {
        TextView label = home.label("", 14, -1);
        form.addView(label, MATCH_PARENT, WRAP_CONTENT);
        SeekBar bar = new SeekBar(home);
        bar.setMin(min);
        bar.setMax(max);
        bar.setProgress(home.waveValue(key, value));
        label.setText(title + "   " + bar.getProgress());
        bar.setContentDescription(title);
        bar.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            public void onProgressChanged(SeekBar s, int progress, boolean user) {
                label.setText(title + "   " + progress);
            }
            public void onStartTrackingTouch(SeekBar s) {}
            public void onStopTrackingTouch(SeekBar s) {}
        });
        form.addView(bar, MATCH_PARENT, home.dp(44));
        return bar;
    }

    static void permission(HomeActivity home) {
        new AlertDialog.Builder(home).setTitle("Audiowelle aktivieren")
                .setMessage("Die Welle reagiert auf die lokale Audioausgabe, etwa Musik von Spotify. Android verlangt dafür die Mikrofonberechtigung. FancyEngine liest nur die Ausgabewelle und speichert keine Audiodaten.")
                .setPositiveButton("Weiter", (dialog, i) -> home.requestPermissions(
                        new String[]{Manifest.permission.RECORD_AUDIO}, REQUEST_WAVE))
                .setNegativeButton("Abbrechen", null).show();
    }

    private void media(int key) {
        audio.dispatchMediaKeyEvent(new KeyEvent(KeyEvent.ACTION_DOWN, key));
        audio.dispatchMediaKeyEvent(new KeyEvent(KeyEvent.ACTION_UP, key));
        postDelayed(() -> { if (listening) update(); }, 250);
    }

    private void capture() {
        try {
            // Audio session 0 is the device's mixed playback, including third-party players.
            visualizer = new Visualizer(0);
            int size = Math.min(2048, Visualizer.getCaptureSizeRange()[1]);
            if (visualizer.setCaptureSize(size) != Visualizer.SUCCESS) throw new IllegalStateException();
            int rate = Math.min(30000, Visualizer.getMaxCaptureRate());
            int result = visualizer.setDataCaptureListener(new Visualizer.OnDataCaptureListener() {
                public void onFftDataCapture(Visualizer v, byte[] fft, int hz) {}
                public void onWaveFormDataCapture(Visualizer v, byte[] data, int hz) {
                    if (v == visualizer && listening) wave.samples(data, hz / 1000);
                }
            }, rate, true, false);
            if (result != Visualizer.SUCCESS || visualizer.setEnabled(true) != Visualizer.SUCCESS) {
                throw new IllegalStateException();
            }
        } catch (RuntimeException | LinkageError e) {
            unavailable = true;
            release();
        }
    }

    private void update() {
        boolean visible = getLocalVisibleRect(visibleArea);
        if (wave != null) wave.running(visible && listening);
        if (!visible) {
            release();
            return;
        }
        active = audio.isMusicActive();
        if (wave != null) {
            if (!active || !granted()) release();
            else if (listening && !unavailable && visualizer == null) capture();
            return;
        }
        if (play.isSelected() != active) {
            play.setSelected(active);
            play.setImageResource(active ? R.drawable.pause : R.drawable.play);
            play.setContentDescription(active ? "Pause" : "Wiedergabe");
            play.setTooltipText(play.getContentDescription());
        }
        if (!volume.isPressed()) volume.setProgress(audio.getStreamVolume(AudioManager.STREAM_MUSIC));
        String title = active ? "Wiedergabe" : "Keine Musik";
        if (!title.contentEquals(status.getText())) status.setText(title);
    }

    private void release() {
        if (visualizer == null) return;
        Visualizer old = visualizer;
        visualizer = null;
        old.release();
    }

    private void sync(boolean visible) {
        listening = visible && hasWindowFocus() && isAttachedToWindow();
        removeCallbacks(tick);
        if (!listening && wave != null) wave.running(false);
        if (listening) {
            unavailable = false;
            post(tick);
        } else release();
    }

    @Override public void onVisibilityAggregated(boolean visible) {
        super.onVisibilityAggregated(visible);
        sync(visible);
    }

    @Override public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        sync(focused && isShown());
    }

    @Override protected void onDetachedFromWindow() {
        sync(false);
        super.onDetachedFromWindow();
    }

}
