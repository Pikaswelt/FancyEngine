package de.crazymine.fancyengine;

import android.annotation.SuppressLint;
import android.app.*;
import android.app.role.RoleManager;
import android.appwidget.*;
import android.content.*;
import android.content.pm.*;
import android.graphics.*;
import android.graphics.drawable.*;
import android.media.AudioManager;
import android.media.MediaMetadataRetriever;
import android.net.Uri;
import android.os.*;
import android.provider.*;
import android.text.*;
import android.view.*;
import android.view.inputmethod.*;
import android.widget.*;
import java.io.*;
import java.text.Collator;
import java.util.*;
import java.util.concurrent.*;

import static android.view.ViewGroup.LayoutParams.*;

public final class HomeActivity extends Activity {
    private static final String[] PROFILES = {"Alltag", "Arbeit", "Gaming"};
    private static final int[] ACCENTS = {0xffffba74, 0xff9adcf9, 0xffc7b1ff};
    private static final int WHITE = Color.WHITE;
    private static final int PHOTO = 20, BIND = 21, CONFIGURE = 22, VIDEO = 23, OWN_PICTURE = 24;
    private final ExecutorService worker = Executors.newFixedThreadPool(2);
    private final Map<String, Entry> apps = new LinkedHashMap<>();
    private AppIcons icons;
    private AppAdapter adapter;
    private SharedPreferences prefs;
    private AppWidgetHost widgets;
    private AppWidgetManager manager;
    private FrameLayout root, content;
    private ImageView wallpaper;
    private VideoBackdrop video;
    private Bitmap still, preview;
    private boolean videoReady;
    private View panel;
    private LinearLayout appSheet;
    private GridView grid;
    private EditText search;
    private int profile, generation, pictureGeneration;
    private boolean ready, rebuildOnClose;
    private Dock dock;
    private float downX, downY, tapX, tapY;
    private long tapTime;
    private boolean gesture;
    /** Directions a view under the finger needs for its own scrolling. */
    private final EnumSet<Gestures.Move> claimed = EnumSet.noneOf(Gestures.Move.class);

    private static class Entry {
        final String id, label;
        final ResolveInfo info;
        Entry(ResolveInfo info, PackageManager pm) {
            this.info = info;
            ActivityInfo a = info.activityInfo;
            id = new ComponentName(a.packageName, a.name).flattenToString();
            label = info.loadLabel(pm).toString();
        }
    }

    @Override protected void attachBaseContext(Context base) {
        android.content.res.Configuration config = new android.content.res.Configuration(
                base.getResources().getConfiguration());
        config.setLocale(Locale.GERMANY);
        super.attachBaseContext(base.createConfigurationContext(config));
    }

