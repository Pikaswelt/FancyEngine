package de.crazymine.fancyengine;

import java.util.regex.Matcher;
import java.util.regex.Pattern;

final class ReleaseVersion {
    private static final Pattern TAG = Pattern.compile("android-v([0-9]{1,8}\\.[0-9]{1,8}\\.[0-9]{1,8})");

    static String fromTag(String tag) {
        Matcher match = TAG.matcher(tag);
        return match.matches() ? match.group(1) : null;
    }

    static boolean newer(String candidate, String current) {
        String[] a = candidate.split("\\.");
        String[] b = current.split("\\.");
        for (int i = 0; i < 3; i++) {
            int diff = Integer.compare(Integer.parseInt(a[i]), Integer.parseInt(b[i]));
            if (diff != 0) return diff > 0;
        }
        return false;
    }
}
