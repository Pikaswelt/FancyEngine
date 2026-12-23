package de.crazymine.fancyengine;

import org.junit.Test;
import static org.junit.Assert.*;

public final class TileSizeTest {
    @Test public void changingOneSideKeepsTheContentUndistorted() {
        assertEquals(1f, TileSize.fit(200, 100, 200, 100), 0);
        assertEquals(1f, TileSize.fit(200, 100, 400, 100), 0);
        assertEquals(1f, TileSize.fit(200, 100, 200, 300), 0);
        assertEquals(2f, TileSize.fit(200, 100, 400, 200), 0);
        assertEquals(.5f, TileSize.fit(200, 100, 100, 300), 0);
        assertEquals(1f, TileSize.fit(0, 0, 100, 300), 0);
    }

    @Test public void sizeStaysOnTheScreen() {
        assertEquals(40f, TileSize.clamp(-20, 40, 300), 0);
        assertEquals(300f, TileSize.clamp(900, 40, 300), 0);
        assertEquals(30f, TileSize.clamp(10, 40, 30), 0);
    }

    @Test public void androidSizesBecomeCells() {
        assertEquals(1, TileSize.cells(40));
        assertEquals(2, TileSize.cells(110));
        assertEquals(4, TileSize.cells(250));
        assertEquals(1, TileSize.cells(0));
    }
}
