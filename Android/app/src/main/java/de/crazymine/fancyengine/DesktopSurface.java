package de.crazymine.fancyengine;

import android.appwidget.AppWidgetHostView;
import android.content.SharedPreferences;
import android.graphics.*;
import android.view.*;
import android.widget.ScrollView;
import java.util.ArrayList;
import java.util.List;

/** A scrollable desktop. Each view keeps its own position, width, height and opacity. */
final class DesktopSurface extends ViewGroup {
    private final HomeActivity home;
    private final SharedPreferences prefs;
    private final String prefix;
    private final ScrollView scroll;
    private final Paint pen = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final int gap;
    private int viewport;
    private static final int MOVE = 0, RIGHT = 1, BOTTOM = 2;
    private int mode;
    private boolean editing, dragging, pending;
    private View selected, pressed;
    private float downX, downY, startX, startY, startW, startH;
    private final int slop;
    private final List<Rect> used = new ArrayList<>();

    private static class Tile extends LayoutParams {
        final String id;
        /** Stretched content gets the exact size. Everything else is scaled to fit without distortion. */
        final boolean stretch;
        float x, y, opacity = 1;
        /** Size chosen by the user in pixels, 0 while the content decides. */
        float w, h;
        /** Factor saved by versions up to 0.1.3, converted to a size once the content is measured. */
        float legacy;
        float boxW, boxH, scale = 1;
        int sentW, sentH;
        boolean placed;
        Tile(String id, int width, int height, boolean stretch) {
            super(width, height);
            this.id = id;
            this.stretch = stretch;
        }
    }

    DesktopSurface(HomeActivity home, SharedPreferences prefs, int profile, ScrollView scroll) {
        super(home);
        this.home = home;
        this.prefs = prefs;
        this.scroll = scroll;
        prefix = "desk." + profile + "." + getResources().getConfiguration().orientation + ".";
        gap = home.dp(8);
        slop = ViewConfiguration.get(home).getScaledTouchSlop();
        setClipChildren(false);
        setFocusable(true);
    }

    void add(String id, View view, int width, int height, boolean stretch) {
        Tile tile = new Tile(id, width, height, stretch);
        String key = prefix + id;
        if (prefs.contains(key + ".x")) {
            float density = getResources().getDisplayMetrics().density;
            tile.placed = true;
            tile.x = prefs.getFloat(key + ".x", 0) * density;
            tile.y = prefs.getFloat(key + ".y", 0) * density;
            tile.w = prefs.getFloat(key + ".w", 0) * density;
            tile.h = prefs.getFloat(key + ".h", 0) * density;
            tile.legacy = prefs.getFloat(key + ".scale", 0);
            tile.opacity = prefs.getFloat(key + ".opacity", 1);
        }
        view.setPivotX(0);
        view.setPivotY(0);
        addView(view, tile);
    }

    private Tile tile(View v) { return (Tile)v.getLayoutParams(); }
    private float width(View v) { return tile(v).boxW; }
    private float height(View v) { return tile(v).boxH; }
    private static float clamp(float value, float max) { return Math.max(0, Math.min(value, max)); }

    private void save(View view, SharedPreferences.Editor edit) {
        Tile tile = tile(view);
        String key = prefix + tile.id;
        float density = getResources().getDisplayMetrics().density;
        edit.putFloat(key + ".x", tile.x / density).putFloat(key + ".y", tile.y / density)
                .putFloat(key + ".w", tile.w / density).putFloat(key + ".h", tile.h / density)
                .putFloat(key + ".opacity", tile.opacity).remove(key + ".scale");
    }

    void save() {
        SharedPreferences.Editor edit = prefs.edit();
        for (int i = 0; i < getChildCount(); i++) save(getChildAt(i), edit);
        edit.apply();
    }

    void reset() {
        SharedPreferences.Editor edit = prefs.edit();
        for (String key : prefs.getAll().keySet()) if (key.startsWith(prefix)) edit.remove(key);
        edit.apply();
        for (int i = 0; i < getChildCount(); i++) {
            Tile p = tile(getChildAt(i));
            p.placed = false;
            p.opacity = 1;
            p.w = p.h = p.legacy = 0;
        }
        scroll.scrollTo(0, 0);
        requestLayout();
    }

