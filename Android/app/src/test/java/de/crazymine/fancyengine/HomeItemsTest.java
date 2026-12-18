package de.crazymine.fancyengine;

import org.junit.Test;
import static org.junit.Assert.*;

public final class HomeItemsTest {
    @Test public void initialLayoutKeepsTheOldClockAndAndroidWidget() {
        assertEquals("clock\nwidget:17", new HomeItems(null, 17).save());
        assertEquals("clock", new HomeItems(null, -1).save());
        assertEquals("", new HomeItems("", 17).save());
    }

    @Test public void ordersShortcutsAndWidgetsWithoutDuplicates() {
        HomeItems board = new HomeItems(null, 5);
        board.add("app:music/Player");
        board.add(HomeItems.SOUND);
        board.add(HomeItems.SOUND);
        board.move(HomeItems.SOUND, 0);
        board.move("clock", 3);
        board.remove("widget:5");
        assertEquals("sound\napp:music/Player\nclock", board.save());
        HomeItems reload = new HomeItems(board.save(), 5);
        assertEquals(board.save(), reload.save());
        reload.remove("clock");
        assertTrue(board.contains("clock"));
    }

    @Test public void outOfRangeDropDoesNotLoseItems() {
        HomeItems board = new HomeItems("clock\nmonth", -1);
        board.move("clock", -1);
        board.move("month", 2);
        board.move("power", 0);
        assertEquals("clock\nmonth", board.save());
    }
}
