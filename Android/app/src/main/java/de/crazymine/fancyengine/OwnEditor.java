package de.crazymine.fancyengine;

import android.app.AlertDialog;
import android.graphics.Bitmap;
import android.graphics.Color;
import android.text.*;
import android.view.Gravity;
import android.view.View;
import android.widget.*;
import java.util.function.*;
import static android.view.ViewGroup.LayoutParams.*;

/** Editor for the user's own widgets with a live preview. */
final class OwnEditor {
    private static final int[] COLORS = {0xffffffff, 0xff161826, 0xffffba74, 0xff9adcf9, 0xffc7b1ff, 0xffff6b81,
            0xff7bed9f, 0xffffd93d, 0xff367dca, 0xff7649cf, 0xff000000};
    private static final String[] TEMPLATES = {"Uhr", "Akku", "Countdown", "Notiz", "App-Knopf"};
    private final HomeActivity home;
    private final String id;
    private final boolean fresh;
    private final OwnWidget widget;
    private final FrameLayout stage;
    private final LinearLayout body;
    private EditText text;
    private Bitmap picture;

    OwnEditor(HomeActivity home, String existing) {
        this.home = home;
        fresh = existing == null;
        id = fresh ? HomeItems.OWN + System.currentTimeMillis() : existing;
        widget = home.own(id);
        picture = widget.picture ? home.ownPicture(id) : null;
        LinearLayout layout = home.sheet(fresh ? "Neues Widget" : "Widget bearbeiten");
        stage = new FrameLayout(home);
        layout.addView(stage, MATCH_PARENT, home.dp(150));
        home.space(layout, 8);
        ScrollView scroll = new ScrollView(home);
        body = home.box(true);
        body.setGravity(Gravity.START);
        scroll.addView(body, MATCH_PARENT, WRAP_CONTENT);
        layout.addView(scroll, new LinearLayout.LayoutParams(MATCH_PARENT, 0, 1));
        LinearLayout buttons = home.box(false);
        home.equal(buttons, home.button("Abbrechen", () -> home.widgetMenu(WidgetPicker.OWN)));
        TextView save = home.button("Speichern", this::save);
        save.setTextColor(0xff171824);
        save.setBackground(home.shape(home.accent(), 16));
        home.equal(buttons, save);
        layout.addView(buttons, MATCH_PARENT, WRAP_CONTENT);
        build();
        home.showSheet(layout);
        draw();
    }

    private void draw() {
        stage.removeAllViews();
        stage.addView(new Preview(home, new FancyWidgets(home).own(widget, picture, false), home.dp(220), 0),
                MATCH_PARENT, MATCH_PARENT);
    }

