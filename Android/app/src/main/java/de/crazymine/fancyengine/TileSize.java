package de.crazymine.fancyengine;

/** Size rules for items on the home screen. */
final class TileSize {
    private TileSize() { }

    /** Largest factor at which content of the natural size still fits into the box. */
    static float fit(float naturalW, float naturalH, float boxW, float boxH) {
        if (naturalW <= 0 || naturalH <= 0 || boxW <= 0 || boxH <= 0) return 1;
        return Math.min(boxW / naturalW, boxH / naturalH);
    }

    /** The upper bound wins, so an item never becomes wider than the screen. */
    static float clamp(float value, float min, float max) {
        return Math.min(Math.max(value, min), Math.max(1, max));
    }

    /** Launcher cells for a size in dp, following Android's 70n - 30 rule. */
    static int cells(int dp) { return Math.max(1, (dp + 30 + 69) / 70); }
}
