package de.crazymine.fancyengine;

import android.appwidget.*;
import android.content.pm.PackageManager;
import android.graphics.drawable.Drawable;
import android.os.Build;
import android.text.*;
import android.view.*;
import android.widget.*;
import java.text.Collator;
import java.util.*;
import static android.view.ViewGroup.LayoutParams.*;

/** Widget selection with real previews: FancyEngine's own, those of other apps and the user's designs. */
final class WidgetPicker {
    static final int FANCY = 0, APPS = 1, OWN = 2;
    private static final String[] TABS = {"FancyEngine", "Apps", "Eigene"};
    private final HomeActivity home;
    private final LinearLayout body, tabs;
    private final ScrollView scroll;
    private int tab;
    private List<Group> groups;
    private String query = "";

    private static final class Group {
        String label;
        Drawable icon;
        boolean open;
        final List<AppWidgetProviderInfo> widgets = new ArrayList<>();
        final List<String> names = new ArrayList<>();
    }

    WidgetPicker(HomeActivity home, int tab) {
        this.home = home;
        LinearLayout layout = home.sheet("Widgets");
        tabs = home.box(false);
        layout.addView(tabs, MATCH_PARENT, WRAP_CONTENT);
        scroll = new ScrollView(home);
        body = home.box(true);
        body.setGravity(Gravity.START);
        scroll.addView(body, MATCH_PARENT, WRAP_CONTENT);
        layout.addView(scroll, new LinearLayout.LayoutParams(MATCH_PARENT, 0, 1));
        home.showSheet(layout);
        show(tab);
    }

    private void show(int next) {
        tab = next;
        tabs.removeAllViews();
        for (int i = 0; i < TABS.length; i++) {
            int index = i;
            TextView t = home.button(TABS[i], () -> show(index));
            t.setPadding(home.dp(4), home.dp(6), home.dp(4), home.dp(6));
            if (i == tab) {
                t.setSelected(true);
                t.setTextColor(0xff171824);
                t.setBackground(home.shape(home.accent(), 16));
            }
            home.equal(tabs, t);
        }
        body.removeAllViews();
        scroll.scrollTo(0, 0);
        home.space(body, 10);
        if (tab == FANCY) fancy();
        else if (tab == OWN) own();
        else apps();
    }

    // ---- Cards ----

    private final class Cards {
        private final LinearLayout parent;
        private final int columns = home.getResources().getConfiguration().screenWidthDp >= 600 ? 3 : 2;
        private LinearLayout row;
        private int count;

        Cards(LinearLayout parent) { this.parent = parent; }

        LinearLayout add(String title, String detail, View preview, boolean active, Runnable tap) {
            if (count++ % columns == 0) {
                row = home.box(false);
                row.setGravity(Gravity.TOP);
                parent.addView(row, MATCH_PARENT, WRAP_CONTENT);
            }
            LinearLayout card = home.box(true);
            card.setPadding(home.dp(10), home.dp(10), home.dp(10), home.dp(10));
            android.graphics.drawable.GradientDrawable shape = home.shape(0x24ffffff, 18);
            if (active) shape.setStroke(home.dp(2), home.accent());
            card.setBackground(shape);
            card.addView(preview, MATCH_PARENT, home.dp(112));
            home.space(card, 8);
            TextView name = home.label(title, 14, 0xffffffff);
            name.setGravity(Gravity.CENTER);
            name.setMaxLines(2);
            name.setEllipsize(TextUtils.TruncateAt.END);
            card.addView(name, MATCH_PARENT, WRAP_CONTENT);
            TextView info = home.label(detail, 12, active ? home.accent() : 0xffc6c7d2);
            info.setGravity(Gravity.CENTER);
            card.addView(info, MATCH_PARENT, WRAP_CONTENT);
            card.setContentDescription(title + ", " + detail);
            home.action(card, tap);
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1);
            p.setMargins(home.dp(4), home.dp(4), home.dp(4), home.dp(4));
            row.addView(card, p);
            return card;
        }

