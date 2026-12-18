package de.crazymine.fancyengine;

import android.content.Context;
import android.graphics.Matrix;
import android.graphics.SurfaceTexture;
import android.media.MediaPlayer;
import android.net.Uri;
import android.os.Handler;
import android.os.HandlerThread;
import android.view.Surface;
import android.view.TextureView;
import java.io.IOException;

/** One silent, looping decoder. All MediaPlayer calls run on its own looper. */
final class VideoBackdrop extends TextureView implements TextureView.SurfaceTextureListener {
    private final HandlerThread thread = new HandlerThread("Wallpaper");
    private final Handler media;
    private final Runnable failed;
    private final Runnable rendered;
    private Uri source;
    private boolean started, visible;
    private int generation;
    private float aspect;
    // Access only on the media thread.
    private MediaPlayer player;
    private boolean prepared, playing, requested;

    VideoBackdrop(Context context, Runnable failed, Runnable rendered) {
        super(context);
        this.failed = failed;
        this.rendered = rendered;
        thread.start();
        media = new Handler(thread.getLooper());
        setSurfaceTextureListener(this);
    }

    void source(Uri uri) {
        source = uri;
        restart();
    }

    void started(boolean active) {
        started = active;
        restart();
    }

    void visible(boolean show) {
        visible = show;
        media.post(() -> {
            requested = show;
            updatePlayback();
        });
    }

    private void updatePlayback() {
        if (!prepared || playing == requested) return;
        if (requested) player.start();
        else player.pause();
        playing = requested;
    }

    private void release() {
        if (player != null) player.release();
        player = null;
        prepared = playing = false;
    }

    private void restart() {
        int token = ++generation;
        media.post(this::release);
        if (!started || source == null || !isAvailable()) return;
        Uri uri = source;
        Surface surface = new Surface(getSurfaceTexture());
        media.post(() -> {
            MediaPlayer next = new MediaPlayer();
            player = next;
            try {
                next.setSurface(surface);
                next.setVolume(0f, 0f);
                next.setLooping(true);
                next.setOnPreparedListener(p -> {
                    if (p != player) return;
                    prepared = true;
                    updatePlayback();
                });
                next.setOnVideoSizeChangedListener((p, w, h) -> post(() -> {
                    if (token == generation && w > 0 && h > 0) {
                        aspect = (float) w / h;
                        crop();
                    }
                }));
                next.setOnInfoListener((p, info, extra) -> {
                    if (info == MediaPlayer.MEDIA_INFO_VIDEO_RENDERING_START) {
                        post(() -> { if (token == generation) rendered.run(); });
                    }
                    return false;
                });
                next.setOnErrorListener((p, what, extra) -> {
                    if (player == p) fail(token);
                    return true;
                });
                next.setDataSource(getContext().getApplicationContext(), uri);
                next.prepareAsync();
            } catch (IOException | RuntimeException e) {
                fail(token);
            } finally {
                surface.release();
            }
        });
    }

    private void fail(int token) {
        release();
        post(() -> { if (token == generation) failed.run(); });
    }

    private void crop() {
        if (aspect <= 0 || getWidth() == 0 || getHeight() == 0) return;
        float scale = aspect * getHeight() / getWidth();
        Matrix transform = new Matrix();
        transform.setScale(Math.max(1f, scale), Math.max(1f, 1f / scale),
                getWidth() / 2f, getHeight() / 2f);
        setTransform(transform);
    }

    @Override public void onSurfaceTextureAvailable(SurfaceTexture s, int w, int h) { restart(); }
    @Override public void onSurfaceTextureSizeChanged(SurfaceTexture s, int w, int h) { crop(); }
    @Override public void onSurfaceTextureUpdated(SurfaceTexture s) {}
    @Override public boolean onSurfaceTextureDestroyed(SurfaceTexture s) {
        generation++;
        media.post(this::release);
        return true;
    }

    void close() {
        generation++;
        setSurfaceTextureListener(null);
        media.post(this::release);
        thread.quitSafely();
    }
}