    void select(String id) {
        for (int i = 0; i < getChildCount(); i++) {
            View v = getChildAt(i);
            if (tile(v).id.equals(id)) {
                selected = v;
                if (tile(v).y < scroll.getScrollY() || tile(v).y + height(v) > scroll.getScrollY() + viewport) {
                    scroll.smoothScrollTo(0, Math.max(0, (int)tile(v).y - gap));
                }
                invalidate();
                return;
            }
        }
    }

    String selection() { return selected == null ? null : tile(selected).id; }
    boolean editing() { return editing; }

    void edit(boolean on) {
        if (editing == on) return;
        editing = on;
        if (!on) {
            save();
            dragging = false;
            selected = null;
        }
        home.editingChanged(on);
        invalidate();
    }

    void fade() {
        if (selected == null) { home.note("Tippe zuerst auf ein Element."); return; }
        Tile p = tile(selected);
        p.opacity = p.opacity <= .31f ? 1f : Math.max(.3f, p.opacity - .1f);
        selected.setAlpha(p.opacity);
        home.note("Deckkraft " + Math.round(p.opacity * 100) + " %");
        save();
    }

    private boolean free(Rect rect) {
        for (Rect other : used) if (Rect.intersects(rect, other)) return false;
        return true;
    }

    private void place(View child, int w) {
        Tile p = tile(child);
        int x = 0, y = 0, cw = Math.round(width(child)), ch = Math.round(height(child));
        boolean audio = p.id.equals(HomeItems.SOUND);
        boolean app = p.id.startsWith(HomeItems.APP);
        if (!p.placed) {
            x = audio ? (w - cw) / 2 : 0;
            y = audio ? Math.max(0, Math.round(viewport * .79f) - ch / 2)
                    : p.id.equals(HomeItems.CLOCK) && viewport > home.dp(440) ? home.dp(52) : gap;
            Rect candidate = new Rect(x, y, x + cw, y + ch);
            if (!free(candidate)) {
                y = gap;
                while (true) {
                    int next = Integer.MAX_VALUE;
                    for (Rect other : used) if (other.bottom > y) next = Math.min(next, other.bottom);
                    for (x = 0; x + cw <= w; x += app ? cw + gap : w + 1) {
                        candidate.offsetTo(x, y);
                        if (free(candidate)) break;
                    }
                    if (x + cw <= w) break;
                    if (next == Integer.MAX_VALUE) { x = 0; break; }
                    y = next;
                }
            }
            p.x = x;
            p.y = y;
            p.placed = true;
        }
        p.x = clamp(p.x, w - width(child));
        used.add(new Rect((int)p.x, (int)p.y, (int)p.x + cw + gap, (int)p.y + ch + gap));
    }

    private static int exactly(float size) {
        return MeasureSpec.makeMeasureSpec(Math.max(1, Math.round(size)), MeasureSpec.EXACTLY);
    }

