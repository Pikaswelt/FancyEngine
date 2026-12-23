package de.crazymine.fancyengine;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

final class HomeItems {
    static final String CLOCK = "clock", SOUND = "sound", MONTH = "month",
            MEDIA = "media", POWER = "power", COUNTDOWN = "countdown", APP = "app:", WIDGET = "widget:", OWN = "own:";
    private final List<String> order = new ArrayList<>();

    HomeItems(String saved, int legacyWidget) {
        if (saved == null) {
            add(CLOCK);
            if (legacyWidget >= 0) add(WIDGET + legacyWidget);
        } else {
            for (String id : saved.split("\n")) add(id);
        }
    }

    boolean contains(String id) { return order.contains(id); }
    List<String> all() { return Collections.unmodifiableList(order); }
    String save() { return String.join("\n", order); }
    void add(String id) {
        if (!id.isEmpty() && !contains(id)) order.add(id);
    }
    void remove(String id) { order.remove(id); }
    void move(String id, int position) {
        if (position < 0 || position >= order.size() || !order.remove(id)) return;
        order.add(position, id);
    }
}
