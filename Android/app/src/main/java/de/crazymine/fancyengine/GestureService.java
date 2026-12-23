package de.crazymine.fancyengine;

import android.accessibilityservice.AccessibilityService;
import android.content.Context;
import android.graphics.*;
import android.os.*;
import android.provider.Settings;
import android.view.*;
import android.view.accessibility.AccessibilityEvent;
import java.util.ArrayList;
import java.util.List;

/**
 * Back, home and recents by swiping. Some manufacturers switch their own gestures off for other launchers.
 * The service only draws the strips and triggers Android's global actions. It never reads window content.
 */
public final class GestureService extends AccessibilityService {
    static final String STRIPS = "gesture.strips";
    private static GestureService running;
    private final List<View> strips = new ArrayList<>();

    static boolean active() { return running != null; }
    static boolean perform(int action) { return running != null && running.performGlobalAction(action); }
    static void refresh() { if (running != null) running.show(); }

    /** Android already handles the same swipes in its own gesture mode. */
    static boolean systemGestures(Context context) {
        return Settings.Secure.getInt(context.getContentResolver(), "navigation_mode", 0) == 2;
    }

    @Override protected void onServiceConnected() {
        running = this;
        show();
    }

    @Override public boolean onUnbind(android.content.Intent intent) {
        running = null;
        clear();
        return super.onUnbind(intent);
    }

    @Override public void onDestroy() {
        running = null;
        clear();
        super.onDestroy();
    }

    @Override public void onConfigurationChanged(android.content.res.Configuration config) {
        super.onConfigurationChanged(config);
        show();
    }

    @Override public void onAccessibilityEvent(AccessibilityEvent event) { }
    @Override public void onInterrupt() { }

    private int dp(int value) { return Math.round(value * getResources().getDisplayMetrics().density); }

    private void clear() {
        WindowManager windows = getSystemService(WindowManager.class);
        for (View strip : strips) {
            try { windows.removeView(strip); } catch (IllegalArgumentException ignored) { }
        }
        strips.clear();
    }

    private void show() {
        clear();
        if (!getSharedPreferences("home", MODE_PRIVATE).getBoolean(STRIPS, true) || systemGestures(this)) return;
        int height = getResources().getDisplayMetrics().heightPixels, width = getResources().getDisplayMetrics().widthPixels;
        add(new Strip(1), dp(14), height * 6 / 10, Gravity.START | Gravity.CENTER_VERTICAL);
        add(new Strip(-1), dp(14), height * 6 / 10, Gravity.END | Gravity.CENTER_VERTICAL);
        add(new Strip(0), Math.min(width / 2, dp(260)), dp(18), Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
    }

    private void add(View strip, int width, int height, int gravity) {
        WindowManager.LayoutParams p = new WindowManager.LayoutParams(width, height,
                WindowManager.LayoutParams.TYPE_ACCESSIBILITY_OVERLAY,
                WindowManager.LayoutParams.FLAG_NOT_FOCUSABLE | WindowManager.LayoutParams.FLAG_NOT_TOUCH_MODAL,
                PixelFormat.TRANSLUCENT);
        p.gravity = gravity;
        p.setTitle("FancyEngine Gesten");
        try {
            getSystemService(WindowManager.class).addView(strip, p);
            strips.add(strip);
        } catch (RuntimeException ignored) { }
    }

    private final class Strip extends View {
        /** 1 swipes right from the left edge, -1 left from the right edge, 0 up from the bottom. */
        private final int side;
        private final Paint pen = new Paint(Paint.ANTI_ALIAS_FLAG);
        private float startX, startY;
        private boolean reached, done;
        private final Runnable hold = () -> {
            done = true;
            performHapticFeedback(HapticFeedbackConstants.LONG_PRESS);
            performGlobalAction(GLOBAL_ACTION_RECENTS);
        };

        Strip(int side) {
            super(GestureService.this);
            this.side = side;
            setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);
        }

        @SuppressWarnings("ClickableViewAccessibility")
        @Override public boolean onTouchEvent(MotionEvent event) {
            int action = event.getActionMasked();
            if (action == MotionEvent.ACTION_DOWN) {
                startX = event.getRawX();
                startY = event.getRawY();
                reached = done = false;
            } else if (action == MotionEvent.ACTION_MOVE) {
                boolean far = side == 0 ? startY - event.getRawY() > dp(36)
                        : (event.getRawX() - startX) * side > dp(28);
                if (far != reached) {
                    reached = far;
                    if (far) performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);
                    removeCallbacks(hold);
                    if (far && side == 0 && !done) postDelayed(hold, 380);
                }
            } else {
                removeCallbacks(hold);
                if (action == MotionEvent.ACTION_UP && reached && !done) {
                    performGlobalAction(side == 0 ? GLOBAL_ACTION_HOME : GLOBAL_ACTION_BACK);
                }
                reached = false;
            }
            invalidate();
            return true;
        }

        @Override protected void onDraw(Canvas canvas) {
            pen.setColor(reached ? 0xddffffff : side == 0 ? 0x99ffffff : 0);
            float half = side == 0 ? dp(2) : dp(3), x = getWidth() / 2f, y = getHeight() / 2f;
            if (side == 0) canvas.drawRoundRect(x - dp(54), y - half, x + dp(54), y + half, half, half, pen);
            else canvas.drawRoundRect(x - half, y - dp(28), x + half, y + dp(28), half, half, pen);
        }
    }
}