        /** Keeps a single card at column width. */
        void end() {
            while (count % columns != 0) {
                LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, 1, 1);
                p.setMargins(home.dp(4), 0, home.dp(4), 0);
                row.addView(new Space(home), p);
                count++;
            }
        }
    }

    // ---- FancyEngine ----

    private void fancy() {
        Cards cards = new Cards(body);
        HomeItems board = home.items();
        for (String id : new String[]{HomeItems.CLOCK, HomeItems.SOUND, HomeItems.MEDIA, HomeItems.MONTH,
                HomeItems.COUNTDOWN, HomeItems.POWER}) {
            boolean present = board.contains(id);
            Preview preview = new Preview(home, home.widgetView(id), home.widgetWidth(id),
                    id.equals(HomeItems.SOUND) ? home.dp(90) : 0);
            cards.add(home.itemName(id), present ? "Aktiv · Tippen entfernt" : "Tippen zum Hinzufügen", preview, present, () -> {
                if (id.equals(HomeItems.COUNTDOWN) && !present) home.countdown();
                else home.toggleItem(id);
            });
        }
        cards.end();
        home.space(body, 12);
        body.addView(home.shortcut("App auf den Startbildschirm legen", R.drawable.apps, () -> {
            home.drawer();
            home.note("App gedrückt halten und „Auf Startbildschirm“ wählen");
        }), MATCH_PARENT, WRAP_CONTENT);
        home.space(body, 8);
        body.addView(home.shortcut("Anordnen und Größe ändern", R.drawable.arrange, home::arrange), MATCH_PARENT, WRAP_CONTENT);
        home.space(body, 12);
    }

    // ---- The user's designs ----

    private void own() {
        body.addView(home.shortcut("Neues Widget erstellen", R.drawable.plus, () -> new OwnEditor(home, null)),
                MATCH_PARENT, WRAP_CONTENT);
        home.space(body, 8);
        List<String> ids = home.ownWidgets();
        if (ids.isEmpty()) {
            TextView hint = home.label("Gestalte Karten mit Text, Uhrzeit, Akku, Countdown oder Bild und lege fest, was beim Antippen passiert.",
                    14, 0xffc6c7d2);
            hint.setPadding(home.dp(8), home.dp(8), home.dp(8), home.dp(8));
            body.addView(hint, MATCH_PARENT, WRAP_CONTENT);
            return;
        }
        Cards cards = new Cards(body);
        HomeItems board = home.items();
        for (String id : ids) {
            boolean present = board.contains(id);
            View card = cards.add(home.itemName(id), present ? "Aktiv" : "Nicht auf dem Startbildschirm",
                    new Preview(home, home.widgetView(id), home.widgetWidth(id), 0), present, () -> menu(id));
            card.setOnLongClickListener(v -> { new OwnEditor(home, id); return true; });
        }
        cards.end();
        home.space(body, 12);
    }

    private void menu(String id) {
        boolean present = home.items().contains(id);
        new android.app.AlertDialog.Builder(home).setTitle(home.itemName(id)).setItems(new String[]{
                present ? "Vom Startbildschirm entfernen" : "Auf Startbildschirm", "Bearbeiten", "Löschen"}, (d, i) -> {
            if (i == 0) home.toggleItem(id);
            else if (i == 1) new OwnEditor(home, id);
            else new android.app.AlertDialog.Builder(home).setTitle(home.itemName(id) + " löschen?")
                        .setMessage("Das Widget wird aus allen Profilen entfernt.")
                        .setPositiveButton("Löschen", (dialog, which) -> { home.deleteOwn(id); show(OWN); })
                        .setNegativeButton("Abbrechen", null).show();
        }).show();
    }

    // ---- Other apps ----

    private void apps() {
        EditText search = new EditText(home);
        search.setHint("Apps und Widgets suchen");
        search.setSingleLine();
        search.setText(query);
        search.setPadding(home.dp(18), 0, home.dp(18), 0);
        search.setBackground(home.shape(0x22ffffff, 16));
        search.setCompoundDrawablesWithIntrinsicBounds(R.drawable.search, 0, 0, 0);
        search.setCompoundDrawablePadding(home.dp(10));
        body.addView(search, MATCH_PARENT, home.dp(50));
        home.space(body, 8);
        LinearLayout list = home.box(true);
        body.addView(list, MATCH_PARENT, WRAP_CONTENT);
        search.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int start, int count, int after) { }
            public void onTextChanged(CharSequence s, int start, int before, int count) {
                query = s.toString();
                if (groups != null) fill(list);
            }
            public void afterTextChanged(Editable s) { }
        });
        if (groups != null) { fill(list); return; }
        list.addView(home.label("Widgets werden geladen …", 14, 0xffc6c7d2));
        home.background(() -> {
            List<Group> result = load();
            home.runOnUiThread(() -> {
                groups = result;
                if (list.isAttachedToWindow()) fill(list);
            });
        });
    }

    private List<Group> load() {
        PackageManager pm = home.getPackageManager();
        Map<String, Group> found = new HashMap<>();
        for (AppWidgetProviderInfo info : AppWidgetManager.getInstance(home).getInstalledProviders()) {
            if ((info.widgetCategory & AppWidgetProviderInfo.WIDGET_CATEGORY_HOME_SCREEN) == 0) continue;
            if (Build.VERSION.SDK_INT >= 28 &&
                    (info.widgetFeatures & AppWidgetProviderInfo.WIDGET_FEATURE_HIDE_FROM_PICKER) != 0) continue;
            String name = info.provider.getPackageName();
            Group group = found.get(name);
            if (group == null) {
                group = new Group();
                try {
                    android.content.pm.ApplicationInfo app = pm.getApplicationInfo(name, 0);
                    group.label = app.loadLabel(pm).toString();
                    group.icon = app.loadIcon(pm);
                } catch (PackageManager.NameNotFoundException hidden) {
                    group.label = info.loadLabel(pm);
                    group.icon = pm.getDefaultActivityIcon();
                }
                found.put(name, group);
            }
            group.widgets.add(info);
            group.names.add(info.loadLabel(pm));
        }
        List<Group> result = new ArrayList<>(found.values());
        Collator order = Collator.getInstance(Locale.GERMAN);
        result.sort((a, b) -> order.compare(a.label, b.label));
        return result;
    }

    private void fill(LinearLayout list) {
        list.removeAllViews();
        List<Group> hits = new ArrayList<>();
        for (Group g : groups) {
            boolean match = query.trim().isEmpty() || Dock.matches(g.label, query);
            for (String name : g.names) match |= Dock.matches(name, query);
            if (match) hits.add(g);
        }
        if (hits.isEmpty()) {
            list.addView(home.label(groups.isEmpty() ? "Keine App bietet Widgets an." : "Nichts gefunden", 14, 0xffc6c7d2));
            return;
        }
        for (Group g : hits) section(list, g, g.open || (!query.trim().isEmpty() && hits.size() <= 3));
        home.space(list, 12);
    }

    private void section(LinearLayout list, Group g, boolean open) {
        LinearLayout header = home.box(false);
        header.setPadding(home.dp(12), home.dp(8), home.dp(12), home.dp(8));
        header.setBackground(home.shape(0x24ffffff, 18));
        ImageView icon = new ImageView(home);
        icon.setImageDrawable(g.icon);
        header.addView(icon, home.dp(40), home.dp(40));
        LinearLayout text = home.box(true);
        text.setGravity(Gravity.START);
        text.setPadding(home.dp(12), 0, 0, 0);
        text.addView(home.label(g.label, 16, 0xffffffff));
        int n = g.widgets.size();
        text.addView(home.label(n == 1 ? "1 Widget" : n + " Widgets", 12, 0xffc6c7d2));
        header.addView(text, new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1));
        ImageView arrow = new ImageView(home);
        arrow.setImageResource(R.drawable.expand);
        header.addView(arrow);
        list.addView(header, MATCH_PARENT, WRAP_CONTENT);
        LinearLayout content = home.box(true);
        list.addView(content, MATCH_PARENT, WRAP_CONTENT);
        home.space(list, 8);
        boolean[] shown = {false};
        Runnable toggle = () -> {
            shown[0] = !shown[0];
            arrow.setRotation(shown[0] ? 180 : 0);
            header.setContentDescription(g.label + (shown[0] ? ", geöffnet" : ", geschlossen"));
            content.removeAllViews();
            if (!shown[0]) return;
            Cards cards = new Cards(content);
            for (int i = 0; i < n; i++) {
                AppWidgetProviderInfo info = g.widgets.get(i);
                int[] cells = cells(info);
                cards.add(g.names.get(i), cells[0] + " × " + cells[1], preview(info, cells), false, () -> home.bindWidget(info));
            }
            cards.end();
        };
        home.action(header, () -> {
            toggle.run();
            g.open = shown[0];
        });
        if (open) toggle.run();
    }

    static int[] cells(AppWidgetProviderInfo info) {
        float density = android.content.res.Resources.getSystem().getDisplayMetrics().density;
        int w = TileSize.cells(Math.round(info.minWidth / density)), h = TileSize.cells(Math.round(info.minHeight / density));
        if (Build.VERSION.SDK_INT >= 31) {
            if (info.targetCellWidth > 0) w = info.targetCellWidth;
            if (info.targetCellHeight > 0) h = info.targetCellHeight;
        }
        return new int[]{w, h};
    }

    /** Uses the app's live preview layout when it has one, otherwise its preview picture, otherwise its icon. */
    private View preview(AppWidgetProviderInfo info, int[] cells) {
        int w = home.dp(cells[0] * 74), h = home.dp(cells[1] * 84);
        FrameLayout frame = new FrameLayout(home);
        View live = live(info);
        if (live != null) {
            frame.addView(new Preview(home, live, w, h), MATCH_PARENT, MATCH_PARENT);
            return frame;
        }
        picture(frame, info);
        return frame;
    }

    private void picture(FrameLayout frame, AppWidgetProviderInfo info) {
        ImageView image = new ImageView(home);
        image.setScaleType(ImageView.ScaleType.FIT_CENTER);
        frame.addView(image, MATCH_PARENT, MATCH_PARENT);
        home.background(() -> {
            Drawable picture = null;
            try {
                picture = info.loadPreviewImage(home, 0);
                if (picture == null) picture = info.loadIcon(home, 0);
            } catch (RuntimeException | OutOfMemoryError broken) { /* The card still shows name and size. */ }
            Drawable result = picture;
            home.runOnUiThread(() -> { if (result != null) image.setImageDrawable(result); });
        });
    }

    private View live(AppWidgetProviderInfo info) {
        if (Build.VERSION.SDK_INT < 31) return null;
        try {
            RemoteViews generated = Build.VERSION.SDK_INT >= 35
                    && (info.generatedPreviewCategories & AppWidgetProviderInfo.WIDGET_CATEGORY_HOME_SCREEN) != 0
                    ? AppWidgetManager.getInstance(home).getWidgetPreview(info.provider, info.getProfile(),
                            AppWidgetProviderInfo.WIDGET_CATEGORY_HOME_SCREEN) : null;
            if (generated == null && info.previewLayout == 0) return null;
            AppWidgetProviderInfo copy = info.clone();
            if (info.previewLayout != 0) copy.initialLayout = info.previewLayout;
            AppWidgetHostView view = new AppWidgetHostView(home);
            view.setAppWidget(-1, copy);
            view.updateAppWidget(generated);
            return view;
        } catch (RuntimeException unavailable) { return null; }
    }
}