    private void build() {
        body.removeAllViews();
        if (fresh) {
            home.section(body, "Vorlage");
            chips(TEMPLATES, this::template);
        }
        home.section(body, "Text");
        text = new EditText(home);
        text.setText(widget.text);
        text.setMinLines(2);
        text.setMaxLines(6);
        text.setGravity(Gravity.TOP);
        text.setFilters(new InputFilter[]{new InputFilter.LengthFilter(400)});
        text.setPadding(home.dp(14), home.dp(10), home.dp(14), home.dp(10));
        text.setBackground(home.shape(0x22ffffff, 16));
        text.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int start, int count, int after) { }
            public void onTextChanged(CharSequence s, int start, int before, int count) {
                widget.text = s.toString();
                draw();
            }
            public void afterTextChanged(Editable s) { }
        });
        body.addView(text, MATCH_PARENT, WRAP_CONTENT);
        home.space(body, 6);
        chips(OwnWidget.VALUES, value -> {
            int at = Math.max(0, text.getSelectionStart());
            text.getText().replace(Math.min(at, text.getSelectionEnd() < 0 ? at : text.getSelectionEnd()),
                    Math.max(at, text.getSelectionEnd()), value);
        });
        slider("Textgröße", 8, 60, widget.size, n -> widget.size = n);
        toggle("Erste Zeile groß", widget.headline, on -> widget.headline = on);
        toggle("Fett", widget.bold, on -> widget.bold = on);
        LinearLayout align = home.box(false);
        String[] sides = {"Links", "Mitte", "Rechts"};
        for (int i = 0; i < 3; i++) {
            int side = i;
            TextView t = home.button(sides[i], () -> { widget.align = side; build(); draw(); });
            if (i == widget.align) t.setTextColor(home.accent());
            home.equal(align, t);
        }
        body.addView(align, MATCH_PARENT, WRAP_CONTENT);

        home.section(body, "Textfarbe");
        colors(widget.color, color -> widget.color = color);
        home.section(body, "Kartenfarbe");
        colors(widget.card, color -> widget.card = color);
        slider("Deckkraft der Karte (%)", 0, 100, widget.opacity, n -> widget.opacity = n);
        slider("Ecken", 0, 60, widget.radius, n -> widget.radius = n);

        home.section(body, "Bild");
        LinearLayout images = home.box(false);
        home.equal(images, home.button(picture == null ? "Bild auswählen" : "Bild ändern", () -> home.pickPicture(image -> {
            picture = image;
            widget.picture = true;
            build();
            draw();
        })));
        if (picture != null) home.equal(images, home.button("Bild entfernen", () -> {
            picture = null;
            widget.picture = false;
            build();
            draw();
        }));
        body.addView(images, MATCH_PARENT, WRAP_CONTENT);

        home.section(body, "Beim Antippen");
        body.addView(home.button(home.tapName(widget.tap), this::chooseTap), MATCH_PARENT, WRAP_CONTENT);
        home.space(body, 16);
    }

    private void template(String name) {
        widget.headline = true;
        widget.bold = false;
        widget.align = 1;
        switch (name) {
            case "Akku": widget.text = "{akku}\nAkku"; break;
            case "Countdown":
                java.time.LocalDate today = java.time.LocalDate.now();
                boolean over = today.isAfter(java.time.LocalDate.of(today.getYear(), 12, 24));
                widget.text = "{tage:24.12." + (today.getYear() + (over ? 1 : 0)) + "}\nTage bis Weihnachten";
                break;
            case "Notiz":
                widget.text = "Nicht vergessen\nHier steht deine Notiz.";
                widget.headline = false;
                widget.align = 0;
                break;
            case "App-Knopf":
                widget.text = "Los geht’s";
                widget.headline = false;
                widget.bold = true;
                build();
                draw();
                chooseTap();
                return;
            default: widget.text = "{zeit}\n{tag}, {datum}";
        }
        build();
        draw();
    }

    private void chooseTap() {
        new AlertDialog.Builder(home).setTitle("Beim Antippen")
                .setItems(new String[]{"Nichts tun", "App öffnen …", "Webseite öffnen …"}, (d, i) -> {
                    if (i == 0) { widget.tap = ""; build(); }
                    else if (i == 1) home.pickApp(app -> { widget.tap = app; build(); });
                    else {
                        EditText address = new EditText(home);
                        address.setSingleLine();
                        address.setHint("crazymine.de");
                        address.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
                        if (!widget.tap.startsWith(HomeItems.APP)) address.setText(widget.tap);
                        new AlertDialog.Builder(home).setTitle("Webseite").setView(address)
                                .setPositiveButton("Übernehmen", (dialog, which) -> {
                                    String url = address.getText().toString().trim();
                                    widget.tap = url.isEmpty() || url.matches("(?i)https?://.*") ? url : "https://" + url;
                                    build();
                                }).setNegativeButton("Abbrechen", null).show();
                    }
                }).show();
    }

    private void chips(String[] names, Consumer<String> tap) {
        HorizontalScrollView scroll = new HorizontalScrollView(home);
        scroll.setHorizontalScrollBarEnabled(false);
        LinearLayout row = home.box(false);
        for (String name : names) {
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(WRAP_CONTENT, WRAP_CONTENT);
            p.setMarginEnd(home.dp(6));
            row.addView(home.button(name, () -> tap.accept(name)), p);
        }
        scroll.addView(row);
        body.addView(scroll, MATCH_PARENT, WRAP_CONTENT);
    }

    private void slider(String title, int min, int max, int value, IntConsumer change) {
        TextView label = home.label(title + "   " + value, 14, Color.WHITE);
        label.setPadding(0, home.dp(10), 0, 0);
        body.addView(label, MATCH_PARENT, WRAP_CONTENT);
        SeekBar bar = new SeekBar(home);
        bar.setMin(min);
        bar.setMax(max);
        bar.setProgress(value);
        bar.setContentDescription(title);
        bar.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            public void onProgressChanged(SeekBar s, int n, boolean user) {
                label.setText(title + "   " + n);
                change.accept(n);
                draw();
            }
            public void onStartTrackingTouch(SeekBar s) { }
            public void onStopTrackingTouch(SeekBar s) { }
        });
        body.addView(bar, MATCH_PARENT, home.dp(44));
    }

    private void toggle(String title, boolean on, Consumer<Boolean> change) {
        Switch option = new Switch(home);
        option.setText(title);
        option.setChecked(on);
        option.setOnCheckedChangeListener((v, checked) -> { change.accept(checked); draw(); });
        body.addView(option, MATCH_PARENT, home.dp(48));
    }

    private void colors(int current, IntConsumer change) {
        HorizontalScrollView scroll = new HorizontalScrollView(home);
        scroll.setHorizontalScrollBarEnabled(false);
        LinearLayout row = home.box(false);
        for (int color : COLORS) {
            View dot = new View(home);
            android.graphics.drawable.GradientDrawable shape = home.shape(color, 21);
            if (color == current) shape.setStroke(home.dp(3), home.accent() == color ? Color.WHITE : home.accent());
            dot.setBackground(shape);
            dot.setContentDescription(String.format("Farbe #%06X", color & 0xffffff));
            home.action(dot, () -> { change.accept(color); build(); draw(); });
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams(home.dp(42), home.dp(42));
            p.setMarginEnd(home.dp(8));
            row.addView(dot, p);
        }
        row.addView(home.button(String.format("#%06X …", current & 0xffffff), () -> {
            EditText code = new EditText(home);
            code.setSingleLine();
            code.setText(String.format("#%06X", current & 0xffffff));
            new AlertDialog.Builder(home).setTitle("Farbcode").setView(code)
                    .setPositiveButton("Übernehmen", (d, i) -> {
                        String value = code.getText().toString().trim().replace("#", "");
                        if (!value.matches("[0-9a-fA-F]{6}")) { home.note("Bitte sechs Zeichen eingeben, zum Beispiel #38C6F4"); return; }
                        change.accept(0xff000000 | Integer.parseInt(value, 16));
                        build();
                        draw();
                    }).setNegativeButton("Abbrechen", null).show();
        }));
        scroll.addView(row);
        body.addView(scroll, MATCH_PARENT, WRAP_CONTENT);
    }

    private void save() {
        if (widget.text.trim().isEmpty() && picture == null) { home.note("Gib einen Text ein oder wähle ein Bild."); return; }
        home.saveOwn(id, widget, picture);
    }
}
