package de.crazymine.fancyengine;

import java.util.Arrays;

/** Mirrors Desktop/Widgets/Widgets.cs WaveView. Android supplies unsigned 8-bit PCM. */
final class WaveSpectrum {
    static final int BANDS = 28;
    private static final int N = 2048;
    private final double[] real = new double[N], imaginary = new double[N], window = new double[N];
    private final double[] weights = new double[BANDS], edges = new double[BANDS + 1];
    private final double[] bands = new double[BANDS];
    private double gain = .05;
    private int windowLength;

    WaveSpectrum() {
        for (int i = 0; i <= BANDS; i++) edges[i] = 35 * Math.pow(400, (double)i / BANDS);
        for (int i = 0; i < BANDS; i++) weights[i] = Math.pow(Math.sqrt(edges[i] * edges[i+1]) / 120, .42);
    }

    boolean samples(byte[] data, int hz, double sensitivity) {
        int count = Math.min(data.length, N);
        if (count < 2 || hz <= 0) return false;
        if (windowLength != count) {
            for (int i = 0; i < count; i++) window[i] = .5 - .5 * Math.cos(2 * Math.PI * i / (count - 1));
            windowLength = count;
        }
        Arrays.fill(real, 0);
        Arrays.fill(imaginary, 0);
        int peak = 0;
        for (int i = 0; i < count; i++) {
            int value = (data[i] & 255) - 128;
            peak = Math.max(peak, Math.abs(value));
            real[Integer.reverse(i) >>> 21] = value * window[i] / 128;
        }
        if (peak < 2) {
            Arrays.fill(bands, 0);
            return false;
        }
        for (int width = 2; width <= N; width *= 2) {
            double c = Math.cos(-2 * Math.PI / width), s = Math.sin(-2 * Math.PI / width);
            for (int start = 0; start < N; start += width) {
                double x = 1, y = 0;
                for (int i = start; i < start + width / 2; i++) {
                    int j = i + width / 2;
                    double a = x * real[j] - y * imaginary[j], b = x * imaginary[j] + y * real[j];
                    real[j] = real[i] - a;
                    imaginary[j] = imaginary[i] - b;
                    real[i] += a;
                    imaginary[i] += b;
                    double next = x * c - y * s;
                    y = x * s + y * c;
                    x = next;
                }
            }
        }
        double maximum = 0;
        for (int band = 0; band < BANDS; band++) {
            int first = Math.max(1, (int)(edges[band] * N / hz));
            int last = Math.min(N / 2 - 1, Math.max(first, (int)(edges[band+1] * N / hz)));
            double power = 0;
            for (int i = first; i <= last; i++) {
                power = Math.max(power, real[i] * real[i] + imaginary[i] * imaginary[i]);
            }
            bands[band] = Math.sqrt(power) / N * weights[band];
            maximum = Math.max(maximum, bands[band]);
        }
        gain = Math.max(maximum, Math.max(.00001, gain * .993));
        for (int i = 0; i < BANDS; i++) bands[i] = Math.min(1, Math.pow(bands[i] / gain, .8) * .95 * sensitivity);
        return true;
    }

    double at(double t) {
        double band = Math.abs(t - .5) * 2 * (BANDS - 1);
        int lo = (int)band;
        return bands[lo] + (bands[Math.min(lo + 1, BANDS - 1)] - bands[lo]) * (band - lo);
    }
}