    @Override public void onCreate(Bundle state) {
        Locale.setDefault(Locale.GERMANY);
        super.onCreate(state);
        prefs = getSharedPreferences("home", MODE_PRIVATE);
        profile = prefs.getInt("profile", 0);
        widgets = new AppWidgetHost(this, 100);
        manager = AppWidgetManager.getInstance(this);
        if (Build.VERSION.SDK_INT >= 30) getWindow().setDecorFitsSystemWindows(false);
        root = new FrameLayout(this);
        video = new VideoBackdrop(this, () -> {
            videoReady = false;
            displayPicture();
            note("Video nicht abspielbar. Bitte ein anderes Video wählen.");
        }, () -> {
            videoReady = true;
            displayPicture();
        });
        root.addView(video, MATCH_PARENT, MATCH_PARENT);
        wallpaper = new ImageView(this);
        wallpaper.setScaleType(ImageView.ScaleType.MATRIX);
        wallpaper.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob) -> framePicture());
        root.addView(wallpaper, MATCH_PARENT, MATCH_PARENT);
        View shade = new View(this);
        shade.setBackground(new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{0x77050914, 0x00050914, 0x75050914}));
        root.addView(shade, MATCH_PARENT, MATCH_PARENT);
        content = new FrameLayout(this);
        root.addView(content, MATCH_PARENT, MATCH_PARENT);
        if (Build.VERSION.SDK_INT >= 30) {
            root.setOnApplyWindowInsetsListener((v, insets) -> {
                Insets i = insets.getInsets(WindowInsets.Type.systemBars() |
                        WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                content.setPadding(i.left, i.top, i.right, i.bottom);
                return insets;
            });
        }
        setContentView(root);
        icons = new AppIcons(this, dp(46));
        watchApps();
        loadPicture();
        home();
        if (Build.VERSION.SDK_INT >= 33) {
            getOnBackInvokedDispatcher().registerOnBackInvokedCallback(
                    android.window.OnBackInvokedDispatcher.PRIORITY_DEFAULT, this::back);
        }
    }

    int waveValue(String property, int fallback) {
        return prefs.getInt(key("wave." + property), fallback);
    }

    void saveWave(boolean flow, boolean idle, int points, int sensitivity) {
        prefs.edit().putInt(key("wave.flow"), flow ? 1 : 0).putInt(key("wave.idle"), idle ? 1 : 0)
                .putInt(key("wave.points"), points).putInt(key("wave.sensitivity"), sensitivity).apply();
    }

    private String key(String name) { return name + profile; }
    int accent() { return ACCENTS[profile]; }
    int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }
    void note(String text) { Toast.makeText(this, text, Toast.LENGTH_SHORT).show(); }
    LinearLayout box(boolean vertical) {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(vertical ? LinearLayout.VERTICAL : LinearLayout.HORIZONTAL);
        l.setGravity(Gravity.CENTER);
        return l;
    }

    GradientDrawable shape(int color, int radius) {
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(color);
        bg.setCornerRadius(dp(radius));
        bg.setStroke(dp(1), 0x24ffffff);
        return bg;
    }

    TextView label(String name, int size, int color) {
        TextView t = new TextView(this);
        t.setText(name);
        t.setTextSize(size);
        t.setTextColor(color);
        t.setGravity(Gravity.CENTER_VERTICAL);
        return t;
    }

    void action(View v, Runnable click) {
        v.setFocusable(true);
        v.setOnClickListener(ignored -> click.run());
        v.setForeground(new RippleDrawable(android.content.res.ColorStateList.valueOf(0x33ffffff),
                null, shape(WHITE, 18)));
    }

    ImageView tool(String description, int symbol, Runnable tap) {
        ImageView v = new ImageView(this);
        v.setContentDescription(description);
        v.setTooltipText(description);
        v.setImageResource(symbol);
        v.setScaleType(ImageView.ScaleType.CENTER);
        v.setMinimumHeight(dp(48));
        v.setMinimumWidth(dp(48));
        action(v, tap);
        return v;
    }

    TextView button(String name, Runnable click) {
        TextView t = label(name, 15, WHITE);
        t.setGravity(Gravity.CENTER);
        t.setMinHeight(dp(48));
        t.setBackground(shape(0x1affffff, 16));
        t.setPadding(dp(15), dp(6), dp(15), dp(6));
        action(t, click);
        return t;
    }

    void equal(LinearLayout row, View v) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1);
        p.setMargins(dp(2), dp(3), dp(2), dp(3));
        row.addView(v, p);
    }

    void space(LinearLayout parent, int height) {
        parent.addView(new Space(this), 1, dp(height));
    }

    void open(Intent intent) {
        try {
            startActivity(intent);
        } catch (ActivityNotFoundException | SecurityException e) {
            note("Auf diesem Gerät nicht verfügbar");
        }
    }

    private void refresh() {
        int request = ++generation;
        worker.execute(() -> {
            PackageManager pm = getPackageManager();
            List<Entry> result = new ArrayList<>();
            Intent query = new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER);
            for (ResolveInfo info : pm.queryIntentActivities(query, 0)) {
                if (!getPackageName().equals(info.activityInfo.packageName)) result.add(new Entry(info, pm));
            }
            Collator order = Collator.getInstance(Locale.GERMAN);
            result.sort((a,b) -> order.compare(a.label, b.label));
            runOnUiThread(() -> {
                if (isDestroyed() || request != generation) return;
                apps.clear();
                for (Entry entry : result) apps.put(entry.id, entry);
                ready = true;
                readDock();
                if (panel == null) home();
                else rebuildOnClose = true;
                if (grid != null) filter();
                // Warm the first screen without holding up startup or a tap on Apps.
                for (int i = 0; i < Math.min(result.size(), 28); i++) {
                    Entry entry = result.get(i);
                    icons.bind(entry.id, entry.info, null);
                }
                Looper.myQueue().addIdleHandler(() -> {
                    if (!isDestroyed() && panel == null && appSheet == null) buildDrawer();
                    return false;
                });
            });
        });
    }

    private void readDock() {
        String saved = prefs.getString(key("dock"), null);
        if (saved == null) {
            Dock initial = new Dock("", apps.keySet());
            Intent[] defaults = {
                new Intent(Intent.ACTION_DIAL, Uri.parse("tel:")),
                new Intent(Intent.ACTION_SENDTO, Uri.parse("smsto:")),
                new Intent(Intent.ACTION_VIEW, Uri.parse("https://crazymine.de")),
                new Intent(MediaStore.INTENT_ACTION_STILL_IMAGE_CAMERA),
                new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_APP_EMAIL),
                new Intent(Settings.ACTION_SETTINGS)
            };
            for (Intent intent : defaults) {
                ResolveInfo match = getPackageManager().resolveActivity(intent, PackageManager.MATCH_DEFAULT_ONLY);
                if (match == null) continue;
                for (Entry e : apps.values()) {
                    if (e.info.activityInfo.packageName.equals(match.activityInfo.packageName)) {
                        if (!initial.contains(e.id)) initial.toggle(e.id);
                        break;
                    }
                }
            }
            saved = initial.save();
        }
        dock = new Dock(saved, apps.keySet());
    }

    private void launch(Entry e) {
        open(Intent.makeMainActivity(ComponentName.unflattenFromString(e.id)));
        closePanel();
    }

    private void saveDock() {
        prefs.edit().putString(key("dock"), dock.save()).apply();
        closePanel();
        home();
    }

    private void options(Entry e) {
        getSystemService(InputMethodManager.class).hideSoftInputFromWindow(root.getWindowToken(), 0);
        boolean pinned = dock.contains(e.id);
        String pin = pinned ? "Aus Dock entfernen" : dock.full() ? "Im Dock ersetzen …" : "Ins Dock legen";
        String id = HomeItems.APP + e.id;
        String placement = items().contains(id) ? "Vom Startbildschirm entfernen" : "Auf Startbildschirm";
        new AlertDialog.Builder(this).setTitle(e.label).setItems(new String[]{placement, pin, "Anordnen", "App-Info"}, (d, i) -> {
            if (i == 0) toggleItem(id);
            else if (i == 2) arrange();
            else if (i == 3) {
                open(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        Uri.fromParts("package", e.info.activityInfo.packageName, null)));
            } else if (!pinned && dock.full()) {
                String[] names = new String[Dock.LIMIT];
                for (int j = 0; j < names.length; j++) names[j] = apps.get(dock.at(j)).label;
                new AlertDialog.Builder(this).setTitle("Welche App ersetzen?").setItems(names, (dialog, pos) -> {
                    dock.replace(pos, e.id);
                    saveDock();
                }).show();
            } else {
                dock.toggle(e.id);
                saveDock();
            }
        }).show();
    }

    private TextClock clock(String format, int size) {
        TextClock t = new TextClock(this);
        t.setFormat12Hour(format);
        t.setFormat24Hour(format);
        t.setTextSize(size);
        t.setTextLocale(Locale.GERMANY);
        t.setTextColor(WHITE);
        t.setIncludeFontPadding(false);
        t.setShadowLayer(dp(6), 0, dp(1), 0xaa000000);
        return t;
    }

    private View clockWidget() {
        LinearLayout area = box(true);
        area.setGravity(Gravity.START | Gravity.CENTER_VERTICAL);
        area.setPadding(dp(12), 0, dp(12), 0);
        boolean compact = getResources().getConfiguration().screenHeightDp < 520;

        TextClock day = clock("EEEE", 11);
        day.setAllCaps(true);
        day.setLetterSpacing(0.23f);
        area.addView(day);
        TextClock time = clock("HH:mm", compact ? 48 : 67);
        time.setTypeface(Typeface.create("sans-serif-light", Typeface.NORMAL));
        action(time, () -> open(new Intent(AlarmClock.ACTION_SHOW_ALARMS)));
        area.addView(time);
        space(area, 2);
        View line = new View(this);
        line.setBackgroundColor(accent());
        area.addView(line, dp(30), dp(2));
        TextClock date = clock("d. MMMM yyyy", 12);
        date.setAllCaps(true);
        date.setLetterSpacing(0.14f);
        date.setGravity(Gravity.CENTER_VERTICAL);
        action(date, () -> open(new Intent(Intent.ACTION_VIEW,
                CalendarContract.CONTENT_URI.buildUpon().appendPath("time")
                        .appendPath(Long.toString(System.currentTimeMillis())).build())));
        area.addView(date, WRAP_CONTENT, dp(48));
        return area;
    }

    private void home() {
        content.removeAllViews();
        LinearLayout base = box(true);
        base.setPadding(dp(14), dp(10), dp(14), dp(14));
        content.addView(base, MATCH_PARENT, MATCH_PARENT);
        ScrollView scroll = new ScrollView(this);
        surface = new DesktopSurface(this, prefs, profile, scroll);
        scroll.addView(surface);
        base.addView(scroll, new LinearLayout.LayoutParams(MATCH_PARENT, 0, 1));
        desktop = scroll;
        scroll.setFillViewport(true);
        populate(surface);
        LinearLayout bar = box(false);
        dockBar = bar;
        GradientDrawable glass = new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{0xe52c2c3b, 0xef121420});
        glass.setCornerRadius(dp(23));
        glass.setStroke(dp(1), 0x44ffffff);
        bar.setBackground(glass);
        bar.setElevation(dp(9));
        bar.setPadding(dp(6), dp(3), dp(6), dp(3));
        base.addView(bar, getResources().getConfiguration().screenWidthDp >= 440 ? dp(392) : MATCH_PARENT, WRAP_CONTENT);
        ImageView all = tool("Apps", R.drawable.apps, this::drawer);
        GradientDrawable tile = new GradientDrawable(GradientDrawable.Orientation.TL_BR,
                new int[]{accent(), new int[]{0xfff17b41, 0xff367dca, 0xff7649cf}[profile]});
        tile.setCornerRadius(dp(12));
        all.setBackground(new InsetDrawable(tile, dp(5)));
        LinearLayout.LayoutParams slot = new LinearLayout.LayoutParams(dp(48), dp(48));
        bar.addView(all, slot);
        for (int i = 0; i < Dock.LIMIT; i++) {
            Entry e = ready ? apps.get(dock.at(i)) : null;
            if (e == null) {
                ImageView plus = tool("App ins Dock legen", R.drawable.plus, () -> {
                    drawer();
                    note("App gedrückt halten, um sie ins Dock zu legen");
                });
                plus.setImageAlpha(155);
                equal(bar, plus);
            } else {
                ImageView v = new ImageView(this);
                v.setScaleType(ImageView.ScaleType.FIT_CENTER);
                icons.bind(e.id, e.info, v);
                v.setContentDescription(e.label);
                v.setPadding(dp(5), dp(5), dp(5), dp(5));
                action(v, () -> launch(e));
                v.setOnLongClickListener(view -> { options(e); return true; });
                equal(bar, v);
                v.getLayoutParams().height = dp(50);
            }
        }
        View divider = new View(this);
        divider.setBackgroundColor(0x44ffffff);
        bar.addView(divider, dp(1), dp(26));
        bar.addView(tool("Kontrollzentrum", R.drawable.controls, this::controls), dp(48), dp(48));

        editBar = box(false);
        editBar.setBackground(shape(0xf01b1b2b, 22));
        editBar.setPadding(dp(6),0,dp(6),0);
        editBar.setVisibility(View.GONE);
        base.addView(editBar, MATCH_PARENT, dp(62));
        editBar.addView(tool("Hinzufügen", R.drawable.plus, () -> {
            surface.edit(false);
            widgetMenu(WidgetPicker.FANCY);
        }));
        editBar.addView(tool("Inhalt bearbeiten", R.drawable.edit, () -> {
            String id = surface.selection();
            if (id == null) note("Tippe zuerst auf ein Element.");
            else if (id.startsWith(HomeItems.OWN)) { surface.edit(false); new OwnEditor(this, id); }
            else if (id.equals(HomeItems.COUNTDOWN)) { surface.edit(false); countdown(); }
            else note("Dieses Element hat keinen eigenen Inhalt.");
        }));
        editBar.addView(tool("Deckkraft ändern", R.drawable.opacity, () -> surface.fade()));
        editBar.addView(tool("Positionen zurücksetzen", R.drawable.reset, () -> {
            new AlertDialog.Builder(this).setTitle("Positionen zurücksetzen?")
                    .setMessage("Größe, Position und Deckkraft werden für diese Ausrichtung im aktuellen Profil zurückgesetzt.")
                    .setPositiveButton("Zurücksetzen", (d, i) -> surface.reset())
                    .setNegativeButton("Abbrechen", null).show();
        }));
        editBar.addView(tool("Vom Startbildschirm entfernen", R.drawable.close, () -> {
            String id = surface.selection();
            if (id == null) { note("Tippe zuerst auf ein Element."); return; }
            new AlertDialog.Builder(this).setTitle(itemName(id) + " entfernen?")
                    .setPositiveButton("Entfernen", (d, i) -> {
                        surface.edit(false);
                        toggleItem(id);
                        surface.edit(true);
                    }).setNegativeButton("Abbrechen", null).show();
        }));
        TextView done = button("Fertig", () -> surface.edit(false));
        done.setTextColor(accent());
        equal(editBar, done);
    }

    private void closePanel() {
        if (panel == null) return;
        getSystemService(InputMethodManager.class).hideSoftInputFromWindow(root.getWindowToken(), 0);
        panel.animate().cancel();
        if (panel == appSheet) {
            appSheet.setVisibility(View.INVISIBLE);
            search.clearFocus();
            if (search.length() > 0) search.setText("");
            grid.setSelection(0);
        } else content.removeView(panel);
        content.setBackgroundColor(Color.TRANSPARENT);
        content.getChildAt(0).setVisibility(View.VISIBLE);
        panel = null;
        displayPicture();
        if (rebuildOnClose) {
            rebuildOnClose = false;
            home();
        }
    }

    LinearLayout sheet(String title) {
        LinearLayout layout = box(true);
        layout.setGravity(Gravity.TOP);
        layout.setPadding(dp(16), dp(12), dp(16), dp(8));
        LinearLayout header = box(false);
        header.addView(label(title, 25, WHITE), new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1));
        header.addView(tool("Schließen", R.drawable.close, this::closePanel));
        layout.addView(header, MATCH_PARENT, WRAP_CONTENT);
        space(layout, 12);
        return layout;
    }

    void showSheet(LinearLayout layout) {
        closePanel();
        content.getChildAt(0).setVisibility(View.INVISIBLE);
        content.setBackgroundColor(0xaa11121e);
        panel = layout;
        displayPicture();
        if (layout.getParent() == null) content.addView(layout, MATCH_PARENT, MATCH_PARENT);
        layout.setVisibility(View.VISIBLE);
        layout.setTranslationY(dp(24));
        layout.animate().translationY(0).setDuration(140).start();
    }

    void drawer() {
        if (appSheet == null) buildDrawer();
        showSheet(appSheet);
    }

    private void buildDrawer() {
        LinearLayout layout = sheet("Alle Apps");
        appSheet = layout;
        layout.setVisibility(View.INVISIBLE);
        content.addView(layout, MATCH_PARENT, MATCH_PARENT);
        search = new EditText(this);
        search.setHint("Apps suchen");
        search.setSingleLine();
        search.setImeOptions(EditorInfo.IME_ACTION_SEARCH);
        search.setPadding(dp(18), 0, dp(18), 0);
        search.setBackground(shape(0x22ffffff, 16));
        search.setCompoundDrawablesWithIntrinsicBounds(R.drawable.search, 0, 0, 0);
        search.setCompoundDrawablePadding(dp(10));
        layout.addView(search, MATCH_PARENT, dp(50));
        space(layout, 8);

        grid = new GridView(this);
        grid.setNumColumns(GridView.AUTO_FIT);
        grid.setColumnWidth(dp(78));
        grid.setOnItemClickListener((g,v,pos,id) -> launch((Entry) g.getItemAtPosition(pos)));
        grid.setOnItemLongClickListener((g,v,pos,id) -> {
            options((Entry) g.getItemAtPosition(pos));
            return true;
        });
        layout.addView(grid, MATCH_PARENT, MATCH_PARENT);
        TextView empty = label("Keine App gefunden", 16, WHITE);
        layout.addView(empty);
        grid.setEmptyView(empty);
        adapter = new AppAdapter();
        grid.setAdapter(adapter);
        filter();
        search.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            public void onTextChanged(CharSequence s, int start, int before, int count) { filter(); }
            public void afterTextChanged(Editable s) {}
        });
        search.setOnEditorActionListener((v, action, event) -> {
            if (grid.getCount() > 0) launch((Entry) grid.getItemAtPosition(0));
            return true;
        });
    }

    private void filter() {
        String query = search.getText().toString();
        adapter.filtered.clear();
        for (Entry e : apps.values()) {
            if (query.isEmpty() || Dock.matches(e.label, query)) adapter.filtered.add(e);
        }
        adapter.notifyDataSetChanged();
    }

    private final class AppAdapter extends BaseAdapter {
        final List<Entry> filtered = new ArrayList<>();
        public int getCount() { return filtered.size(); }
        public Entry getItem(int i) { return filtered.get(i); }
        public long getItemId(int i) { return i; }

        public View getView(int i, View reuse, ViewGroup parent) {
            TextView cell = (TextView) reuse;
            if (cell == null) {
                cell = label("", 13, WHITE);
                cell.setCompoundDrawablePadding(dp(6));
                cell.setGravity(Gravity.CENTER);
                cell.setPadding(dp(2), dp(11), dp(2), dp(8));
                cell.setLines(2);
                cell.setEllipsize(TextUtils.TruncateAt.END);
            }
            Entry entry = getItem(i);
            icons.bind(entry.id, entry.info, cell);
            cell.setText(entry.label);
            return cell;
        }
    }

    private void switchProfile(int choice) {
        profile = choice;
        prefs.edit().putInt("profile", profile).apply();
        closePanel();
        if (ready) readDock();
        loadPicture();
        home();
    }

    private void profileTabs(LinearLayout body) {
        LinearLayout row = box(false);
        int[] symbols = {R.drawable.sun, R.drawable.work, R.drawable.game};
        for (int i = 0; i < PROFILES.length; i++) {
            int index = i;
            TextView tab = button(PROFILES[i], () -> switchProfile(index));
            tab.setPadding(dp(4), dp(14), dp(4), dp(12));
            tab.setCompoundDrawablePadding(dp(8));
            Drawable icon = getDrawable(symbols[i]).mutate();
            if (i == profile) {
                tab.setSelected(true);
                icon.setTint(0xff171824);
                tab.setTextColor(0xff171824);
                tab.setBackground(shape(accent(), 16));
            }
            tab.setCompoundDrawablesWithIntrinsicBounds(null, icon, null, null);
            equal(row, tab);
        }
        body.addView(row, MATCH_PARENT, WRAP_CONTENT);
    }

    TextView shortcut(String name, int symbol, Runnable tap) {
        TextView t = button(name, tap);
        t.setGravity(Gravity.CENTER_VERTICAL);
        t.setCompoundDrawablePadding(dp(12));
        t.setCompoundDrawablesWithIntrinsicBounds(symbol, 0, 0, 0);
        return t;
    }

    void section(LinearLayout body, String name) {
        space(body, 16);
        TextView t = label(name, 14, 0xffe6e5ec);
        t.setLetterSpacing(0.06f);
        body.addView(t);
        space(body, 6);
    }

    private void pair(LinearLayout body, String left, Runnable first, String right, Runnable second) {
        LinearLayout row = box(false);
        equal(row, button(left, first));
        equal(row, button(right, second));
        body.addView(row, MATCH_PARENT, WRAP_CONTENT);
    }

    SeekBar volumeSlider() {
        AudioManager audio = getSystemService(AudioManager.class);
        SeekBar volume = new SeekBar(this);
        android.content.res.ColorStateList tint = android.content.res.ColorStateList.valueOf(accent());
        volume.setProgressTintList(tint);
        volume.setThumbTintList(tint);
        volume.setContentDescription("Medienlautstärke");
        volume.setMax(audio.getStreamMaxVolume(AudioManager.STREAM_MUSIC));
        volume.setProgress(audio.getStreamVolume(AudioManager.STREAM_MUSIC));
        volume.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            public void onProgressChanged(SeekBar s, int n, boolean user) {
                if (user) {
                    try { audio.setStreamVolume(AudioManager.STREAM_MUSIC, n, 0); }
                    catch (SecurityException e) { note("Lautstärke über Android einstellen"); }
                }
            }
            public void onStartTrackingTouch(SeekBar s) {}
            public void onStopTrackingTouch(SeekBar s) {}
        });
        return volume;
    }

    private void controls() {
        LinearLayout layout = sheet("Kontrollzentrum");
        showSheet(layout);
        ScrollView scroll = new ScrollView(this);
        LinearLayout body = box(true);
        body.setGravity(Gravity.START);
        scroll.addView(body);
        layout.addView(scroll);
        profileTabs(body);
        section(body, "Startbildschirm");
        body.addView(shortcut("Hintergrund", R.drawable.picture, this::choosePicture), MATCH_PARENT, WRAP_CONTENT);
        space(body, 6);
        pair(body, "Widgets", () -> widgetMenu(WidgetPicker.FANCY), "Anordnen", this::arrange);
        space(body, 6);
        body.addView(shortcut("Gesten", R.drawable.gesture, this::gestureMenu), MATCH_PARENT, WRAP_CONTENT);
        section(body, "Medienlautstärke");
        SeekBar volume = volumeSlider();
        body.addView(volume, MATCH_PARENT, dp(48));
        int battery = getSystemService(BatteryManager.class).getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY);
        section(body, "Android" + (battery >= 0 && battery <= 100 ? " · Akku " + battery + " %" : ""));
        LinearLayout connections = box(false);
        equal(connections, shortcut("WLAN", R.drawable.wifi, () -> open(new Intent(Settings.ACTION_WIFI_SETTINGS))));
        equal(connections, shortcut("Bluetooth", R.drawable.bluetooth, () -> open(new Intent(Settings.ACTION_BLUETOOTH_SETTINGS))));
        body.addView(connections, MATCH_PARENT, WRAP_CONTENT);
        pair(body, "Anzeige", () -> open(new Intent(Settings.ACTION_DISPLAY_SETTINGS)),
                "Einstellungen", () -> open(new Intent(Settings.ACTION_SETTINGS)));
        space(body, 12);
        homeButton = shortcut("", R.drawable.home, this::chooseHome);
        updateHomeButton();
        homeButton.setTextColor(accent());
        body.addView(homeButton, MATCH_PARENT, WRAP_CONTENT);
        section(body, "FancyEngine");
        Switch automatic = new Switch(this);
        automatic.setText(R.string.automatic_updates);
        automatic.setMinHeight(dp(48));
        automatic.setChecked(prefs.getBoolean("automatic", true));
        automatic.setOnCheckedChangeListener((v, enabled) -> {
            prefs.edit().putBoolean("automatic", enabled).apply();
            if (enabled) checkUpdates(false);
        });
        body.addView(automatic, MATCH_PARENT, WRAP_CONTENT);
        body.addView(button("Jetzt nach Updates suchen", () -> checkUpdates(true)), MATCH_PARENT, WRAP_CONTENT);
        space(body, 12);
    }

    private static final long CHECK_INTERVAL = TimeUnit.HOURS.toMillis(12);
    private final Handler timer = new Handler(Looper.getMainLooper());
    private boolean checking, resumed, manualCheck, awaitingPermission;
    private String pendingUpdate;
    private long retryAfter;
    private final Runnable periodic = new Runnable() {
        public void run() {
            checkUpdates(false);
            timer.postDelayed(this, TimeUnit.MINUTES.toMillis(30));
        }
    };

    private void checkUpdates(boolean manual) {
        long elapsed = System.currentTimeMillis() - prefs.getLong("lastCheck", 0);
        if (!manual && (!prefs.getBoolean("automatic", true) || SystemClock.elapsedRealtime() < retryAfter
                || (elapsed >= 0 && elapsed < CHECK_INTERVAL))) return;
        if (manual) {
            manualCheck = true;
            note("Suche nach Android-Updates …");
        }
        if (checking) return;
        checking = true;
        worker.execute(() -> {
            try {
                String version = Updates.check(getApplicationContext());
                runOnUiThread(() -> {
                    if (isDestroyed()) return;
                    checking = false;
                    boolean manualResult = manualCheck;
                    manualCheck = false;
                    prefs.edit().putLong("lastCheck", System.currentTimeMillis()).apply();
                    if (version == null) {
                        if (manualResult) note("FancyEngine ist aktuell");
                    } else if (manualResult || prefs.getBoolean("automatic", true)) {
                        pendingUpdate = version;
                        offerUpdate();
                    }
                });
            } catch (Exception failure) {
                runOnUiThread(() -> {
                    checking = false;
                    retryAfter = SystemClock.elapsedRealtime() + TimeUnit.MINUTES.toMillis(30);
                    if (manualCheck && !isDestroyed()) {
                        note(failure instanceof SecurityException ? "Update-Prüfung fehlgeschlagen. Installation blockiert."
                                : "GitHub-Update nicht verfügbar. Bitte später erneut versuchen.");
                    }
                    manualCheck = false;
                });
            }
        });
    }

    private void offerUpdate() {
        if (!resumed || pendingUpdate == null || isFinishing()) return;
        String version = pendingUpdate;
        pendingUpdate = null;
        new AlertDialog.Builder(this).setTitle("FancyEngine " + version)
                .setMessage("Das Android-Update ist geladen und geprüft. Jetzt installieren?")
                .setNegativeButton("Später", null)
                .setPositiveButton("Installieren", (d, i) -> {
                    if (getPackageManager().canRequestPackageInstalls()) install();
                    else {
                        awaitingPermission = true;
                        open(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                                Uri.parse("package:" + getPackageName())));
                    }
                }).show();
    }

    private void install() {
        if (!Updates.file(this).isFile()) {
            checkUpdates(true);
            return;
        }
        open(new Intent(Intent.ACTION_VIEW).setDataAndType(UpdateProvider.URI, UpdateProvider.MIME)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION));
    }

    @Override protected void onResume() {
        super.onResume();
        resumed = true;
        updateHomeButton();
        if (choosingHome) {
            choosingHome = false;
            note(isDefaultHome() ? "FancyEngine ist als Standard aktiv" : "Standard-Launcher nicht geändert");
        }
        timer.postDelayed(periodic, 5000);
        if (awaitingPermission) {
            awaitingPermission = false;
            if (getPackageManager().canRequestPackageInstalls()) install();
            else note("Installation nicht erlaubt");
        } else offerUpdate();
    }

    @Override protected void onPause() {
        resumed = false;
        timer.removeCallbacks(periodic);
        super.onPause();
    }

    private void choosePicture() {
        new AlertDialog.Builder(this).setTitle("Hintergrund · " + PROFILES[profile])
                .setItems(new String[]{"Alpenlicht", "Eigenes Bild …", "Video ohne Ton …"}, (d, which) -> {
                    if (which == 0) {
                        setImage(null, false);
                        loadPicture();
                        closePanel();
                    } else {
                        try {
                            startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT)
                                    .addCategory(Intent.CATEGORY_OPENABLE)
                                    .setType(which == 2 ? "video/*" : "image/*"), which == 2 ? VIDEO : PHOTO);
                        } catch (ActivityNotFoundException e) { note("Keine Dateiauswahl verfügbar"); }
                    }
                }).show();
    }

    private void setImage(String path, boolean movie) {
        String previous = prefs.getString(key("image"), null);
        prefs.edit().putString(key("image"), path).putBoolean(key("video"), movie).apply();
        if (previous == null) return;
        for (int i = 0; i < PROFILES.length; i++) {
            if (previous.equals(prefs.getString("image" + i, null))) return;
        }
        try {
            getContentResolver().releasePersistableUriPermission(Uri.parse(previous),
                    Intent.FLAG_GRANT_READ_URI_PERMISSION);
        } catch (SecurityException ignored) { }
    }

    private boolean alpine;

    private void framePicture() {
        Drawable d = wallpaper.getDrawable();
        int w = wallpaper.getWidth(), h = wallpaper.getHeight();
        if (d == null || w == 0 || h == 0) return;
        float scale = Math.max((float) w / d.getIntrinsicWidth(), (float) h / d.getIntrinsicHeight());
        float width = d.getIntrinsicWidth() * scale;
        float focus = alpine && w < h ? 0.415f : 0.5f;
        Matrix matrix = new Matrix();
        matrix.setScale(scale, scale);
        matrix.postTranslate(Math.min(0, Math.max(w - width, w * 0.5f - width * focus)),
                (h - d.getIntrinsicHeight() * scale) * 0.5f);
        wallpaper.setImageMatrix(matrix);
    }

    private void displayPicture() {
        boolean homeVisible = panel == null;
        video.visible(homeVisible);
        wallpaper.setVisibility(homeVisible && videoReady ? View.INVISIBLE : View.VISIBLE);
        wallpaper.setImageBitmap(homeVisible ? still : preview);
        framePicture();
    }

    // Downsample in stages to average the wallpaper once instead of blurring every animation frame.
    private static Bitmap previewOf(Bitmap image) {
        Bitmap small = image;
        while (Math.max(small.getWidth(), small.getHeight()) > 64) {
            small = Bitmap.createScaledBitmap(small, Math.max(1, small.getWidth() / 2),
                    Math.max(1, small.getHeight() / 2), true);
        }
        return small;
    }

    private Bitmap poster(Uri uri) {
        MediaMetadataRetriever reader = new MediaMetadataRetriever();
        try {
            reader.setDataSource(this, uri);
            if (Build.VERSION.SDK_INT >= 27) {
                return reader.getScaledFrameAtTime(0, MediaMetadataRetriever.OPTION_CLOSEST_SYNC, 720, 1280);
            }
            return reader.getFrameAtTime(0);
        } catch (RuntimeException invalid) {
            return null;
        } finally {
            try { reader.release(); } catch (IOException ignored) { }
        }
    }

    private void loadPicture() {
        int request = ++pictureGeneration;
        String path = prefs.getString(key("image"), null);
        Uri movie = path != null && prefs.getBoolean(key("video"), false) ? Uri.parse(path) : null;
        videoReady = false;
        video.setVisibility(movie == null ? View.GONE : View.VISIBLE);
        video.source(movie);
        displayPicture();
        worker.execute(() -> {
            Bitmap photo = movie == null ? null : poster(movie);
            if (path != null && movie == null) {
                photo = decode(Uri.parse(path), 3072);
            }
            boolean fallback = photo == null;
            Bitmap image = fallback ? BitmapFactory.decodeResource(getResources(), R.drawable.alpenlicht) : photo;
            Bitmap backdrop = previewOf(image);
            runOnUiThread(() -> {
                if (isDestroyed() || request != pictureGeneration) return;
                if (fallback && path != null && movie == null) note("Bild nicht verfügbar. Alpenlicht wird angezeigt.");
                alpine = fallback;
                still = image;
                preview = backdrop;
                displayPicture();
            });
        });
    }

    private DesktopSurface surface;
    private LinearLayout editBar, dockBar;
    private ScrollView desktop;
    private TextView homeButton;
    private boolean choosingHome;

    private boolean isDefaultHome() {
        if (Build.VERSION.SDK_INT >= 29) {
            RoleManager roles = getSystemService(RoleManager.class);
            if (roles != null && roles.isRoleAvailable(RoleManager.ROLE_HOME)) {
                return roles.isRoleHeld(RoleManager.ROLE_HOME);
            }
        }
        ResolveInfo result = getPackageManager().resolveActivity(
                new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_HOME), PackageManager.MATCH_DEFAULT_ONLY);
        return result != null && getPackageName().equals(result.activityInfo.packageName);
    }

    private void updateHomeButton() {
        if (homeButton != null) homeButton.setText(isDefaultHome()
                ? "Als Standard aktiv · Ändern" : "Als Standard-Launcher festlegen");
    }

    private void chooseHome() {
        for (String action : new String[]{Settings.ACTION_HOME_SETTINGS, Settings.ACTION_MANAGE_DEFAULT_APPS_SETTINGS}) {
            try {
                startActivity(new Intent(action));
                choosingHome = true;
                return;
            } catch (ActivityNotFoundException | SecurityException ignored) { }
        }
        if (Build.VERSION.SDK_INT >= 29 && !isDefaultHome()) {
            RoleManager roles = getSystemService(RoleManager.class);
            if (roles != null && roles.isRoleAvailable(RoleManager.ROLE_HOME)) {
                choosingHome = true;
                open(roles.createRequestRoleIntent(RoleManager.ROLE_HOME));
                return;
            }
        }
        new AlertDialog.Builder(this).setTitle("Standard-Launcher")
                .setMessage("Öffne in den Android-Einstellungen Apps, Standard-Apps und dann Start-App. Wähle dort FancyEngine.")
                .setPositiveButton("Einstellungen", (d,i) -> open(new Intent(Settings.ACTION_SETTINGS)))
                .setNegativeButton("Abbrechen", null).show();
    }

    HomeItems items() {
        return new HomeItems(prefs.getString(key("items"), null), prefs.getInt(key("widget"), -1));
    }

    private void saveItems(HomeItems board) {
        rebuildOnClose = panel != null;
        prefs.edit().remove(key("widget")).putString(key("items"), board.save()).apply();
    }

    void toggleItem(String id) {
        HomeItems board = items();
        boolean adding = !board.contains(id);
        if (adding) board.add(id);
        else {
            if (id.startsWith(HomeItems.WIDGET)) widgets.deleteAppWidgetId(widgetId(id));
            board.remove(id);
        }
        saveItems(board);
        if (panel != null) closePanel();
        else home();
        if (adding) {
            scrollToNewItem(id);
            if (id.equals(HomeItems.SOUND) && checkSelfPermission(android.Manifest.permission.RECORD_AUDIO)
                    != PackageManager.PERMISSION_GRANTED) SoundBar.permission(this);
        }
    }

    private void scrollToNewItem(String id) {
        DesktopSurface target = surface;
        target.post(() -> {
            if (surface != target || panel != null) return;
            // New items start in edit mode, so their size can be adjusted right away.
            target.edit(true);
            target.select(id);
        });
    }

    private int widgetId(String id) {
        return Integer.parseInt(id.substring(HomeItems.WIDGET.length()));
    }

    String itemName(String id) {
        switch (id) {
            case HomeItems.CLOCK: return "Uhr und Datum";
            case HomeItems.SOUND: return "Audiowelle";
            case HomeItems.MEDIA: return "Mediensteuerung";
            case HomeItems.MONTH: return "Kalender";
            case HomeItems.COUNTDOWN: return "Countdown";
            case HomeItems.POWER: return "Akku";
        }
        if (id.startsWith(HomeItems.WIDGET)) {
            AppWidgetProviderInfo provider = manager.getAppWidgetInfo(widgetId(id));
            return provider != null ? provider.loadLabel(getPackageManager()) : "Fehlendes Widget";
        }
        if (id.startsWith(HomeItems.OWN)) return OwnWidget.name(own(id).text);
        Entry entry = apps.get(id.substring(HomeItems.APP.length()));
        return entry == null ? "Fehlende App" : entry.label;
    }

    void countdown() {
        java.time.LocalDate current = java.time.LocalDate.ofEpochDay(prefs.getLong(key("target"),
                java.time.LocalDate.now().plusDays(7).toEpochDay()));
        EditText event = new EditText(this);
        event.setSingleLine();
        event.setHint("Name des Ereignisses");
        event.setText(prefs.getString(key("event"), ""));
        event.setFilters(new InputFilter[]{new InputFilter.LengthFilter(48)});
        new AlertDialog.Builder(this).setTitle("Countdown").setView(event)
                .setNegativeButton("Abbrechen", null)
                .setPositiveButton("Datum wählen", (d,i) -> new DatePickerDialog(this, (v, y, m, day) -> {
                    String title = event.getText().toString().trim();
                    prefs.edit().putLong(key("target"), java.time.LocalDate.of(y,m+1,day).toEpochDay())
                            .putString(key("event"), title.isEmpty() ? "Countdown" : title).apply();
                    HomeItems board = items();
                    board.add(HomeItems.COUNTDOWN);
                    saveItems(board);
                    if (panel != null) closePanel();
                    else home();
                    scrollToNewItem(HomeItems.COUNTDOWN);
                }, current.getYear(), current.getMonthValue()-1, current.getDayOfMonth()).show()).show();
    }

    void widgetMenu(int tab) { new WidgetPicker(this, tab); }

    void background(Runnable task) {
        try { worker.execute(task); } catch (RejectedExecutionException closing) { }
    }

    // ---- Widgets designed by the user, shared by all profiles ----

    List<String> ownWidgets() {
        List<String> ids = new ArrayList<>();
        for (String id : prefs.getString("own", "").split("\n")) if (!id.isEmpty()) ids.add(id);
        return ids;
    }

    OwnWidget own(String id) { return OwnWidget.read(prefs.getString(id, null)); }

    private File ownFile(String id) {
        return new File(getFilesDir(), "own-" + id.substring(HomeItems.OWN.length()) + ".jpg");
    }

    Bitmap ownPicture(String id) { return BitmapFactory.decodeFile(ownFile(id).getPath()); }

    void saveOwn(String id, OwnWidget widget, Bitmap picture) {
        if (picture == null) ownFile(id).delete();
        else try (OutputStream out = new FileOutputStream(ownFile(id))) {
            picture.compress(Bitmap.CompressFormat.JPEG, 90, out);
        } catch (IOException e) { note("Bild konnte nicht gespeichert werden"); }
        widget.picture = picture != null;
        List<String> ids = ownWidgets();
        boolean fresh = !ids.contains(id);
        if (fresh) ids.add(id);
        prefs.edit().putString("own", String.join("\n", ids)).putString(id, widget.save()).apply();
        if (fresh) {
            HomeItems board = items();
            board.add(id);
            saveItems(board);
        }
        rebuildOnClose = true;
        closePanel();
        if (fresh) scrollToNewItem(id);
    }

    void deleteOwn(String id) {
        List<String> ids = ownWidgets();
        ids.remove(id);
        SharedPreferences.Editor edit = prefs.edit().putString("own", String.join("\n", ids)).remove(id);
        for (int i = 0; i < PROFILES.length; i++) {
            String saved = prefs.getString("items" + i, null);
            if (saved == null) continue;
            HomeItems board = new HomeItems(saved, -1);
            board.remove(id);
            edit.putString("items" + i, board.save());
        }
        edit.apply();
        ownFile(id).delete();
        rebuildOnClose = true;
    }

    private java.util.function.Consumer<Bitmap> pictureTarget;

    void pickPicture(java.util.function.Consumer<Bitmap> target) {
        pictureTarget = target;
        try {
            startActivityForResult(new Intent(Intent.ACTION_GET_CONTENT).addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("image/*"), OWN_PICTURE);
        } catch (ActivityNotFoundException e) { note("Keine Dateiauswahl verfügbar"); }
    }

    private Bitmap decode(Uri uri, int limit) {
        BitmapFactory.Options opts = new BitmapFactory.Options();
        opts.inSampleSize = 1;
        opts.inJustDecodeBounds = true;
        try {
            try (InputStream stream = getContentResolver().openInputStream(uri)) {
                BitmapFactory.decodeStream(stream, null, opts);
            }
            while (Math.max(opts.outWidth, opts.outHeight) / opts.inSampleSize > limit) opts.inSampleSize *= 2;
            opts.inJustDecodeBounds = false;
            try (InputStream stream = getContentResolver().openInputStream(uri)) {
                return BitmapFactory.decodeStream(stream, null, opts);
            }
        } catch (IOException | RuntimeException unreadable) { return null; }
    }

    void pickApp(java.util.function.Consumer<String> target) {
        List<Entry> all = new ArrayList<>(apps.values());
        String[] names = new String[all.size()];
        for (int i = 0; i < names.length; i++) names[i] = all.get(i).label;
        new AlertDialog.Builder(this).setTitle("App auswählen")
                .setItems(names, (d, i) -> target.accept(HomeItems.APP + all.get(i).id)).show();
    }

    String tapName(String tap) {
        return tap.isEmpty() ? "Nichts tun" : tap.startsWith(HomeItems.APP) ? itemName(tap) + " öffnen" : tap;
    }

    void runTap(String tap) {
        if (tap.startsWith(HomeItems.APP)) {
            Entry entry = apps.get(tap.substring(HomeItems.APP.length()));
            if (entry == null) note("App nicht installiert");
            else launch(entry);
        } else if (!tap.isEmpty()) open(new Intent(Intent.ACTION_VIEW, Uri.parse(tap)));
    }

    String profileName() { return PROFILES[profile]; }

    // ---- Gestures ----

    private Gestures.Act gestureAction(Gestures.Move move) {
        return Gestures.action(prefs.getString("gesture." + move.name(), null), move);
    }

    private void gestureMenu() {
        LinearLayout layout = sheet("Gesten");
        ScrollView scroll = new ScrollView(this);
        LinearLayout body = box(true);
        body.setGravity(Gravity.START);
        scroll.addView(body, MATCH_PARENT, WRAP_CONTENT);
        layout.addView(scroll);
        section(body, "Auf dem Startbildschirm");
        Gestures.Act[] acts = Gestures.Act.values();
        String[] names = new String[acts.length];
        for (int i = 0; i < acts.length; i++) names[i] = acts[i].label;
        for (Gestures.Move move : Gestures.Move.values()) {
            LinearLayout row = box(false);
            row.setPadding(dp(14), dp(8), dp(14), dp(8));
            row.setMinimumHeight(dp(56));
            row.setBackground(shape(0x24ffffff, 16));
            row.addView(label(move.label, 15, WHITE), new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1));
            TextView value = label(gestureAction(move).label, 14, accent());
            row.addView(value);
            action(row, () -> new AlertDialog.Builder(this).setTitle(move.label)
                    .setSingleChoiceItems(names, gestureAction(move).ordinal(), (d, i) -> {
                        prefs.edit().putString("gesture." + move.name(), acts[i].name()).apply();
                        value.setText(acts[i].label);
                        d.dismiss();
                        if (needsService(acts[i]) && !GestureService.active()) enableService();
                    }).setNegativeButton("Abbrechen", null).show());
            body.addView(row, MATCH_PARENT, WRAP_CONTENT);
            space(body, 6);
        }
        section(body, "In allen Apps");
        boolean system = GestureService.systemGestures(this);
        TextView info = label(system
                ? "Auf diesem Gerät ist die Gestensteuerung von Android aktiv. Zurück, Home und letzte Apps funktionieren damit bereits per Wischen."
                : "Falls dein Handy die Gestensteuerung bei anderen Launchern abschaltet, übernimmt FancyEngine sie: vom Rand wischen für Zurück, von unten für Home, dabei kurz halten für die letzten Apps.",
                14, 0xffc6c7d2);
        body.addView(info, MATCH_PARENT, WRAP_CONTENT);
        space(body, 8);
        if (!system) {
            Switch strips = new Switch(this);
            strips.setText("Zurück, Home und letzte Apps wischen");
            strips.setMinHeight(dp(48));
            strips.setChecked(GestureService.active() && prefs.getBoolean(GestureService.STRIPS, true));
            strips.setOnCheckedChangeListener((v, on) -> {
                prefs.edit().putBoolean(GestureService.STRIPS, on).apply();
                GestureService.refresh();
                if (on && !GestureService.active()) enableService();
            });
            body.addView(strips, MATCH_PARENT, WRAP_CONTENT);
            space(body, 8);
        }
        body.addView(button("Navigation in Android öffnen", () -> open(new Intent(Settings.ACTION_SETTINGS))), MATCH_PARENT, WRAP_CONTENT);
        space(body, 12);
        showSheet(layout);
    }

    private static boolean needsService(Gestures.Act act) {
        return act == Gestures.Act.LOCK || act == Gestures.Act.RECENTS || act == Gestures.Act.QUICK_SETTINGS;
    }

    private void enableService() {
        new AlertDialog.Builder(this).setTitle("FancyEngine Gesten einschalten")
                .setMessage("Android erlaubt diese Aktionen nur über eine Bedienungshilfe. Öffne dort „FancyEngine Gesten“ und schalte sie ein. FancyEngine liest dabei keine Bildschirminhalte.\n\nIst der Schalter gesperrt, öffne zuerst die App-Info von FancyEngine und erlaube über die drei Punkte eingeschränkte Einstellungen.")
                .setPositiveButton("Einstellungen", (d, i) -> open(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)))
                .setNeutralButton("App-Info", (d, i) -> open(new Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS,
                        Uri.fromParts("package", getPackageName(), null))))
                .setNegativeButton("Später", null).show();
    }

    private void global(int action) { if (!GestureService.perform(action)) enableService(); }

    @SuppressLint("WrongConstant")
    private void notifications() {
        if (GestureService.perform(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_NOTIFICATIONS)) return;
        try {
            Object bar = getSystemService("statusbar");
            bar.getClass().getMethod("expandNotificationsPanel").invoke(bar);
        } catch (ReflectiveOperationException | RuntimeException unavailable) { enableService(); }
    }

    private void run(Gestures.Move move) {
        switch (gestureAction(move)) {
            case APPS: drawer(); break;
            case SEARCH:
                drawer();
                search.requestFocus();
                search.post(() -> getSystemService(InputMethodManager.class).showSoftInput(search, 0));
                break;
            case CONTROLS: controls(); break;
            case WIDGETS: widgetMenu(WidgetPicker.FANCY); break;
            case ARRANGE: arrange(); break;
            case NEXT_PROFILE: switchProfile((profile + 1) % PROFILES.length); note(PROFILES[profile]); break;
            case PREVIOUS_PROFILE: switchProfile((profile + PROFILES.length - 1) % PROFILES.length); note(PROFILES[profile]); break;
            case NOTIFICATIONS: notifications(); break;
            case QUICK_SETTINGS: global(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_QUICK_SETTINGS); break;
            case RECENTS: global(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_RECENTS); break;
            case LOCK:
                if (Build.VERSION.SDK_INT >= 28) global(android.accessibilityservice.AccessibilityService.GLOBAL_ACTION_LOCK_SCREEN);
                else note("Erst ab Android 9 verfügbar");
                break;
            default:
        }
    }

    /** Lists and sliders below the finger keep their own swipes. */
    private void claim(View v, int x, int y, Rect area) {
        if (!v.isShown() || !v.getGlobalVisibleRect(area) || !area.contains(x, y)) return;
        if (v.canScrollVertically(1)) claimed.add(Gestures.Move.UP);
        if (v.canScrollVertically(-1)) claimed.add(Gestures.Move.DOWN);
        if (v.canScrollHorizontally(1) || v instanceof AbsSeekBar) claimed.add(Gestures.Move.LEFT);
        if (v.canScrollHorizontally(-1) || v instanceof AbsSeekBar) claimed.add(Gestures.Move.RIGHT);
        if (!(v instanceof ViewGroup)) return;
        ViewGroup group = (ViewGroup)v;
        for (int i = 0; i < group.getChildCount(); i++) claim(group.getChildAt(i), x, y, area);
    }

    private boolean emptySpot(float x, float y) {
        Rect area = new Rect();
        if (!desktop.getGlobalVisibleRect(area) || !area.contains((int)x, (int)y)) return false;
        int[] origin = new int[2];
        surface.getLocationInWindow(origin);
        return surface.emptyAt(x - origin[0], y - origin[1]);
    }

    /** Returns the gesture that ends with this event, if there is one. */
    private Gestures.Move finished(MotionEvent event) {
        if (!gesture || surface.editing()) return null;
        float dx = event.getX() - downX, dy = event.getY() - downY;
        long time = event.getEventTime() - event.getDownTime();
        Gestures.Move move = time > 900 ? null : Gestures.swipe(dx, dy, dp(64));
        if (move != null) {
            tapTime = 0;
            if (claimed.contains(move)) return null;
            // On sheets only swiping down is used, to close them.
            return panel == null || move == Gestures.Move.DOWN ? move : null;
        }
        boolean tap = panel == null && time < 250 && Math.hypot(dx, dy) < dp(12) && emptySpot(downX, downY);
        boolean twice = tap && tapTime > 0 && event.getEventTime() - tapTime < 350
                && Math.hypot(downX - tapX, downY - tapY) < dp(48);
        tapTime = tap && !twice ? event.getEventTime() : 0;
        tapX = downX;
        tapY = downY;
        return twice ? Gestures.Move.DOUBLE_TAP : null;
    }

    void editingChanged(boolean editing) {
        dockBar.setVisibility(editing ? View.GONE : View.VISIBLE);
        editBar.setVisibility(editing ? View.VISIBLE : View.GONE);
        if (editing) note("Ziehen zum Verschieben · Griffe rechts, unten und an der Ecke ändern die Größe");
    }

    void arrange() {
        closePanel();
        surface.edit(true);
    }

    int widgetWidth(String id) {
        switch (id) {
            case HomeItems.CLOCK: return dp(232);
            case HomeItems.SOUND: return dp(308);
            case HomeItems.POWER: return dp(212);
            case HomeItems.COUNTDOWN: return dp(222);
        }
        return id.startsWith(HomeItems.OWN) ? dp(220) : dp(320);
    }

    View widgetView(String id) {
        FancyWidgets fancy = new FancyWidgets(this);
        switch (id) {
            case HomeItems.CLOCK: return clockWidget();
            case HomeItems.SOUND: return new SoundBar(this, true);
            case HomeItems.MEDIA: return new SoundBar(this, false);
            case HomeItems.MONTH: return fancy.calendar();
            case HomeItems.POWER: return fancy.battery();
            case HomeItems.COUNTDOWN:
                return fancy.countdown(prefs.getString(key("event"), "Countdown"), prefs.getLong(key("target"),
                        java.time.LocalDate.now().plusDays(7).toEpochDay()), this::countdown);
        }
        if (!id.startsWith(HomeItems.OWN) || !prefs.contains(id)) return null;
        OwnWidget own = own(id);
        return fancy.own(own, own.picture ? ownPicture(id) : null, true);
    }

    private void populate(DesktopSurface area) {
        for (String id : items().all()) {
            if (id.startsWith(HomeItems.APP)) {
                Entry entry = apps.get(id.substring(HomeItems.APP.length()));
                if (entry == null) continue;
                TextView cell = label(entry.label, 13, WHITE);
                cell.setGravity(Gravity.CENTER);
                cell.setSingleLine();
                cell.setEllipsize(TextUtils.TruncateAt.END);
                cell.setShadowLayer(dp(4), 0, dp(1), Color.BLACK);
                cell.setCompoundDrawablePadding(dp(5));
                cell.setPadding(dp(2), dp(6), dp(2), dp(6));
                icons.bind(entry.id, entry.info, cell);
                action(cell, () -> launch(entry));
                FrameLayout frame = new FrameLayout(this);
                frame.addView(cell, new FrameLayout.LayoutParams(dp(76), WRAP_CONTENT, Gravity.CENTER));
                area.add(id, frame, dp(76), WRAP_CONTENT, false);
            } else if (id.startsWith(HomeItems.WIDGET)) {
                addWidget(area, widgetId(id));
            } else {
                View tile = widgetView(id);
                boolean wave = id.equals(HomeItems.SOUND);
                if (tile != null) area.add(id, tile, widgetWidth(id), wave ? dp(54) : WRAP_CONTENT, wave);
            }
        }
    }

    @Override public void onRequestPermissionsResult(int code, String[] permissions, int[] grants) {
        super.onRequestPermissionsResult(code, permissions, grants);
        if (code == SoundBar.REQUEST_WAVE && (grants.length == 0 || grants[0] != PackageManager.PERMISSION_GRANTED)) {
            note("Tippe zum Aktivieren später auf die Audiowelle.");
        }
    }

    void bindWidget(AppWidgetProviderInfo info) {
        int id = widgets.allocateAppWidgetId();
        prefs.edit().putInt("pending", id).apply();
        try {
            if (manager.bindAppWidgetIdIfAllowed(id, info.getProfile(), info.provider, null)) configure(id);
            else startActivityForResult(new Intent(AppWidgetManager.ACTION_APPWIDGET_BIND)
                    .putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, id)
                    .putExtra(AppWidgetManager.EXTRA_APPWIDGET_PROVIDER, info.provider)
                    .putExtra(AppWidgetManager.EXTRA_APPWIDGET_PROVIDER_PROFILE, info.getProfile()), BIND);
        } catch (RuntimeException e) { finishWidget(id, false); }
    }

    private void configure(int id) {
        AppWidgetProviderInfo p = manager.getAppWidgetInfo(id);
        if (p == null) { finishWidget(id, false); return; }
        if (p.configure == null) { finishWidget(id, true); return; }
        try {
            ActivityOptions options = ActivityOptions.makeBasic();
            if (Build.VERSION.SDK_INT >= 34) {
                // Android launches this provider's configuration via a system PendingIntent.
                options.setPendingIntentBackgroundActivityStartMode(
                        ActivityOptions.MODE_BACKGROUND_ACTIVITY_START_ALLOWED);
            }
            widgets.startAppWidgetConfigureActivityForResult(this, id, 0, CONFIGURE, options.toBundle());
        } catch (RuntimeException e) { finishWidget(id, false); }
    }

    private void finishWidget(int id, boolean success) {
        SharedPreferences.Editor edit = prefs.edit().remove("pending");
        if (success) {
            HomeItems board = items();
            board.add(HomeItems.WIDGET + id);
            saveItems(board);
        } else {
            widgets.deleteAppWidgetId(id);
            note("Widget nicht hinzugefügt");
        }
        edit.apply();
        if (panel != null) closePanel();
        else home();
        if (success) scrollToNewItem(HomeItems.WIDGET + id);
    }

    private void addWidget(DesktopSurface area, int id) {
        AppWidgetProviderInfo p = manager.getAppWidgetInfo(id);
        if (p == null) return;
        AppWidgetHostView view = widgets.createView(this, id, p);
        int[] cells = WidgetPicker.cells(p);
        int width = Math.max(p.minWidth, dp(cells[0] * 74));
        int height = Math.max(dp(64), Math.min(dp(360), Math.max(p.minHeight + dp(16), dp(cells[1] * 74))));
        area.add(HomeItems.WIDGET + id, view, width, height, true);
    }

    @Override protected void onActivityResult(int request, int result, Intent data) {
        super.onActivityResult(request, result, data);
        if ((request == PHOTO || request == VIDEO) && result == RESULT_OK && data != null && data.getData() != null) {
            Uri uri = data.getData();
            try {
                getContentResolver().takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION);
                setImage(uri.toString(), request == VIDEO);
                loadPicture();
                closePanel();
            } catch (SecurityException e) { note("Zugriff auf dieses Bild nicht möglich"); }
        } else if (request == OWN_PICTURE) {
            java.util.function.Consumer<Bitmap> target = pictureTarget;
            pictureTarget = null;
            if (target == null || result != RESULT_OK || data == null || data.getData() == null) return;
            Uri uri = data.getData();
            background(() -> {
                Bitmap image = decode(uri, 1280);
                runOnUiThread(() -> {
                    if (isDestroyed()) return;
                    if (image == null) note("Bild nicht lesbar");
                    else target.accept(image);
                });
            });
        } else if (request == BIND || request == CONFIGURE) {
            int id = prefs.getInt("pending", -1);
            if (id == -1) return;
            if (request == BIND && result == RESULT_OK) configure(id);
            else finishWidget(id, result == RESULT_OK);
        }
    }

    @Override public boolean dispatchTouchEvent(MotionEvent event) {
        int step = event.getActionMasked();
        if (step == MotionEvent.ACTION_DOWN) {
            downX = event.getX();
            downY = event.getY();
            gesture = !surface.editing();
            claimed.clear();
            claim(content, (int)downX, (int)downY, new Rect());
        } else if (step == MotionEvent.ACTION_POINTER_DOWN || step == MotionEvent.ACTION_CANCEL) gesture = false;
        else if (step == MotionEvent.ACTION_UP) {
            Gestures.Move move = finished(event);
            if (move != null) {
                event.setAction(MotionEvent.ACTION_CANCEL);
                super.dispatchTouchEvent(event);
                if (panel != null) closePanel();
                else run(move);
                return true;
            }
        }
        return super.dispatchTouchEvent(event);
    }

    private void back() {
        if (panel != null) closePanel();
        else if (surface.editing()) surface.edit(false);
        else if (desktop.canScrollVertically(-1)) desktop.smoothScrollTo(0, 0);
        else if (!getIntent().hasCategory(Intent.CATEGORY_HOME)) moveTaskToBack(true);
    }

    @Override public void onBackPressed() { back(); }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        closePanel();
        surface.edit(false);
        desktop.scrollTo(0, 0);
    }

    private final BroadcastReceiver changes = new BroadcastReceiver() {
        @Override public void onReceive(Context context, Intent intent) {
            if (intent.getData() != null) icons.invalidate(intent.getData().getSchemeSpecificPart());
            refresh();
        }
    };

    @Override protected void onStart() {
        super.onStart();
        widgets.startListening();
        video.started(true);
    }

    private void watchApps() {
        IntentFilter filter = new IntentFilter(Intent.ACTION_PACKAGE_ADDED);
        filter.addAction(Intent.ACTION_PACKAGE_REMOVED);
        filter.addAction(Intent.ACTION_PACKAGE_CHANGED);
        filter.addDataScheme("package");
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(changes, filter, RECEIVER_NOT_EXPORTED);
        else registerReceiver(changes, filter);
        refresh();
    }

    @Override protected void onStop() {
        videoReady = false;
        video.started(false);
        displayPicture();
        widgets.stopListening();
        super.onStop();
    }

    @Override protected void onDestroy() {
        unregisterReceiver(changes);
        video.close();
        icons.close();
        worker.shutdownNow();
        super.onDestroy();
    }
}
