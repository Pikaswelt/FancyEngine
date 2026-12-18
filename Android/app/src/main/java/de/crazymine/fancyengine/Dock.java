package de.crazymine.fancyengine;

import java.util.ArrayList;
import java.util.Collection;
import java.util.List;
import java.util.Locale;

final class Dock {
    static final int LIMIT = 4;
    private final List<String> pins = new ArrayList<>();

    Dock(String saved, Collection<String> installed) {
        for (String id : saved.split("\n")) {
            if (installed.contains(id) && !pins.contains(id) && pins.size() < LIMIT) pins.add(id);
        }
    }

    boolean contains(String id) { return pins.contains(id); }
    boolean full() { return pins.size() == LIMIT; }
    String at(int index) { return index < pins.size() ? pins.get(index) : null; }
    String save() { return String.join("\n", pins); }

    void toggle(String id) {
        if (!pins.remove(id) && !full()) pins.add(id);
    }

    void replace(int index, String id) {
        if (!contains(id)) pins.set(index, id);
    }

    static boolean matches(String label, String query) {
        return label.toLowerCase(Locale.GERMAN).contains(query.trim().toLowerCase(Locale.GERMAN));
    }
}