    private void measureTile(View v, int w) {
        Tile p = tile(v);
        float baseW = p.width < 0 ? w : Math.min(p.width, w), baseH = p.height;
        if (!p.stretch) {
            v.measure(exactly(baseW), MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED));
            baseH = v.getMeasuredHeight();
        }
        if (w == 0) return;
        if (p.legacy > 0) {
            // Android widgets used the whole width before 0.2.0.
            float oldW = v instanceof AppWidgetHostView ? w : baseW;
            if (p.legacy != 1 || oldW != baseW) {
                p.w = oldW * p.legacy;
                p.h = baseH * p.legacy;
            }
            p.legacy = 0;
        }
        p.boxW = Math.min(w, p.w > 0 ? p.w : baseW);
        p.boxH = p.h > 0 ? p.h : baseH;
        p.scale = p.stretch ? 1 : TileSize.fit(baseW, baseH, p.boxW, p.boxH);
        v.measure(exactly(p.boxW / p.scale), exactly(p.boxH / p.scale));
    }

    @Override protected void onMeasure(int widthSpec, int heightSpec) {
        int w = MeasureSpec.getSize(widthSpec);
        viewport = MeasureSpec.getSize(heightSpec);
        if (viewport == 0) viewport = scroll.getHeight();
        used.clear();
        int bottom = viewport;
        for (int i = 0; i < getChildCount(); i++) measureTile(getChildAt(i), w);
        // Reserve existing positions before looking for a free spot for new items.
        if (w > 0 && viewport > 0) {
            for (int i = 0; i < getChildCount(); i++) {
                View v = getChildAt(i);
                if (tile(v).placed) place(v, w);
            }
            for (int i = 0; i < getChildCount(); i++) {
                View v = getChildAt(i);
                if (!tile(v).placed) place(v, w);
                bottom = Math.max(bottom, (int)Math.ceil(tile(v).y + height(v)) + gap);
            }
        }
        setMeasuredDimension(w, bottom);
    }

    private void locate(View v) {
        Tile p = tile(v);
        v.setScaleX(p.scale);
        v.setScaleY(p.scale);
        v.setAlpha(p.opacity);
        v.setTranslationX(p.x);
        v.setTranslationY(p.y);
    }

    @Override protected void onLayout(boolean changed, int l, int t, int r, int b) {
        for (int i = 0; i < getChildCount(); i++) {
            View v = getChildAt(i);
            v.layout(0, 0, v.getMeasuredWidth(), v.getMeasuredHeight());
            locate(v);
            if (v instanceof AppWidgetHostView && !dragging) resized((AppWidgetHostView)v);
        }
        excludeSystemGestures();
    }

    /** Tells the other app about the new size, so it can switch to a matching layout. */
    @SuppressWarnings("deprecation")
    private void resized(AppWidgetHostView v) {
        Tile p = tile(v);
        float density = getResources().getDisplayMetrics().density;
        int w = Math.round(p.boxW / density), h = Math.round(p.boxH / density);
        if (w == p.sentW && h == p.sentH) return;
        p.sentW = w;
        p.sentH = h;
        v.post(() -> { if (v.isAttachedToWindow()) v.updateAppWidgetSize(null, w, h, w, h); });
    }

    /** Resizing at the screen edge must not trigger Android's back gesture. */
    private void excludeSystemGestures() {
        if (android.os.Build.VERSION.SDK_INT < 29) return;
        List<Rect> areas = new ArrayList<>();
        if (editing && selected != null) {
            Tile p = tile(selected);
            int middle = Math.round(p.y + p.boxH / 2), reach = home.dp(40);
            areas.add(new Rect(0, middle - reach, getWidth(), middle + reach));
            areas.add(new Rect(0, Math.round(p.y + p.boxH) - reach, getWidth(), Math.round(p.y + p.boxH) + reach / 2));
        }
        setSystemGestureExclusionRects(areas);
    }

    boolean emptyAt(float x, float y) { return hit(x, y) == null; }

    private View hit(float x, float y) {
        for (int i = getChildCount()-1; i >= 0; i--) {
            View v = getChildAt(i);
            Tile p = tile(v);
            if (x >= p.x && y >= p.y && x <= p.x + width(v) && y <= p.y + height(v)) return v;
        }
        return null;
    }

    private void begin(View view, int how) {
        selected = view;
        dragging = view != null;
        mode = how;
        if (dragging) {
            Tile p = tile(view);
            startX = p.x;
            startY = p.y;
            startW = p.boxW;
            startH = p.boxH;
            requestDisallowInterceptTouchEvent(true);
            view.bringToFront();
        }
        invalidate();
    }

    private final Runnable hold = () -> {
        if (!pending || !isShown()) return;
        pending = false;
        MotionEvent cancel = MotionEvent.obtain(0, android.os.SystemClock.uptimeMillis(),
                MotionEvent.ACTION_CANCEL, downX, downY, 0);
        super.dispatchTouchEvent(cancel);
        cancel.recycle();
        performHapticFeedback(HapticFeedbackConstants.LONG_PRESS);
        edit(true);
        begin(pressed, MOVE);
    };

    /** The corner changes both sides, the grips in the middle of an edge only one. */
    private int handle(float x, float y) {
        if (selected == null) return MOVE;
        Tile p = tile(selected);
        float right = x - (p.x + p.boxW), bottom = y - (p.y + p.boxH);
        int out = home.dp(26);
        float inX = Math.min(home.dp(22), p.boxW / 3), inY = Math.min(home.dp(22), p.boxH / 3);
        boolean atRight = right > -inX && right < out, atBottom = bottom > -inY && bottom < out;
        if (atRight && atBottom) return RIGHT | BOTTOM;
        if (atRight && Math.abs(y - (p.y + p.boxH / 2)) < Math.max(home.dp(24), p.boxH / 4)) return RIGHT;
        if (atBottom && Math.abs(x - (p.x + p.boxW / 2)) < Math.max(home.dp(24), p.boxW / 4)) return BOTTOM;
        return MOVE;
    }

    private void resize(Tile p, float dx, float dy) {
        p.w = (mode & RIGHT) == 0 ? startW : TileSize.clamp(startW + dx, home.dp(40), getWidth() - p.x);
        p.h = (mode & BOTTOM) == 0 ? startH : TileSize.clamp(startH + dy, home.dp(28), home.dp(1600));
        requestLayout();
    }

    @Override public boolean dispatchTouchEvent(MotionEvent event) {
        float x = event.getX(), y = event.getY();
        int action = event.getActionMasked();
        if (action == MotionEvent.ACTION_DOWN) {
            downX = x;
            downY = y;
            pressed = hit(x,y);
            if (editing) {
                int how = handle(x,y);
                begin(how == MOVE ? pressed : selected, how);
            } else {
                pending = true;
                postDelayed(hold, ViewConfiguration.getLongPressTimeout());
            }
        } else if (pending && (action != MotionEvent.ACTION_MOVE ||
                Math.hypot(x - downX, y - downY) > slop)) {
            pending = false;
            removeCallbacks(hold);
        }
        if (!editing) {
            super.dispatchTouchEvent(event);
            return true;
        }
        if (!dragging) return true;
        Tile p = tile(selected);
        if (action == MotionEvent.ACTION_MOVE) {
            float dx = x - downX, dy = y - downY;
            if (mode != MOVE) resize(p, dx, dy);
            else {
                p.x = clamp(startX + dx, getWidth() - width(selected));
                p.y = Math.max(0, startY + dy);
            }
            locate(selected);
            if (p.y + height(selected) > getHeight()) requestLayout();
            int edge = home.dp(28);
            if (y - scroll.getScrollY() < edge) scroll.scrollBy(0, -gap);
            else if (y - scroll.getScrollY() > viewport - edge) scroll.scrollBy(0, gap);
            invalidate();
        } else if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
            if (action == MotionEvent.ACTION_CANCEL) {
                p.x = startX; p.y = startY;
                if (mode != MOVE) { p.w = startW; p.h = startH; }
                locate(selected);
            }
            dragging = false;
            requestDisallowInterceptTouchEvent(false);
            save();
            requestLayout();
        }
        return true;
    }

    @Override protected void onDetachedFromWindow() {
        removeCallbacks(hold);
        super.onDetachedFromWindow();
    }

    @Override protected void dispatchDraw(Canvas canvas) {
        super.dispatchDraw(canvas);
        if (!editing) return;
        for (int i = 0; i < getChildCount(); i++) {
            View v = getChildAt(i);
            Tile p = tile(v);
            float right = p.x + width(v), bottom = p.y + height(v);
            pen.setStyle(Paint.Style.STROKE);
            pen.setStrokeWidth(home.dp(1));
            pen.setColor(v == selected ? home.accent() : 0x99ffffff);
            canvas.drawRoundRect(p.x+1,p.y+1,right-1,bottom-1, gap, gap,pen);
            if (v != selected) continue;
            grip(canvas, right, (p.y + bottom) / 2, home.dp(3), home.dp(13));
            grip(canvas, (p.x + right) / 2, bottom, home.dp(13), home.dp(3));
            grip(canvas, right, bottom, gap, gap);
            if (dragging && mode != MOVE) {
                float density = getResources().getDisplayMetrics().density;
                String size = Math.round(p.boxW / density) + " × " + Math.round(p.boxH / density);
                pen.setTextSize(home.dp(13));
                pen.setTextAlign(Paint.Align.CENTER);
                float half = pen.measureText(size) / 2 + gap, x = (p.x + right) / 2, y = (p.y + bottom) / 2;
                pen.setStyle(Paint.Style.FILL);
                pen.setColor(0xe6171824);
                canvas.drawRoundRect(x - half, y - home.dp(14), x + half, y + home.dp(14), gap, gap, pen);
                pen.setColor(0xffffffff);
                canvas.drawText(size, x, y + home.dp(5), pen);
            }
        }
    }

    private void grip(Canvas canvas, float x, float y, float halfW, float halfH) {
        float radius = Math.min(halfW, halfH);
        pen.setStyle(Paint.Style.FILL);
        pen.setColor(home.accent());
        canvas.drawRoundRect(x - halfW, y - halfH, x + halfW, y + halfH, radius, radius, pen);
        pen.setStyle(Paint.Style.STROKE);
        pen.setStrokeWidth(home.dp(1));
        pen.setColor(0xff171824);
        canvas.drawRoundRect(x - halfW, y - halfH, x + halfW, y + halfH, radius, radius, pen);
    }
}
