package de.crazymine.fancyengine;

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
    private static final int PHOTO = 20, BIND = 21, CONFIGURE = 22, VIDEO = 23;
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
    private float downX, downY;
    private boolean swipe;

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

    private String key(String name) { return name + profile; }
    private int accent() { return ACCENTS[profile]; }
    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }
    private void note(String text) { Toast.makeText(this, text, Toast.LENGTH_SHORT).show(); }
    private LinearLayout box(boolean vertical) {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(vertical ? LinearLayout.VERTICAL : LinearLayout.HORIZONTAL);
        l.setGravity(Gravity.CENTER);
        return l;
    }

    private GradientDrawable shape(int color, int radius) {
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(color);
        bg.setCornerRadius(dp(radius));
        bg.setStroke(dp(1), 0x24ffffff);
        return bg;
    }

    private TextView label(String name, int size, int color) {
        TextView t = new TextView(this);
        t.setText(name);
        t.setTextSize(size);
        t.setTextColor(color);
        t.setGravity(Gravity.CENTER_VERTICAL);
        return t;
    }

    private void action(View v, Runnable click) {
        v.setFocusable(true);
        v.setOnClickListener(ignored -> click.run());
        v.setForeground(new RippleDrawable(android.content.res.ColorStateList.valueOf(0x33ffffff),
                null, shape(WHITE, 18)));
    }

    private ImageView tool(String description, int symbol, Runnable tap) {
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

    private TextView button(String name, Runnable click) {
        TextView t = label(name, 15, WHITE);
        t.setGravity(Gravity.CENTER);
        t.setMinHeight(dp(48));
        t.setBackground(shape(0x1affffff, 16));
        t.setPadding(dp(15), dp(6), dp(15), dp(6));
        action(t, click);
        return t;
    }

    private void equal(LinearLayout row, View v) {
        LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1);
        p.setMargins(dp(2), dp(3), dp(2), dp(3));
        row.addView(v, p);
    }

    private void space(LinearLayout parent, int height) {
        parent.addView(new Space(this), 1, dp(height));
    }

    private void open(Intent intent) {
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
        new AlertDialog.Builder(this).setTitle(e.label).setItems(new String[]{pin, "App-Info"}, (d, i) -> {
            if (i == 1) {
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

    private void home() {
        content.removeAllViews();
        LinearLayout base = box(true);
        base.setPadding(dp(14), dp(10), dp(14), dp(14));
        content.addView(base, MATCH_PARENT, MATCH_PARENT);
        ScrollView scroll = new ScrollView(this);
        LinearLayout area = box(true);
        area.setGravity(Gravity.START);
        area.setPadding(dp(12), dp(10), dp(12), dp(12));
        scroll.addView(area);
        base.addView(scroll, new LinearLayout.LayoutParams(MATCH_PARENT, 0, 1));
        boolean compact = getResources().getConfiguration().screenHeightDp < 520;
        space(area, compact ? 0 : 42);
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
        addWidget(area);
        LinearLayout bar = box(false);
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

    private LinearLayout sheet(String title) {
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

    private void showSheet(LinearLayout layout) {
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

    private void drawer() {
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

    private TextView shortcut(String name, int symbol, Runnable tap) {
        TextView t = button(name, tap);
        t.setGravity(Gravity.CENTER_VERTICAL);
        t.setCompoundDrawablePadding(dp(12));
        t.setCompoundDrawablesWithIntrinsicBounds(symbol, 0, 0, 0);
        return t;
    }

    private void section(LinearLayout body, String name) {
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
        int widget = prefs.getInt(key("widget"), -1);
        LinearLayout widgetRow = box(false);
        TextView choose = shortcut(widget == -1 ? "Widget hinzufügen" : "Widget wechseln",
                R.drawable.widget, this::pickWidget);
        widgetRow.addView(choose, new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1));
        if (widget != -1) widgetRow.addView(tool("Widget entfernen", R.drawable.close, () -> {
            widgets.deleteAppWidgetId(widget);
            prefs.edit().remove(key("widget")).apply();
            closePanel();
            home();
        }));
        body.addView(widgetRow, MATCH_PARENT, WRAP_CONTENT);
        section(body, "Medienlautstärke");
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
        TextView homeButton = shortcut("Standard-Startbildschirm wählen", R.drawable.home, () -> {
            if (Build.VERSION.SDK_INT >= 29) {
                RoleManager roles = getSystemService(RoleManager.class);
                if (roles.isRoleAvailable(RoleManager.ROLE_HOME) && !roles.isRoleHeld(RoleManager.ROLE_HOME)) {
                    open(roles.createRequestRoleIntent(RoleManager.ROLE_HOME));
                    return;
                }
            }
            open(new Intent(Settings.ACTION_HOME_SETTINGS));
        });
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
                Uri uri = Uri.parse(path);
                BitmapFactory.Options opts = new BitmapFactory.Options();
                opts.inSampleSize = 1;
                opts.inJustDecodeBounds = true;
                try {
                    try (InputStream stream = getContentResolver().openInputStream(uri)) {
                        BitmapFactory.decodeStream(stream, null, opts);
                    }
                    while (Math.max(opts.outWidth, opts.outHeight) / opts.inSampleSize > 3072) opts.inSampleSize *= 2;
                    opts.inJustDecodeBounds = false;
                    try (InputStream stream = getContentResolver().openInputStream(uri)) {
                        photo = BitmapFactory.decodeStream(stream, null, opts);
                    }
                } catch (IOException | RuntimeException ignored) { }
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

    private void pickWidget() {
        List<AppWidgetProviderInfo> providers = new ArrayList<>();
        for (AppWidgetProviderInfo p : manager.getInstalledProviders()) {
            if ((p.widgetCategory & AppWidgetProviderInfo.WIDGET_CATEGORY_HOME_SCREEN) != 0) providers.add(p);
        }
        if (providers.isEmpty()) { note("Keine Widgets verfügbar"); return; }
        PackageManager pm = getPackageManager();
        providers.sort(Comparator.comparing(p -> p.loadLabel(pm), Collator.getInstance(Locale.GERMAN)));
        String[] names = new String[providers.size()];
        for (int i = 0; i < names.length; i++) names[i] = providers.get(i).loadLabel(pm);
        new AlertDialog.Builder(this).setTitle("Widget · " + PROFILES[profile]).setItems(names, (d, i) -> {
            int id = widgets.allocateAppWidgetId();
            prefs.edit().putInt("pending", id).apply();
            ComponentName provider = providers.get(i).provider;
            try {
                if (manager.bindAppWidgetIdIfAllowed(id, provider)) configure(id);
                else startActivityForResult(new Intent(AppWidgetManager.ACTION_APPWIDGET_BIND)
                        .putExtra(AppWidgetManager.EXTRA_APPWIDGET_ID, id)
                        .putExtra(AppWidgetManager.EXTRA_APPWIDGET_PROVIDER, provider), BIND);
            } catch (RuntimeException e) { finishWidget(id, false); }
        }).show();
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
            int old = prefs.getInt(key("widget"), -1);
            edit.putInt(key("widget"), id);
            if (old != -1) widgets.deleteAppWidgetId(old);
        } else {
            widgets.deleteAppWidgetId(id);
            note("Widget nicht hinzugefügt");
        }
        edit.apply();
        closePanel();
        home();
    }

    private void addWidget(LinearLayout area) {
        int id = prefs.getInt(key("widget"), -1);
        if (id == -1) return;
        AppWidgetProviderInfo p = manager.getAppWidgetInfo(id);
        if (p == null) return;
        AppWidgetHostView view = widgets.createView(this, id, p);
        int height = Math.max(dp(96), Math.min(dp(360), p.minHeight + dp(16)));
        area.addView(view, MATCH_PARENT, height);
        view.post(() -> {
            if (!view.isAttachedToWindow()) return;
            float density = getResources().getDisplayMetrics().density;
            int w = Math.round(view.getWidth() / density);
            int h = Math.round(height / density);
            view.updateAppWidgetSize(null, w, h, w, h);
        });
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
        } else if (request == BIND || request == CONFIGURE) {
            int id = prefs.getInt("pending", -1);
            if (id == -1) return;
            if (request == BIND && result == RESULT_OK) configure(id);
            else finishWidget(id, result == RESULT_OK);
        }
    }

    @Override public boolean dispatchTouchEvent(MotionEvent event) {
        if (event.getActionMasked() == MotionEvent.ACTION_DOWN) {
            downX = event.getX();
            downY = event.getY();
            swipe = panel == null && prefs.getInt(key("widget"), -1) == -1;
        }
        if (event.getActionMasked() == MotionEvent.ACTION_UP && swipe && panel == null
                && downY - event.getY() > dp(75) && Math.abs(event.getX() - downX) < dp(60)) {
            event.setAction(MotionEvent.ACTION_CANCEL);
            super.dispatchTouchEvent(event);
            drawer();
            return true;
        }
        return super.dispatchTouchEvent(event);
    }

    private void back() {
        if (panel != null) closePanel();
        else if (!getIntent().hasCategory(Intent.CATEGORY_HOME)) moveTaskToBack(true);
    }

    @Override public void onBackPressed() { back(); }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        closePanel();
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
