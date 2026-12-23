package de.crazymine.fancyengine;

import android.content.Intent;
import android.graphics.*;
import android.os.BatteryManager;
import android.provider.CalendarContract;
import android.view.Gravity;
import android.view.View;
import android.widget.LinearLayout;
import android.widget.TextView;
import java.time.LocalDate;
import java.time.YearMonth;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.time.temporal.ChronoUnit;
import java.util.Locale;
import static android.view.ViewGroup.LayoutParams.*;

final class FancyWidgets {
    private final HomeActivity home;
    private static final DateTimeFormatter MONTH = DateTimeFormatter.ofPattern("MMMM yyyy", Locale.GERMANY);
    private static final DateTimeFormatter DATE = DateTimeFormatter.ofPattern("d. MMMM yyyy", Locale.GERMANY);

    FancyWidgets(HomeActivity home) { this.home = home; }

    private LinearLayout card() {
        LinearLayout box = home.box(true);
        box.setPadding(home.dp(14), home.dp(8), home.dp(14), home.dp(12));
        box.setBackground(home.shape(0xdd161826, 22));
        box.setGravity(Gravity.START | Gravity.CENTER_VERTICAL);
        return box;
    }

    private void openDay(LocalDate date) {
        long time = date.atStartOfDay(ZoneId.systemDefault()).toInstant().toEpochMilli();
        home.open(new Intent(Intent.ACTION_VIEW, CalendarContract.CONTENT_URI.buildUpon()
                .appendPath("time").appendPath(Long.toString(time)).build()));
    }

    View calendar() {
        LinearLayout card = card();
        month(card, YearMonth.now());
        return card;
    }

