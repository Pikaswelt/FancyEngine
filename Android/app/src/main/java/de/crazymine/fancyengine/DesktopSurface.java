package de.crazymine.fancyengine;

import android.content.SharedPreferences;
import android.graphics.*;
import android.view.*;
import android.widget.ScrollView;
import java.util.ArrayList;
import java.util.List;

/** A scrollable desktop. Each view keeps its own position, scale and opacity. */
final class DesktopSurface extends ViewGroup {
    private final HomeActivity home;
    private final SharedPreferences prefs;
    private final String prefix;
    private final ScrollView scroll;
    private final Paint pen = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final int gap;
    private int viewport;
    private boolean editing, dragging, resizing, pending;
    private View selected, pressed;
    private float downX, downY, startX, startY, startScale;
    private final int slop;
    private final List<Rect> used = new ArrayList<>();

    private static class Tile extends LayoutParams {
        final String id;
        float x, y, scale = 1, opacity = 1;
        boolean placed;
        Tile(String id, int width, int height) {
            super(width, height);
            this.id = id;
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

    void add(String id, View view, int width, int height) {
        Tile tile = new Tile(id, width, height);
        String key = prefix + id;
        if (prefs.contains(key + ".x")) {
            tile.placed = true;
            tile.x = prefs.getFloat(key + ".x", 0) * getResources().getDisplayMetrics().density;
            tile.y = prefs.getFloat(key + ".y", 0) * getResources().getDisplayMetrics().density;
            tile.scale = prefs.getFloat(key + ".scale", 1);
            tile.opacity = prefs.getFloat(key + ".opacity", 1);
        }
        view.setPivotX(0);
        view.setPivotY(0);
        addView(view, tile);
    }

    private Tile tile(View v) { return (Tile)v.getLayoutParams(); }
    private float width(View v) { return v.getMeasuredWidth() * tile(v).scale; }
    private float height(View v) { return v.getMeasuredHeight() * tile(v).scale; }
    private static float clamp(float value, float max) { return Math.max(0, Math.min(value, max)); }

    private void save(View view, SharedPreferences.Editor edit) {
        Tile tile = tile(view);
        String key = prefix + tile.id;
        float density = getResources().getDisplayMetrics().density;
        edit.putFloat(key + ".x", tile.x / density).putFloat(key + ".y", tile.y / density)
                .putFloat(key + ".scale", tile.scale).putFloat(key + ".opacity", tile.opacity);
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
            p.opacity = p.scale = 1;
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

    @Override protected void onMeasure(int widthSpec, int heightSpec) {
        int w = MeasureSpec.getSize(widthSpec);
        viewport = MeasureSpec.getSize(heightSpec);
        if (viewport == 0) viewport = scroll.getHeight();
        used.clear();
        int bottom = viewport;
        for (int i = 0; i < getChildCount(); i++) {
            View v = getChildAt(i);
            Tile p = tile(v);
            int size = p.width < 0 ? w : Math.min(p.width, w);
            v.measure(MeasureSpec.makeMeasureSpec(size, MeasureSpec.EXACTLY),
                    MeasureSpec.makeMeasureSpec(Math.max(0,p.height), p.height < 0 ? MeasureSpec.UNSPECIFIED : MeasureSpec.EXACTLY));
            if (w > 0) p.scale = Math.min(p.scale, (float)w / Math.max(1,v.getMeasuredWidth()));
        }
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
        }
    }

    private View hit(float x, float y) {
        for (int i = getChildCount()-1; i >= 0; i--) {
            View v = getChildAt(i);
            Tile p = tile(v);
            if (x >= p.x && y >= p.y && x <= p.x + width(v) && y <= p.y + height(v)) return v;
        }
        return null;
    }

    private void begin(View view, boolean resize) {
        selected = view;
        dragging = view != null;
        resizing = resize;
        if (dragging) {
            Tile p = tile(view);
            startX = p.x;
            startY = p.y;
            startScale = p.scale;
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
        begin(pressed, false);
    };

    private boolean handle(float x, float y) {
        if (selected == null) return false;
        Tile p = tile(selected);
        return Math.abs(x - (p.x + width(selected))) < home.dp(24)
                && Math.abs(y - (p.y + height(selected))) < home.dp(24);
    }

    @Override public boolean dispatchTouchEvent(MotionEvent event) {
        float x = event.getX(), y = event.getY();
        int action = event.getActionMasked();
        if (action == MotionEvent.ACTION_DOWN) {
            downX = x;
            downY = y;
            pressed = hit(x,y);
            if (editing) {
                boolean resize = handle(x,y);
                begin(resize ? selected : pressed, resize);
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
            if (resizing) {
                float w = selected.getMeasuredWidth(), h = selected.getMeasuredHeight();
                float scale = startScale + (w * dx + h * dy) / (w*w + h*h);
                p.scale = Math.min((getWidth() - p.x) / w, Math.max(.4f, Math.min(3f, scale)));
            } else {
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
                p.x = startX; p.y = startY; p.scale = startScale;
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
            if (v == selected) {
                pen.setStyle(Paint.Style.FILL);
                canvas.drawCircle(right-gap, bottom-gap, gap, pen);
                pen.setColor(0xff171824);
                pen.setStyle(Paint.Style.STROKE);
                pen.setStrokeWidth(home.dp(1));
                canvas.drawLine(right-11*gap/8f,bottom-5*gap/8f,right-5*gap/8f,bottom-11*gap/8f,pen);
            }
        }
    }
}
