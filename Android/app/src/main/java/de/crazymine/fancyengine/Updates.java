package de.crazymine.fancyengine;

import android.content.Context;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import org.json.JSONArray;
import org.json.JSONObject;
import java.io.*;
import java.net.*;
import java.security.MessageDigest;
import java.util.Arrays;

final class Updates {
    private static final String REPO = "Pikaswelt/FancyEngine";
    private static final int MAX_APK = 96 * 1024 * 1024;

    static File file(Context context) { return new File(context.getCacheDir(), "update.apk"); }

    private static void get(String url, OutputStream output, int limit) throws IOException {
        HttpURLConnection conn = (HttpURLConnection) new URL(url).openConnection();
        conn.setConnectTimeout(10000);
        conn.setReadTimeout(20000);
        conn.setRequestProperty("User-Agent", "FancyEngine-Android");
        try {
            if (conn.getResponseCode() != 200 || !"https".equals(conn.getURL().getProtocol())) {
                throw new IOException("Download fehlgeschlagen");
            }
            try (InputStream input = conn.getInputStream()) {
                byte[] buffer = new byte[16384];
                for (int n; (n = input.read(buffer)) != -1;) {
                    if (Thread.currentThread().isInterrupted() || (limit -= n) < 0) throw new IOException();
                    output.write(buffer, 0, n);
                }
            }
        } finally {
            conn.disconnect();
        }
    }

    @SuppressWarnings("deprecation")
    private static boolean verified(Context context, File apk, PackageInfo installed, String version) {
        PackageInfo candidate = context.getPackageManager().getPackageArchiveInfo(
                apk.getAbsolutePath(), PackageManager.GET_SIGNATURES);
        return candidate != null && installed.packageName.equals(candidate.packageName)
                && candidate.versionCode > installed.versionCode && version.equals(candidate.versionName)
                && installed.signatures != null && installed.signatures.length > 0
                && Arrays.equals(installed.signatures, candidate.signatures);
    }

    // Only one caller can write the staging file, even across activity recreation.
    @SuppressWarnings("deprecation")
    static synchronized String check(Context context) throws Exception {
        PackageInfo installed = context.getPackageManager().getPackageInfo(
                context.getPackageName(), PackageManager.GET_SIGNATURES);
        ByteArrayOutputStream response = new ByteArrayOutputStream();
        get("https://api.github.com/repos/" + REPO + "/releases?per_page=100", response, 6 * 1024 * 1024);
        JSONArray releases = new JSONArray(response.toString("UTF-8"));
        String latest = installed.versionName;
        JSONObject asset = null;
        for (int i = 0; i < releases.length(); i++) {
            JSONObject release = releases.getJSONObject(i);
            if (release.optBoolean("draft") || release.optBoolean("prerelease")) continue;
            String version = ReleaseVersion.fromTag(release.optString("tag_name"));
            if (version == null || !ReleaseVersion.newer(version, latest)) continue;
            JSONArray assets = release.getJSONArray("assets");
            for (int j = 0; j < assets.length(); j++) {
                JSONObject item = assets.getJSONObject(j);
                if (("FancyEngine-Android-" + version + ".apk").equals(item.optString("name"))) {
                    asset = item;
                    latest = version;
                }
            }
        }
        File ready = file(context);
        if (asset == null) {
            if (ready.exists()) ready.delete();
            return null;
        }
        if (ready.isFile() && verified(context, ready, installed, latest)) return latest;
        File temp = new File(context.getCacheDir(), "downloading.apk");
        try {
            MessageDigest hash = MessageDigest.getInstance("SHA-256");
            try (OutputStream out = new java.security.DigestOutputStream(new FileOutputStream(temp), hash)) {
                get("https://github.com/" + REPO + "/releases/download/android-v" + latest
                        + "/" + asset.getString("name"), out, MAX_APK);
            }
            StringBuilder digest = new StringBuilder("sha256:");
            for (byte b : hash.digest()) digest.append(String.format(java.util.Locale.ROOT, "%02x", b & 255));
            if (!digest.toString().equals(asset.getString("digest"))
                    || !verified(context, temp, installed, latest)) throw new SecurityException();
            if (!temp.renameTo(ready)) throw new IOException();
            return latest;
        } finally {
            if (temp.exists()) temp.delete();
        }
    }
}
