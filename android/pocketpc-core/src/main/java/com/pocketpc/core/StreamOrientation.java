package com.pocketpc.core;

import org.json.JSONException;
import org.json.JSONObject;

import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;

/**
 * The Orientation button on the stream (see README, "Orientation button"): <b>Auto</b> (the app turns the phone to fit
 * the picture, as before), <b>Landscape</b> or <b>Portrait</b> (locked: the phone's rotation sensor and the app's own
 * turning are ignored). Each tap moves to the next one.
 * <p>
 * The choice is remembered per game or app (the program in front on the PC, or the app the stream was started with)
 * and once for the PC's desktop, for every PC. A program with nothing remembered keeps whatever is in use; a stream
 * that starts with nothing remembered starts on Auto. Keeps the {@link #MAX_APPS} most recently used.
 */
public final class StreamOrientation {

    /** How the stream screen is turned. */
    public enum Mode {
        /** The app turns the phone to fit the picture (landscape on a phone). */
        AUTO,
        /** Always landscape, whatever the phone's sensor says. */
        LANDSCAPE,
        /** Always portrait (upright), whatever the phone's sensor says. */
        PORTRAIT;

        /** What a tap on the button switches to: Auto, Landscape, Portrait, Auto again. */
        public Mode next() {
            switch (this) {
                case AUTO:
                    return LANDSCAPE;
                case LANDSCAPE:
                    return PORTRAIT;
                default:
                    return AUTO;
            }
        }

        /** Whether the phone's sensor and the app's own turning are ignored. */
        public boolean isLocked() {
            return this != AUTO;
        }

        /**
         * What the stream screen asks Android for: in Auto, what the app picks to fit the picture (the
         * {@code appChoice}, which may follow the sensor); locked, a fixed orientation whatever the sensor or the app
         * says (no 180° turn either).
         */
        public int request(int appChoice) {
            switch (this) {
                case LANDSCAPE:
                    return ANDROID_LANDSCAPE;
                case PORTRAIT:
                    return ANDROID_PORTRAIT;
                default:
                    return appChoice;
            }
        }

        public String value() {
            return name().toLowerCase(Locale.ROOT);
        }

        /** A stored value; anything unknown is null. */
        public static Mode parse(String value) {
            if (value == null) {
                return null;
            }
            for (Mode m : values()) {
                if (m.value().equals(value.trim().toLowerCase(Locale.ROOT))) {
                    return m;
                }
            }
            return null;
        }
    }

    /** Android's ActivityInfo.SCREEN_ORIENTATION_LANDSCAPE: landscape, not turned by the sensor. */
    public static final int ANDROID_LANDSCAPE = 0;
    /** Android's ActivityInfo.SCREEN_ORIENTATION_PORTRAIT: upright, not turned by the sensor. */
    public static final int ANDROID_PORTRAIT = 1;

    public static final int MAX_APPS = 200;
    /** The memory for the PC's desktop (the same on every PC). */
    public static final String DESKTOP_KEY = "desktop";
    /** The program that is the desktop (and its folders) on Windows, as the PC reports it. */
    private static final String DESKTOP_PROCESS = "explorer";
    /** The stream app that shows the whole desktop (Sunshine's default app). */
    private static final String DESKTOP_APP = "desktop";

    /** Most recently used last; the desktop's choice is never dropped. */
    private final LinkedHashMap<String, Mode> byApp = new LinkedHashMap<>(16, 0.75f, true);

    /**
     * Which memory applies right now: the desktop's while the PC says Explorer (the desktop, a folder) is in front, or,
     * before the PC says anything, when the stream's app is the Desktop; else the program in front, or the stream's app.
     *
     * @param foregroundProcess the program in front as the PC reports it ("robloxplayerbeta"), or null before it says
     */
    public static String key(String pcUuid, String foregroundProcess, int appId, String appName) {
        String process = foregroundProcess == null ? "" : foregroundProcess.trim().toLowerCase(Locale.ROOT);
        if (!process.isEmpty()) {
            return DESKTOP_PROCESS.equals(process) ? DESKTOP_KEY : ControlsMemory.foregroundKey(pcUuid, process);
        }
        if (isDesktopApp(appName)) {
            return DESKTOP_KEY;
        }
        return ControlsMemory.streamAppKey(pcUuid, appId, appName);
    }

    /** Whether a stream app is the whole desktop. */
    public static boolean isDesktopApp(String appName) {
        return appName != null && DESKTOP_APP.equals(appName.trim().toLowerCase(Locale.ROOT));
    }

    /** What was chosen for this game or app, or null when nothing was. */
    public Mode remembered(String key) {
        return key == null ? null : byApp.get(key);
    }

    /** The mode a stream starts with for this key: what was chosen, else Auto. */
    public Mode startMode(String key) {
        Mode m = remembered(key);
        return m != null ? m : Mode.AUTO;
    }

    /** The person chose this mode while this game or app was in front. */
    public void remember(String key, Mode mode) {
        if (key != null && mode != null) {
            byApp.put(key, mode);
            trim();
        }
    }

    /** Keeps the {@link #MAX_APPS} most recently used games and apps (and the desktop). */
    private void trim() {
        int limit = MAX_APPS + (byApp.containsKey(DESKTOP_KEY) ? 1 : 0);
        Iterator<String> oldest = byApp.keySet().iterator();
        while (byApp.size() > limit && oldest.hasNext()) {
            if (!DESKTOP_KEY.equals(oldest.next())) {
                oldest.remove();
            }
        }
    }

    public int size() {
        return byApp.size();
    }

    public String toJson() {
        JSONObject o = new JSONObject();
        try {
            for (Map.Entry<String, Mode> e : byApp.entrySet()) {
                o.put(e.getKey(), e.getValue().value());
            }
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
        return o.toString();
    }

    /** Reads what {@link #toJson()} wrote; anything unreadable is an empty memory. */
    public static StreamOrientation fromJson(String text) {
        StreamOrientation memory = new StreamOrientation();
        if (text == null || text.isEmpty()) {
            return memory;
        }
        try {
            JSONObject o = new JSONObject(text);
            Iterator<String> keys = o.keys();
            while (keys.hasNext()) {
                String key = keys.next();
                Mode mode = Mode.parse(o.optString(key, null));
                if (mode != null) {
                    memory.byApp.put(key, mode);
                }
            }
            memory.trim();
        } catch (JSONException e) {
            return new StreamOrientation();
        }
        return memory;
    }
}
