package de.crazymine.fancyengine;

import android.graphics.*;
import android.os.SystemClock;
import android.view.View;
import java.util.Random;

/** Desktop flow and zigzag paths, using a single reusable path and gradient. */
final class WaveView extends View {
    private final WaveSpectrum spectrum = new WaveSpectrum();
    private final HomeActivity home;
    private final Path path = new Path();
    private final Paint ink = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final float density;
    private final double[] envelope = new double[261];
    private double[] amplitude, target, base;
    private boolean running, flow, idle;
    private double sensitivity, phase, level, idleBlend = 1;
    private long lastFrame, signal;
    private int steps;

    WaveView(HomeActivity home) {
        super(home);
        this.home = home;
        density = getResources().getDisplayMetrics().density;
        ink.setStyle(Paint.Style.STROKE);
        ink.setStrokeCap(Paint.Cap.ROUND);
        ink.setStrokeJoin(Paint.Join.ROUND);
        configure();
    }

    void configure() {
        flow = home.waveValue("flow", 1) != 0;
        idle = home.waveValue("idle", 1) != 0;
        sensitivity = home.waveValue("sensitivity", 100) / 100.0;
        int n = home.waveValue("points", 110);
        if (amplitude == null || amplitude.length != n) {
            amplitude = new double[n];
            target = new double[n];
            base = new double[n];
            Random random = new Random(7);
            for (int i = 0; i < n; i++) base[i] = .18 + random.nextDouble() * .5;
        }
        invalidate();
    }

    void running(boolean on) {
        if (running == on) return;
        running = on;
        lastFrame = 0;
        if (on) invalidate();
        else signal = 0;
    }

    void samples(byte[] pcm, int rate) {
        if (running && spectrum.samples(pcm, rate, sensitivity)) {
            signal = SystemClock.uptimeMillis();
            postInvalidateOnAnimation();
        }
    }

    boolean hasSignal() { return signal > 0 && SystemClock.uptimeMillis() - signal < 1200; }

    @Override protected void onSizeChanged(int w, int h, int oldW, int oldH) {
        if (w == 0) return;
        int color = home.accent() & 0x00ffffff;
        ink.setShader(new LinearGradient(0, 0, w, 0,
                new int[]{color, color | 0xb3000000, 0xfff0faff, color | 0xb3000000, color},
                new float[]{0, .18f, .5f, .82f, 1}, Shader.TileMode.CLAMP));
        steps = Math.max(60, Math.min(260, (int)(w / density / 3)));
    }

    private boolean advance(boolean active) {
        long now = SystemClock.uptimeMillis();
        double dt = lastFrame == 0 ? .016 : Math.min(.1, (now - lastFrame) / 1000.0);
        lastFrame = now;
        idleBlend = Math.max(0, Math.min(1, idleBlend + dt * (active ? -2.5 : 1.2)));
        double sum = 0;
        boolean moving = false;
        int n = amplitude.length;
        for (int i = 0; i < n; i++) target[i] = active ? spectrum.at((double)i / (n - 1)) : 0;
        for (int i = 0; i < n; i++) {
            double goal = (target[Math.max(0,i-1)] + 2 * target[i] + target[Math.min(n-1,i+1)]) / 4;
            double speed = goal > amplitude[i] ? 22 : flow ? 4.5 : 7;
            amplitude[i] += (goal - amplitude[i]) * Math.min(1, dt * speed);
            if (amplitude[i] < .002) amplitude[i] = 0;
            moving |= amplitude[i] > 0;
            sum += amplitude[i];
        }
        level += (sum / n - level) * Math.min(1, dt * 6);
        phase += dt * (1 + level * 2.2);
        return moving;
    }

    private double height(double t, int i) {
        double rest = flow ? .95 + .25 * Math.sin(phase * .9 + t * 4)
                : base[i] * (.55 + .45 * Math.sin(phase * 2.2 - i * .21));
        double value = Math.max(amplitude[i], idle ? .55 * rest * idleBlend : 0);
        return Math.min(1, value) * Math.pow(Math.sin(Math.PI * t), 1.3);
    }

    private void strand(double cycles, double speed, double offset, double scale) {
        path.rewind();
        for (int i = 0; i <= steps; i++) {
            double t = (double)i / steps;
            point(t, envelope[i] * scale * Math.sin(2 * Math.PI * cycles * t - phase * speed + offset));
        }
    }

    private void point(double t, double value) {
        float mid = getHeight() / 2f;
        float y = mid + (float)value * (mid - 7 * density);
        if (t == 0) path.moveTo(0, y);
        else path.lineTo((float)(t * getWidth()), y);
    }

    private void stroke(Canvas canvas, float width, float alpha) {
        ink.setStrokeWidth(width * density);
        ink.setAlpha(Math.round(alpha * 255));
        canvas.drawPath(path, ink);
    }

    @Override protected void onDraw(Canvas canvas) {
        if (steps == 0) return;
        boolean active = hasSignal();
        boolean moving = advance(active);
        int last = amplitude.length - 1;
        if (flow) {
            for (int i = 0; i <= steps; i++) {
                double t = (double)i / steps, index = t * last;
                int a = (int)index;
                double left = height(t, a);
                envelope[i] = left + (height(t, Math.min(a + 1, last)) - left) * (index - a);
            }
            strand(1.6, 1.3, 2.1, .75);
            stroke(canvas, 1, .28f);
            strand(3.4, -2.1, .9, .85);
            stroke(canvas, 1.1f, .55f);
            strand(2.4, 2.6, 0, 1);
        } else {
            path.rewind();
            for (int i = 0; i <= last; i++) {
                double t = (double)i / last;
                point(t, (i % 2 == 0 ? -1 : 1) * height(t, i));
            }
        }
        stroke(canvas, 10, .10f);
        stroke(canvas, 4, .35f);
        stroke(canvas, 1.4f, 1);
        if (running && active) postInvalidateOnAnimation();
        else if (running && (idle || moving)) postInvalidateDelayed(32);
    }
}
