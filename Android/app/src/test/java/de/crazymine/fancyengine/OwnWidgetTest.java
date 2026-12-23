package de.crazymine.fancyengine;

import java.time.LocalDateTime;
import org.junit.Test;
import static org.junit.Assert.*;

public final class OwnWidgetTest {
    private final LocalDateTime now = LocalDateTime.of(2026, 12, 23, 9, 5);

    @Test public void fillsLiveValues() {
        assertEquals("09:05 · Mittwoch, 23. Dezember 2026", OwnWidget.fill("{zeit} · {tag}, {datum}", now, 80, "Alltag"));
        assertEquals("80 % Gaming", OwnWidget.fill("{akku} {profil}", now, 80, "Gaming"));
        assertEquals("–", OwnWidget.fill("{akku}", now, -1, ""));
    }

    @Test public void countsDaysAndKeepsInvalidDatesReadable() {
        assertEquals("Noch 8 Tage", OwnWidget.fill("Noch {tage:31.12.2026} Tage", now, 0, ""));
        assertEquals("2 1", OwnWidget.fill("{tage:25.12.2026} {tage:22.12.2026}", now, 0, ""));
        assertEquals("{tage:45.13.2026} {was}", OwnWidget.fill("{tage:45.13.2026} {was}", now, 0, ""));
    }

    @Test public void namesComeFromTheFirstLine() {
        assertEquals("Uhrzeit", OwnWidget.name("\n{zeit}\nHallo"));
        assertEquals("Eigenes Widget", OwnWidget.name(" \n "));
        assertEquals(28, OwnWidget.name("abcdefghijklmnopqrstuvwxyzabcdefghijkl").length());
    }
}
