package com.pocketpc.core;

import org.json.JSONException;
import org.json.JSONObject;

import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;

/**
 * Remembers, per game or app, whether the on-screen game controls were on and which layout they used, so they come
 * back by themselves when you return to that game. A game is the program in front on the PC (as the PC reports it
 * while you stream) or, before the PC says, the app the stream was started with (Desktop, Steam...).
 * Keeps the {@link #MAX_APPS} most recently used.
 */
public final class ControlsMemory {
    public static final int MAX_APPS = 200;

    /** What was chosen for one game. */
    public static final class Choice {
        public final boolean on;
        /** The layout, or null for the default. */
        public final String layoutId;

        public Choice(boolean on, String layoutId) {
            this.on = on;
            this.layoutId = layoutId;
        }
    }

    private final LinkedHashMap<String, Choice> byApp = new LinkedHashMap<String, Choice>(16, 0.75f, true) {
        private static final long serialVersionUID = 1L;

        @Override
        protected boolean removeEldestEntry(Map.Entry<String, Choice> eldest) {
            return size() > MAX_APPS;
        }
    };

    /** The key for the app a stream was started with on this PC. */
    public static String streamAppKey(String pcUuid, int appId, String appName) {
        return "app:" + (pcUuid == null ? "" : pcUuid) + ":" + (appId > 0 ? String.valueOf(appId) : "name=" + safe(appName));
    }

    /** The key for the program in front on this PC (its process name, like "robloxplayerbeta"). */
    public static String foregroundKey(String pcUuid, String process) {
        return "fg:" + (pcUuid == null ? "" : pcUuid) + ":" + safe(process);
    }

    private static String safe(String s) {
        return s == null ? "" : s.trim().toLowerCase(Locale.ROOT);
    }

    /** What was chosen for this game, or null if nothing was. */
    public Choice get(String key) {
        return key == null ? null : byApp.get(key);
    }

    public void remember(String key, boolean on, String layoutId) {
        if (key != null) {
            byApp.put(key, new Choice(on, layoutId));
        }
    }

    /** A layout was deleted: games that used it go back to the default layout (and stay on or off). */
    public void forgetLayout(String layoutId) {
        for (Map.Entry<String, Choice> e : byApp.entrySet()) {
            if (layoutId != null && layoutId.equals(e.getValue().layoutId)) {
                e.setValue(new Choice(e.getValue().on, null));
            }
        }
    }

    /** Forgets every game whose controls were switched on (after a stream with them didn't end normally). */
    public void turnAllOff() {
        for (Map.Entry<String, Choice> e : byApp.entrySet()) {
            if (e.getValue().on) {
                e.setValue(new Choice(false, e.getValue().layoutId));
            }
        }
    }

    public int size() {
        return byApp.size();
    }

    public String toJson() {
        JSONObject o = new JSONObject();
        try {
            for (Map.Entry<String, Choice> e : byApp.entrySet()) {
                JSONObject c = new JSONObject().put("on", e.getValue().on);
                if (e.getValue().layoutId != null) {
                    c.put("layout", e.getValue().layoutId);
                }
                o.put(e.getKey(), c);
            }
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
        return o.toString();
    }

    /** Reads what {@link #toJson()} wrote; anything unreadable is an empty memory. */
    public static ControlsMemory fromJson(String text) {
        ControlsMemory memory = new ControlsMemory();
        if (text == null || text.isEmpty()) {
            return memory;
        }
        try {
            JSONObject o = new JSONObject(text);
            Iterator<String> keys = o.keys();
            while (keys.hasNext()) {
                String key = keys.next();
                JSONObject c = o.optJSONObject(key);
                if (c != null) {
                    memory.byApp.put(key, new Choice(c.optBoolean("on", false), c.isNull("layout") ? null : c.optString("layout", null)));
                }
            }
        } catch (JSONException e) {
            return new ControlsMemory();
        }
        return memory;
    }
}
