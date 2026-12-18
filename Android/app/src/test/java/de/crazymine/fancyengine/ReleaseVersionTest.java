package de.crazymine.fancyengine;

import org.junit.Test;
import static org.junit.Assert.*;

public final class ReleaseVersionTest {
    @Test public void acceptsOnlyStableAndroidTags() {
        assertEquals("0.1.1", ReleaseVersion.fromTag("android-v0.1.1"));
        assertNull(ReleaseVersion.fromTag("v0.6.29"));
        assertNull(ReleaseVersion.fromTag("dev"));
        assertNull(ReleaseVersion.fromTag("android-v0.1.2-beta"));
        assertNull(ReleaseVersion.fromTag("android-v0.1.3/../oops"));
    }

    @Test public void rejectsSameReleaseAndDowngrades() {
        assertFalse(ReleaseVersion.newer("0.1.1", "0.1.1"));
        assertFalse(ReleaseVersion.newer("0.1.0", "0.1.1"));
        assertFalse(ReleaseVersion.newer("0.9.9", "1.0.0"));
        assertTrue(ReleaseVersion.newer("0.1.10", "0.1.9"));
        assertTrue(ReleaseVersion.newer("0.2.0", "0.1.10"));
    }
}
