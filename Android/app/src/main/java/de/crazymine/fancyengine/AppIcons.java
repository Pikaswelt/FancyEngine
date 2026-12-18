package de.crazymine.fancyengine;

import android.content.Context;
import android.content.pm.ResolveInfo;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.drawable.BitmapDrawable;
import android.graphics.drawable.Drawable;
import android.os.Handler;
import android.os.Looper;
import android.util.LruCache;
import android.view.View;
import android.widget.ImageView;
import android.widget.TextView;
import java.lang.ref.WeakReference;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/** Cache pixels only. Android views mutate drawable bounds and callbacks independently. */
final class AppIcons {
    private final Context context;
    private final int size;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService loader = Executors.newSingleThreadExecutor();
    private final Map<String, List<WeakReference<View>>> pending = new HashMap<>();
    private final LruCache<String, Bitmap> cache = new LruCache<String, Bitmap>(12 * 1024 * 1024) {
        @Override protected int sizeOf(String key, Bitmap image) { return image.getAllocationByteCount(); }
    };

    AppIcons(Context context, int size) {
        this.context = context.getApplicationContext();
        this.size = size;
    }

    void bind(String id, ResolveInfo info, View target) {
        Bitmap cached = cache.get(id);
        if (target != null) {
            target.setTag(id);
            if (cached != null) show(target, cached);
            else if (target instanceof TextView) {
                Drawable placeholder = new android.graphics.drawable.ColorDrawable(0x00000000);
                placeholder.setBounds(0, 0, size, size);
                ((TextView) target).setCompoundDrawables(null, placeholder, null, null);
            }
        }
        if (cached != null) return;
        List<WeakReference<View>> waiting = pending.get(id);
        if (waiting == null) {
            waiting = new ArrayList<>();
            pending.put(id, waiting);
            load(id, info, waiting);
        }
        if (target != null) waiting.add(new WeakReference<>(target));
    }

    private void load(String id, ResolveInfo info, List<WeakReference<View>> waiting) {
        loader.execute(() -> {
            Bitmap pixels = Bitmap.createBitmap(size, size, Bitmap.Config.ARGB_8888);
            try {
                Drawable icon = info.loadIcon(context.getPackageManager()).mutate();
                icon.setBounds(0, 0, size, size);
                icon.draw(new Canvas(pixels));
            } catch (RuntimeException unavailable) {
                Drawable fallback = context.getPackageManager().getDefaultActivityIcon();
                fallback.setBounds(0, 0, size, size);
                fallback.draw(new Canvas(pixels));
            }
            pixels.prepareToDraw();
            main.post(() -> {
                if (pending.get(id) != waiting) return;
                pending.remove(id);
                cache.put(id, pixels);
                for (WeakReference<View> ref : waiting) {
                    View view = ref.get();
                    if (view != null && id.equals(view.getTag())) show(view, pixels);
                }
            });
        });
    }

    private void show(View view, Bitmap bitmap) {
        if (view instanceof ImageView) {
            ((ImageView) view).setImageBitmap(bitmap);
        } else {
            Drawable image = new BitmapDrawable(view.getResources(), bitmap);
            image.setBounds(0, 0, size, size);
            ((TextView) view).setCompoundDrawables(null, image, null, null);
        }
    }

    void invalidate(String packageName) {
        String prefix = packageName + "/";
        pending.keySet().removeIf(id -> id.startsWith(prefix));
        for (String id : cache.snapshot().keySet()) if (id.startsWith(prefix)) cache.remove(id);
    }

    void close() {
        pending.clear();
        loader.shutdownNow();
    }
}