    private void month(LinearLayout card, YearMonth month) {
        card.removeAllViews();
        LinearLayout header = home.box(false);
        TextView title = home.label(month.format(MONTH), 18, Color.WHITE);
        home.action(title, () -> month(card, YearMonth.now()));
        header.addView(title, new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1));
        header.addView(home.tool("Voriger Monat", R.drawable.back_month, () -> month(card, month.minusMonths(1))));
        header.addView(home.tool("Nächster Monat", R.drawable.next_month, () -> month(card, month.plusMonths(1))));
        card.addView(header, MATCH_PARENT, WRAP_CONTENT);
        int start = month.atDay(1).getDayOfWeek().getValue() - 1;
        String[] days = {"Mo", "Di", "Mi", "Do", "Fr", "Sa", "So"};
        LocalDate today = LocalDate.now();
        LinearLayout row = null;
        for (int i = -7; i < 7 * ((start + month.lengthOfMonth() + 6) / 7); i++) {
            if (i % 7 == 0) {
                row = home.box(false);
                // Extra height is shared by the weeks.
                card.addView(row, new LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT, 1));
            }
            int day = i - start + 1;
            TextView t = home.label(i < 0 ? days[i + 7] : "", 14, i < 0 ? home.accent() : Color.WHITE);
            t.setGravity(Gravity.CENTER);
            if (day > 0 && day <= month.lengthOfMonth()) {
                LocalDate date = month.atDay(day);
                t.setText(String.format(Locale.GERMANY, "%d", day));
                t.setContentDescription(date.format(DATE));
                if (today.equals(date)) {
                    t.setBackground(home.shape(home.accent(), 18));
                    t.setTextColor(0xff151624);
                }
                home.action(t, () -> openDay(date));
            }
            row.addView(t, new LinearLayout.LayoutParams(0, home.dp(34), 1));
        }
    }

    View countdown(String label, long epochDay, Runnable change) {
        LinearLayout box = card();
        LocalDate target = LocalDate.ofEpochDay(epochDay);
        box.addView(home.label(label, 15, home.accent()));
        TextView remaining = home.label("", 28, Color.WHITE);
        box.addView(remaining);
        box.addView(home.label(target.format(DATE), 14, 0xffc6c7d2));
        refresh(box, () -> {
            long days = ChronoUnit.DAYS.between(LocalDate.now(), target);
            remaining.setText(days == 0 ? "Heute" : days == 1 ? "Noch ein Tag" : days > 1 ?
                    "Noch " + days + " Tage" : days == -1 ? "Gestern" : "Vor " + (-days) + " Tagen");
        });
        home.action(box, change);
        return box;
    }

    View battery() {
        LinearLayout box = card();
        TextView label = home.label("", 18, Color.WHITE);
        box.addView(label, MATCH_PARENT, home.dp(38));
        android.widget.ProgressBar level = new android.widget.ProgressBar(home, null,
                android.R.attr.progressBarStyleHorizontal);
        level.setProgressTintList(android.content.res.ColorStateList.valueOf(home.accent()));
        box.addView(level, MATCH_PARENT, home.dp(14));
        BatteryManager bm = home.getSystemService(BatteryManager.class);
        refresh(box, () -> {
            int value = bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY);
            label.setText(value >= 0 && value <= 100 ? (bm.isCharging() ? "Akku lädt · " : "Akku · ")
                    + value + " %" : "Akku");
            level.setProgress(value);
        });
        home.action(box, () -> home.open(new Intent(android.provider.Settings.ACTION_BATTERY_SAVER_SETTINGS)));
        return box;
    }

    View own(OwnWidget w, Bitmap picture, boolean live) {
        TextView t = home.label("", w.size, w.color);
        t.setPadding(home.dp(16), home.dp(12), home.dp(16), home.dp(12));
        t.setMinHeight(home.dp(56));
        t.setGravity(Gravity.CENTER_VERTICAL | new int[]{Gravity.START, Gravity.CENTER_HORIZONTAL, Gravity.END}[w.align]);
        if (w.bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        int alpha = Math.round(w.opacity * 2.55f);
        if (picture != null) {
            t.setBackground(new Picture(picture, home.dp(w.radius), alpha));
            t.setShadowLayer(home.dp(4), 0, home.dp(1), 0xcc000000);
        } else {
            android.graphics.drawable.GradientDrawable card = home.shape(w.card & 0xffffff | alpha << 24, w.radius);
            if (alpha == 0) card.setStroke(0, 0);
            t.setBackground(card);
        }
        BatteryManager bm = home.getSystemService(BatteryManager.class);
        refresh(t, () -> {
            String text = OwnWidget.fill(w.text, java.time.LocalDateTime.now(),
                    bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY), home.profileName());
            android.text.SpannableString styled = new android.text.SpannableString(text);
            int line = text.indexOf('\n');
            if (w.headline && !text.isEmpty()) styled.setSpan(new android.text.style.RelativeSizeSpan(2.2f), 0,
                    line < 0 ? text.length() : line, 0);
            if (!styled.toString().contentEquals(t.getText())) t.setText(styled);
        });
        if (live && !w.tap.isEmpty()) home.action(t, () -> home.runTap(w.tap));
        return t;
    }

    /** Picture as card background, cropped to fill any size. */
    private static final class Picture extends android.graphics.drawable.Drawable {
        private final Paint pen = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.FILTER_BITMAP_FLAG);
        private final Bitmap image;
        private final BitmapShader shader;
        private final float radius;

        Picture(Bitmap image, float radius, int alpha) {
            this.image = image;
            this.radius = radius;
            shader = new BitmapShader(image, Shader.TileMode.CLAMP, Shader.TileMode.CLAMP);
            pen.setShader(shader);
            pen.setAlpha(alpha);
        }

        @Override protected void onBoundsChange(Rect b) {
            float scale = Math.max((float)b.width() / image.getWidth(), (float)b.height() / image.getHeight());
            Matrix m = new Matrix();
            m.setScale(scale, scale);
            m.postTranslate((b.width() - image.getWidth() * scale) / 2, (b.height() - image.getHeight() * scale) / 2);
            shader.setLocalMatrix(m);
        }

        @Override public void draw(Canvas canvas) { canvas.drawRoundRect(new RectF(getBounds()), radius, radius, pen); }
        @Override public void setAlpha(int alpha) { }
        @Override public void setColorFilter(ColorFilter filter) { pen.setColorFilter(filter); }
        @Override public int getOpacity() { return PixelFormat.TRANSLUCENT; }
    }

    /** Right after the next full minute, but at least every 30 seconds. */
    private static long next() { return Math.min(30000, 60050 - System.currentTimeMillis() % 60000); }

    private void refresh(View view, Runnable task) {
        task.run();
        view.addOnAttachStateChangeListener(new View.OnAttachStateChangeListener() {
            final Runnable tick = new Runnable() {
                public void run() {
                    if (view.isShown()) task.run();
                    view.postDelayed(this, next());
                }
            };
            public void onViewAttachedToWindow(View v) { v.postDelayed(tick, next()); }
            public void onViewDetachedFromWindow(View v) { v.removeCallbacks(tick); }
        });
    }
}
