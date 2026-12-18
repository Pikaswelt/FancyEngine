package de.crazymine.fancyengine;

import android.Manifest;
import android.app.AlertDialog;
import android.content.pm.PackageManager;
import android.graphics.Canvas;
import android.graphics.Paint;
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
    private final Wave wave;
    private final android.graphics.Rect visibleArea = new android.graphics.Rect();
    private Visualizer visualizer;
    private boolean listening, unavailable, active;
    private long started, lastAudio;
    private final Runnable tick = new Runnable() {
        public void run() {
            if (!listening) return;
            update();
            postDelayed(this, 750);
        }
    };

    SoundBar(HomeActivity home) {
        super(home);
        this.home = home;
        audio = home.getSystemService(AudioManager.class);
        setOrientation(VERTICAL);
        setPadding(home.dp(14), home.dp(8), home.dp(14), home.dp(6));
        setBackground(home.shape(0xdd161826, 22));
        LinearLayout row = home.box(false);
        status = home.label("Audioausgabe", 14, home.accent());
        home.action(status, this::configure);
        row.addView(status, new LayoutParams(0, WRAP_CONTENT, 1));
        row.addView(home.tool("Vorheriger Titel", R.drawable.previous,
                () -> media(KeyEvent.KEYCODE_MEDIA_PREVIOUS)));
        play = home.tool("Wiedergabe", R.drawable.play, () -> media(KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE));
        row.addView(play);
        row.addView(home.tool("Nächster Titel", R.drawable.next_track,
                () -> media(KeyEvent.KEYCODE_MEDIA_NEXT)));
        addView(row, MATCH_PARENT, WRAP_CONTENT);
        wave = new Wave();
        wave.setContentDescription("Audiowelle der Geräteausgabe");
        home.action(wave, this::configure);
        addView(wave, MATCH_PARENT, home.dp(54));
        volume = home.volumeSlider();
        addView(volume, MATCH_PARENT, home.dp(48));
    }

    private boolean granted() {
        return home.checkSelfPermission(Manifest.permission.RECORD_AUDIO) == PackageManager.PERMISSION_GRANTED;
    }

    private void configure() {
        if (!granted()) {
            new AlertDialog.Builder(home).setTitle("Audiowelle aktivieren")
                    .setMessage("Die Welle reagiert auf die lokale Audioausgabe, etwa Musik von Spotify. Android verlangt dafür die Mikrofonberechtigung. FancyEngine liest nur die Ausgabewelle und speichert keine Audiodaten.")
                    .setPositiveButton("Weiter", (dialog, i) -> home.requestPermissions(
                            new String[]{Manifest.permission.RECORD_AUDIO}, REQUEST_WAVE))
                    .setNegativeButton("Abbrechen", null).show();
        } else {
            release();
            unavailable = false;
            update();
            if (unavailable) home.note("Android stellt die Ausgabewelle hier nicht bereit.");
            else if (!active) home.note("Starte Musik auf diesem Gerät.");
        }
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
            int size = Math.min(512, Visualizer.getCaptureSizeRange()[1]);
            if (visualizer.setCaptureSize(size) != Visualizer.SUCCESS) throw new IllegalStateException();
            int rate = Math.min(20000, Visualizer.getMaxCaptureRate());
            int result = visualizer.setDataCaptureListener(new Visualizer.OnDataCaptureListener() {
                public void onFftDataCapture(Visualizer v, byte[] fft, int hz) {}
                public void onWaveFormDataCapture(Visualizer v, byte[] data, int hz) {
                    if (v == visualizer && listening && wave.samples(data)) {
                        lastAudio = android.os.SystemClock.elapsedRealtime();
                    }
                }
            }, rate, true, false);
            if (result != Visualizer.SUCCESS || visualizer.setEnabled(true) != Visualizer.SUCCESS) {
                throw new IllegalStateException();
            }
            started = android.os.SystemClock.elapsedRealtime();
            lastAudio = 0;
        } catch (RuntimeException | LinkageError e) {
            unavailable = true;
            release();
        }
    }

    private void update() {
        if (!getLocalVisibleRect(visibleArea)) {
            release();
            return;
        }
        active = audio.isMusicActive();
        if (play.isSelected() != active) {
            play.setSelected(active);
            play.setImageResource(active ? R.drawable.pause : R.drawable.play);
            play.setContentDescription(active ? "Pause" : "Wiedergabe");
            play.setTooltipText(play.getContentDescription());
        }
        if (!volume.isPressed()) volume.setProgress(audio.getStreamVolume(AudioManager.STREAM_MUSIC));
        boolean allowed = granted();
        if (!active || !allowed) release();
        else if (listening && !unavailable && visualizer == null) capture();
        boolean silent = android.os.SystemClock.elapsedRealtime() - Math.max(started, lastAudio) > 2500;
        String title = !allowed ? "Welle aktivieren" : !active ? "Keine Musik"
                : unavailable ? "Welle nicht verfügbar" : silent ? "Kein Audiosignal" : "Audioausgabe";
        if (silent && visualizer != null) wave.clear();
        if (!title.contentEquals(status.getText())) status.setText(title);
    }

    private void release() {
        if (visualizer == null) return;
        Visualizer old = visualizer;
        visualizer = null;
        old.release();
        wave.clear();
    }

    private void sync(boolean visible) {
        listening = visible && hasWindowFocus() && isAttachedToWindow();
        removeCallbacks(tick);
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

    private final class Wave extends View {
        private final float[] levels = new float[44];
        private final Paint ink = new Paint(Paint.ANTI_ALIAS_FLAG);

        Wave() {
            super(home);
            ink.setColor(home.accent());
            ink.setStrokeCap(Paint.Cap.ROUND);
        }

        boolean samples(byte[] data) {
            boolean sound = false;
            for (int i = 0; i < levels.length; i++) {
                int peak = 0;
                for (int j = i * data.length / levels.length; j < (i+1) * data.length / levels.length; j++) {
                    peak = Math.max(peak, Math.abs((data[j] & 255) - 128));
                }
                levels[i] = Math.max(peak / 128f, levels[i] * 0.65f);
                if (peak > 1) sound = true;
            }
            invalidate();
            return sound;
        }

        void clear() {
            java.util.Arrays.fill(levels, 0);
            invalidate();
        }

        @Override protected void onDraw(Canvas canvas) {
            float step = getWidth() / (float) levels.length;
            float mid = getHeight() / 2f;
            ink.setStrokeWidth(Math.min(home.dp(4), step * .58f));
            for (int i = 0; i < levels.length; i++) {
                float x = (i + .5f) * step;
                float height = Math.max(.5f, levels[i] * mid * .87f);
                ink.setAlpha(levels[i] > .01f ? 255 : 105);
                canvas.drawLine(x, mid - height, x, mid + height, ink);
            }
        }
    }
}
