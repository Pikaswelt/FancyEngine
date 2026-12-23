package de.crazymine.fancyengine;

import android.appwidget.AppWidgetHostView;
import android.content.Context;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;

/** Shows another view at its real layout size, scaled down to fit. Touches go to the surrounding card. */
final class Preview extends ViewGroup {
    private final int naturalW, naturalH;

    /** @param naturalH height in pixels or 0 to use the content's height */
    Preview(Context context, View content, int naturalW, int naturalH) {
        super(context);
        this.naturalW = Math.max(1, naturalW);
        this.naturalH = naturalH;
        setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO_HIDE_DESCENDANTS);
        setDescendantFocusability(FOCUS_BLOCK_DESCENDANTS);
        content.setPivotX(0);
        content.setPivotY(0);
        addView(content);
    }

    @Override protected void onMeasure(int widthSpec, int heightSpec) {
        int w = MeasureSpec.getSize(widthSpec), h = MeasureSpec.getSize(heightSpec);
        View v = getChildAt(0);
        v.measure(MeasureSpec.makeMeasureSpec(naturalW, MeasureSpec.EXACTLY), naturalH > 0
                ? MeasureSpec.makeMeasureSpec(naturalH, MeasureSpec.EXACTLY)
                : MeasureSpec.makeMeasureSpec(0, MeasureSpec.UNSPECIFIED));
        setMeasuredDimension(w, h);
    }

    @Override protected void onLayout(boolean changed, int l, int t, int r, int b) {
        View v = getChildAt(0);
        int w = v.getMeasuredWidth(), h = v.getMeasuredHeight();
        float scale = Math.min(1.1f, TileSize.fit(w, h, r - l, b - t));
        v.layout(0, 0, w, h);
        // Preview layouts of other apps can be larger than their widget and expect to be fitted.
        View inner = v instanceof AppWidgetHostView ? ((ViewGroup)v).getChildAt(0) : null;
        if (inner != null) {
            float fit = Math.min(1, TileSize.fit(Math.max(1, inner.getWidth()), Math.max(1, inner.getHeight()), w, h));
            inner.setScaleX(fit);
            inner.setScaleY(fit);
            inner.setTranslationX((w - inner.getWidth()) / 2f - inner.getLeft());
            inner.setTranslationY((h - inner.getHeight()) / 2f - inner.getTop());
        }
        v.setScaleX(scale);
        v.setScaleY(scale);
        v.setTranslationX((r - l - w * scale) / 2);
        v.setTranslationY((b - t - h * scale) / 2);
    }

    @Override public boolean onInterceptTouchEvent(MotionEvent event) { return true; }
}
