package de.crazymine.fancyengine;

import org.junit.Test;
import java.util.Arrays;
import java.util.List;
import static org.junit.Assert.*;

public final class DockTest {
    private final List<String> apps = Arrays.asList("a", "b", "c", "d", "e");

    @Test public void restoresOnlyUniqueInstalledApps() {
        Dock dock = new Dock("a\na\ngone\nb", apps);
        assertEquals("a\nb", dock.save());
        assertNull(dock.at(2));
    }

    @Test public void fullDockRequiresExplicitReplacement() {
        Dock dock = new Dock("a\nb", apps);
        dock.toggle("c");
        dock.toggle("d");
        assertTrue(dock.full());
        dock.toggle("e");
        assertFalse(dock.contains("e"));
        dock.replace(1, "e");
        assertEquals("e", dock.at(1));
        Dock restored = new Dock(dock.save(), apps);
        restored.toggle("a");
        assertEquals("e\nc\nd", restored.save());
        assertEquals("a\ne\nc\nd", dock.save());
    }

    @Test public void matchesGermanLabelsIgnoringCaseAndSpace() {
        assertTrue(Dock.matches("BÜRO", "  bür "));
        assertFalse(Dock.matches("BÜRO", "Telefon"));
    }
}
