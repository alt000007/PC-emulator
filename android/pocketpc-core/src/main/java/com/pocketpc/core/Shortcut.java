package com.pocketpc.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** A button that sends a shortcut, or a short sequence of them (Ctrl+K, then Ctrl+C). */
public final class Shortcut {
    public static final int MAX_STEPS = 8;
    public static final int MAX_NAME = 30;

    /** Stable: "copy", "browser.new-tab", or "my.…" for the person's own. */
    public final String id;
    public final String name;
    /** Keys and shortcuts by the PC's names, in order. */
    public final List<String> steps;
    /** Ask before sending (Alt+F4). */
    public final boolean confirm;

    public Shortcut(String id, String name, List<String> steps, boolean confirm) {
        this.id = id;
        this.name = name;
        this.steps = Collections.unmodifiableList(new ArrayList<>(steps));
        this.confirm = confirm;
    }

    static Shortcut of(String id, String name, String... steps) {
        return new Shortcut(id, name, java.util.Arrays.asList(steps), false);
    }

    /** What it sends, for people: "Ctrl+Shift+T", "Ctrl+K, Ctrl+C". */
    public String keys() {
        return keys(StickyModifiers.Active.NONE);
    }

    /** The same with the panel's active modifiers, which go with the first step. */
    public String keys(StickyModifiers.Active with) {
        StringBuilder text = new StringBuilder();
        for (String step : steps) {
            boolean first = text.length() == 0;
            text.append(first ? "" : ", ").append(PcKeys.labelWith(step, first ? with : StickyModifiers.Active.NONE));
        }
        return text.toString();
    }

    /** Null when it can be saved, else what's wrong: {@code name}, {@code empty}, {@code too_long}, {@code keys}, {@code ctrl_alt_del}. */
    public static String problem(String name, List<String> steps) {
        if (name == null || name.trim().isEmpty() || name.trim().length() > MAX_NAME) {
            return "name";
        }
        if (steps == null || steps.isEmpty()) {
            return "empty";
        }
        if (steps.size() > MAX_STEPS) {
            return "too_long";
        }
        for (String step : steps) {
            PcKeys.Combo combo = PcKeys.parse(step);
            if (combo == null) {
                return "keys";
            }
            if (combo.isCtrlAltDel()) {
                return "ctrl_alt_del";
            }
        }
        return null;
    }

    JSONObject toJson() throws JSONException {
        return new JSONObject().put("id", id).put("name", name).put("steps", new JSONArray(steps)).put("confirm", confirm);
    }

    /** Null when the saved shortcut isn't usable. */
    static Shortcut fromJson(JSONObject json) {
        JSONArray array = json == null ? null : json.optJSONArray("steps");
        String id = json == null ? "" : json.optString("id");
        if (array == null || id.isEmpty()) {
            return null;
        }
        List<String> steps = new ArrayList<>();
        for (int i = 0; i < array.length(); i++) {
            PcKeys.Combo combo = PcKeys.parse(array.optString(i));
            steps.add(combo != null ? combo.name : "");
        }
        String name = json.optString("name").trim();
        return problem(name, steps) == null ? new Shortcut(id, name, steps, json.optBoolean("confirm")) : null;
    }
}
