package de.crazymine.fancyengine;

import org.junit.Test;
import java.util.Arrays;
import static org.junit.Assert.*;

public final class WaveSpectrumTest {
    private static byte[] tone(int hz) {
        byte[] pcm = new byte[1024];
        for (int i = 0; i < pcm.length; i++) {
            pcm[i] = (byte)(128 + 105 * Math.sin(2 * Math.PI * hz * i / 48000));
        }
        return pcm;
    }

    @Test public void bassIsCenteredAndTrebleReachesBothSides() {
        WaveSpectrum spectrum = new WaveSpectrum();
        assertTrue(spectrum.samples(tone(70), 48000, 1));
        assertTrue(spectrum.at(.45) > spectrum.at(.05));
        assertTrue(spectrum.samples(tone(8000), 48000, 1));
        assertTrue(spectrum.at(.04) > spectrum.at(.5));
        assertEquals(spectrum.at(.04), spectrum.at(.96), .00001);
    }

    @Test public void silenceClearsAllBands() {
        WaveSpectrum spectrum = new WaveSpectrum();
        spectrum.samples(tone(200), 48000, 1);
        byte[] silence = new byte[1024];
        Arrays.fill(silence, (byte)128);
        assertFalse(spectrum.samples(silence, 48000, 1));
        for (int i = 0; i <= 100; i++) assertEquals(0, spectrum.at(i / 100.0), 0);
    }
}
