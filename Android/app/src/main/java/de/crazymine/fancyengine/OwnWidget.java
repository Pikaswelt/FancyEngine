package de.crazymine.fancyengine;

import java.time.LocalDate;
import java.time.LocalDateTime;
import java.time.format.DateTimeFormatter;
import java.time.format.DateTimeParseException;
import java.time.temporal.ChronoUnit;
import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import org.json.JSONException;
import org.json.JSONObject;

/** A widget designed by the user: text with live values on a coloured card or picture. */
final class OwnWidget {
    static final String[] VALUES = {"{zeit}", "{datum}", "{tag}", "{akku}", "{profil}", "{tage:24.12.2027}"};
    private static final Pattern DAYS = Pattern.compile("\\{tage:(\\d{1,2}\\.\\d{1,2}\\.\\d{4})\\}");
    private static final DateTimeFormatter INPUT = DateTimeFormatter.ofPattern("d.M.yyyy", Locale.GERMANY);

    String text = "{zeit}\n{tag}, {datum}";
    /** Text size in sp, card opacity in percent, corner radius in dp. */
    int size = 16, opacity = 86, radius = 22;
    /** 0 left, 1 centre, 2 right. */
    int align = 1;
    int color = 0xffffffff, card = 0xff161826;
    boolean headline = true, bold;
    boolean picture;
    /** Empty, an item ID starting with "app:", or a web address. */
    String tap = "";

    static OwnWidget read(String saved) {
        OwnWidget w = new OwnWidget();
        if (saved == null) return w;
        try {
            JSONObject o = new JSONObject(saved);
            w.text = o.optString("text", w.text);
            w.size = limit(o.optInt("size", w.size), 8, 60);
            w.opacity = limit(o.optInt("opacity", w.opacity), 0, 100);
            w.radius = limit(o.optInt("radius", w.radius), 0, 60);
            w.align = limit(o.optInt("align", w.align), 0, 2);
            w.color = o.optInt("color", w.color);
            w.card = o.optInt("card", w.card);
            w.headline = o.optBoolean("headline", w.headline);
            w.bold = o.optBoolean("bold", w.bold);
            w.picture = o.optBoolean("picture", w.picture);
            w.tap = o.optString("tap", w.tap);
        } catch (JSONException damaged) { return w; }
        return w;
    }

    String save() {
        try {
            return new JSONObject().put("text", text).put("size", size).put("opacity", opacity).put("radius", radius)
                    .put("align", align).put("color", color).put("card", card).put("headline", headline)
                    .put("bold", bold).put("picture", picture).put("tap", tap).toString();
        } catch (JSONException impossible) { throw new IllegalStateException(impossible); }
    }

    private static int limit(int value, int min, int max) { return Math.max(min, Math.min(max, value)); }

    static String fill(String text, LocalDateTime now, int battery, String profile) {
        String result = text
                .replace("{zeit}", now.format(DateTimeFormatter.ofPattern("HH:mm", Locale.GERMANY)))
                .replace("{datum}", now.format(DateTimeFormatter.ofPattern("d. MMMM yyyy", Locale.GERMANY)))
                .replace("{tag}", now.format(DateTimeFormatter.ofPattern("EEEE", Locale.GERMANY)))
                .replace("{akku}", battery >= 0 && battery <= 100 ? battery + " %" : "–")
                .replace("{profil}", profile);
        Matcher days = DAYS.matcher(result);
        StringBuffer out = new StringBuffer();
        while (days.find()) {
            String value;
            try {
                value = Long.toString(Math.abs(ChronoUnit.DAYS.between(now.toLocalDate(), LocalDate.parse(days.group(1), INPUT))));
            } catch (DateTimeParseException invalid) { value = days.group(); }
            days.appendReplacement(out, Matcher.quoteReplacement(value));
        }
        return days.appendTail(out).toString();
    }

    /** Short name for lists, taken from the first line. */
    static String name(String text) {
        for (String line : text.split("\n")) {
            String clean = line.replaceAll("\\{tage:[^}]*\\}", "Countdown").replace("{zeit}", "Uhrzeit")
                    .replace("{datum}", "Datum").replace("{tag}", "Wochentag").replace("{akku}", "Akku")
                    .replace("{profil}", "Profil").trim();
            if (!clean.isEmpty()) return clean.length() > 28 ? clean.substring(0, 27) + "…" : clean;
        }
        return "Eigenes Widget";
    }
}
