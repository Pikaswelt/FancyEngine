package de.crazymine.fancyengine;

import org.junit.Test;
import static org.junit.Assert.*;

public final class GesturesTest {
    @Test public void onlyClearSwipesCount() {
        assertEquals(Gestures.Move.UP, Gestures.swipe(10, -200, 100));
        assertEquals(Gestures.Move.DOWN, Gestures.swipe(-10, 200, 100));
        assertEquals(Gestures.Move.LEFT, Gestures.swipe(-200, 30, 100));
        assertEquals(Gestures.Move.RIGHT, Gestures.swipe(200, 30, 100));
        assertNull(Gestures.swipe(50, 60, 100));
        assertNull(Gestures.swipe(150, 160, 100));
    }

    @Test public void unknownSettingsFallBackToTheDefault() {
        assertEquals(Gestures.Act.APPS, Gestures.action(null, Gestures.Move.UP));
        assertEquals(Gestures.Act.APPS, Gestures.action("REMOVED", Gestures.Move.UP));
        assertEquals(Gestures.Act.NONE, Gestures.action("NONE", Gestures.Move.UP));
    }
}
