package de.crazymine.fancyengine;

/** Swipes and taps on the home screen and what they can do. */
final class Gestures {
    private Gestures() { }

    enum Move {
        UP("Nach oben wischen", Act.APPS), DOWN("Nach unten wischen", Act.NOTIFICATIONS),
        LEFT("Nach links wischen", Act.NEXT_PROFILE), RIGHT("Nach rechts wischen", Act.PREVIOUS_PROFILE),
        DOUBLE_TAP("Doppelt tippen", Act.CONTROLS);
        final String label;
        final Act initial;
        Move(String label, Act initial) { this.label = label; this.initial = initial; }
    }

    enum Act {
        NONE("Nichts"), APPS("Alle Apps"), SEARCH("Apps suchen"), CONTROLS("Kontrollzentrum"),
        WIDGETS("Widgets"), ARRANGE("Anordnen"), NEXT_PROFILE("Nächstes Profil"),
        PREVIOUS_PROFILE("Voriges Profil"), NOTIFICATIONS("Benachrichtigungen"),
        QUICK_SETTINGS("Schnelleinstellungen"), RECENTS("Letzte Apps"), LOCK("Bildschirm sperren");
        final String label;
        Act(String label) { this.label = label; }
    }

    /** Direction of a clear swipe, or null for short and diagonal movements. */
    static Move swipe(float dx, float dy, float distance) {
        float x = Math.abs(dx), y = Math.abs(dy);
        if (Math.max(x, y) < distance || Math.max(x, y) < 1.5f * Math.min(x, y)) return null;
        if (x > y) return dx < 0 ? Move.LEFT : Move.RIGHT;
        return dy < 0 ? Move.UP : Move.DOWN;
    }

    static Act action(String saved, Move move) {
        for (Act act : Act.values()) if (act.name().equals(saved)) return act;
        return move.initial;
    }
}
