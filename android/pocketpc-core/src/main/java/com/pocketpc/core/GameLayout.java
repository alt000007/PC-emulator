package com.pocketpc.core;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/**
 * A set of on-screen game controls placed freely on the stream: joysticks that hold W A S D (or the arrow keys),
 * mouse-look areas and buttons for any key, mouse button, wheel direction or combo. Saved and shared as JSON (see
 * {@link #toJson()}); positions are fractions of the screen, so a layout fits any phone.
 * <p>
 * A layout with {@link #gamepad} set is the Xbox-style virtual gamepad instead (it needs the PC's gamepad driver).
 * <p>
 * A layout can have a separate version for a portrait (tall) screen, {@link #portrait}; without one, the portrait
 * controls are made from the landscape ones (see {@link #forScreen} and README, "Orientation button").
 */
public final class GameLayout {

    /** What a control is. */
    public enum Type {
        /** Holds direction keys (W A S D or the arrows), and optionally a sprint key near the edge. */
        JOYSTICK,
        /** Dragging moves the mouse (the game's camera). */
        LOOK,
        /** Presses one or more keys, mouse buttons or wheel notches. */
        BUTTON,
    }

    /** How a button presses its keys. */
    public enum Behavior {
        /** A short press when touched, however long the finger stays. */
        TAP,
        /** Held while the finger is down. */
        HOLD,
        /** One touch holds it, the next lets go. */
        TOGGLE,
        /** Pressed again and again while the finger is down (rapid fire). */
        REPEAT,
    }

    /** Which keys a joystick holds. */
    public enum Directions {
        WASD,
        ARROWS,
    }

    public static final int FORMAT_VERSION = 1;
    /** More controls than this don't fit a phone screen; a shared file with more is cut. */
    public static final int MAX_CONTROLS = 40;
    /** More keys than this on one button isn't a combo anyone can use. */
    public static final int MAX_KEYS_PER_BUTTON = 4;
    public static final float MIN_OPACITY = 0.1f;
    public static final float MIN_SIZE = 0.06f;
    public static final float MAX_SIZE = 0.8f;
    public static final int MIN_REPEAT = 2;
    public static final int MAX_REPEAT = 20;
    public static final float MIN_SENSITIVITY = 0.1f;
    public static final float MAX_SENSITIVITY = 6f;
    public static final int MAX_LABEL = 16;
    /** Without a portrait version, the landscape controls go into a box at the bottom this tall (of the screen), at most. */
    public static final float PORTRAIT_BOX_MAX = 0.5f;
    /** ... and are this much smaller than the same part of the phone's short side (the box is narrower). */
    public static final float PORTRAIT_SHRINK = 0.8f;

    public String id;
    public String name;
    /** The ready-made layout this one started from (for "Reset"), or null. */
    public String basedOn;
    /** How see-through the controls are: 1 = solid. Each control can override it. */
    public float opacity = 0.6f;
    /** The Xbox-style virtual gamepad instead of controls (needs the PC's gamepad driver). */
    public boolean gamepad;
    /** The controls on a landscape (wide) screen. */
    public final List<Control> controls = new ArrayList<>();
    /**
     * The controls on a portrait (tall) screen, or null when the person hasn't made a portrait version: then they are
     * made from {@link #controls}. Saved as "portrait" (versions before it ignore it).
     */
    public List<Control> portrait;

    /** One control. Fields that don't apply to its {@link #type} are ignored. */
    public static final class Control {
        public String id;
        public Type type = Type.BUTTON;
        /** Centre, as a fraction of the screen's width (0 = left edge) and height (0 = top). */
        public float x = 0.5f;
        public float y = 0.5f;
        /** Joysticks and buttons: diameter as a fraction of the screen's height. */
        public float size = 0.15f;
        /** Look areas: width and height as fractions of the screen's width and height. */
        public float width = 0.5f;
        public float height = 0.6f;
        /** Text or an emoji on the button face; empty shows the keys. */
        public String label = "";
        /** This control's own see-through level, or -1 for the layout's. */
        public float opacity = -1f;

        // Buttons
        public final List<GameKeys.Key> keys = new ArrayList<>();
        public Behavior behavior = Behavior.HOLD;
        /** Repeat: presses per second. */
        public int repeatPerSecond = 10;
        /** Also opens the phone's keyboard (a chat key). */
        public boolean phoneKeyboard;

        // Joysticks
        public Directions directions = Directions.WASD;
        /** The middle part (fraction of the radius) that presses nothing. */
        public float deadZone = 0.25f;
        /** Holds {@link #sprintKey} while the stick is pushed to the edge. */
        public boolean sprint;
        public GameKeys.Key sprintKey = GameKeys.byName("LShift");
        /** How far out (fraction of the radius) the sprint ring starts. */
        public float sprintAt = 0.9f;

        // Look areas
        /** Mouse movement per finger movement: 1 = normal. */
        public float sensitivity = 1f;
        public boolean invertY;
        /** Held while dragging (Roblox turns the camera with the right button held), or null. */
        public GameKeys.Key dragButton;
        /** A quick tap clicks the left button. */
        public boolean tapClick;

        /** The opacity this control is drawn with. */
        public float effectiveOpacity(GameLayout layout) {
            return opacity >= 0 ? opacity : layout.opacity;
        }

        /** What the button face shows: the label, or the keys. */
        public String face() {
            if (label != null && !label.isEmpty()) {
                return label;
            }
            return type == Type.BUTTON ? GameKeys.describe(keys) : "";
        }

        public Control copy() {
            try {
                return fromJson(toJson());
            } catch (JSONException e) {
                throw new IllegalStateException(e);
            }
        }

        JSONObject toJson() throws JSONException {
            JSONObject o = new JSONObject()
                    .put("id", id)
                    .put("type", type.name().toLowerCase(Locale.ROOT))
                    .put("x", round(x))
                    .put("y", round(y))
                    .put("label", label == null ? "" : label);
            if (opacity >= 0) {
                o.put("opacity", round(opacity));
            }
            switch (type) {
                case BUTTON: {
                    JSONArray k = new JSONArray();
                    for (GameKeys.Key key : keys) {
                        k.put(key.name);
                    }
                    o.put("size", round(size)).put("keys", k).put("behavior", behavior.name().toLowerCase(Locale.ROOT));
                    if (behavior == Behavior.REPEAT) {
                        o.put("repeat", repeatPerSecond);
                    }
                    if (phoneKeyboard) {
                        o.put("phoneKeyboard", true);
                    }
                    break;
                }
                case JOYSTICK:
                    o.put("size", round(size))
                            .put("directions", directions.name().toLowerCase(Locale.ROOT))
                            .put("deadZone", round(deadZone))
                            .put("sprint", sprint);
                    if (sprint) {
                        o.put("sprintKey", sprintKey != null ? sprintKey.name : "LShift").put("sprintAt", round(sprintAt));
                    }
                    break;
                case LOOK:
                    o.put("width", round(width)).put("height", round(height))
                            .put("sensitivity", round(sensitivity))
                            .put("invertY", invertY)
                            .put("tapClick", tapClick);
                    if (dragButton != null) {
                        o.put("dragButton", dragButton.name);
                    }
                    break;
                default:
                    break;
            }
            return o;
        }

        /** Reads a control, fixing out-of-range values; null when it can't be used (unknown type, no keys). */
        static Control fromJson(JSONObject o) {
            Control c = new Control();
            Type type = parseEnum(Type.class, o.optString("type"), null);
            if (type == null) {
                return null;
            }
            c.type = type;
            c.id = o.optString("id", "");
            c.x = clamp((float) o.optDouble("x", 0.5), 0f, 1f);
            c.y = clamp((float) o.optDouble("y", 0.5), 0f, 1f);
            c.label = limit(o.optString("label", ""));
            double opacity = o.optDouble("opacity", -1);
            c.opacity = opacity < 0 || Double.isNaN(opacity) ? -1f : clamp((float) opacity, MIN_OPACITY, 1f);
            c.size = clamp((float) o.optDouble("size", 0.15), MIN_SIZE, MAX_SIZE);
            switch (type) {
                case BUTTON: {
                    JSONArray k = o.optJSONArray("keys");
                    if (k != null) {
                        for (int i = 0; i < k.length() && c.keys.size() < MAX_KEYS_PER_BUTTON; i++) {
                            GameKeys.Key key = GameKeys.byName(k.optString(i, null));
                            if (key != null && !c.keys.contains(key)) {
                                c.keys.add(key);
                            }
                        }
                    }
                    c.behavior = parseEnum(Behavior.class, o.optString("behavior"), Behavior.HOLD);
                    c.repeatPerSecond = Math.max(MIN_REPEAT, Math.min(MAX_REPEAT, o.optInt("repeat", 10)));
                    c.phoneKeyboard = o.optBoolean("phoneKeyboard", false);
                    if (c.keys.isEmpty() && !c.phoneKeyboard) {
                        return null; // nothing to press (e.g. only keys this version doesn't know)
                    }
                    break;
                }
                case JOYSTICK: {
                    c.directions = parseEnum(Directions.class, o.optString("directions"), Directions.WASD);
                    c.deadZone = clamp((float) o.optDouble("deadZone", 0.25), 0.05f, 0.7f);
                    c.sprint = o.optBoolean("sprint", false);
                    GameKeys.Key sprintKey = GameKeys.byName(o.optString("sprintKey", "LShift"));
                    c.sprintKey = sprintKey != null && sprintKey.kind != GameKeys.Kind.WHEEL ? sprintKey : GameKeys.byName("LShift");
                    c.sprintAt = clamp((float) o.optDouble("sprintAt", 0.9), Math.min(0.95f, c.deadZone + 0.1f), 0.98f);
                    break;
                }
                case LOOK: {
                    c.width = clamp((float) o.optDouble("width", 0.5), 0.1f, 1f);
                    c.height = clamp((float) o.optDouble("height", 0.6), 0.1f, 1f);
                    c.sensitivity = clamp((float) o.optDouble("sensitivity", 1), MIN_SENSITIVITY, MAX_SENSITIVITY);
                    c.invertY = o.optBoolean("invertY", false);
                    c.tapClick = o.optBoolean("tapClick", false);
                    GameKeys.Key drag = GameKeys.byName(o.optString("dragButton", null));
                    c.dragButton = drag != null && drag.kind == GameKeys.Kind.MOUSE ? drag : null;
                    break;
                }
                default:
                    break;
            }
            return c;
        }
    }

    // ---- JSON ----

    public JSONObject toJson() throws JSONException {
        JSONArray list = new JSONArray();
        for (Control c : controls) {
            list.put(c.toJson());
        }
        JSONObject o = new JSONObject()
                .put("format", FORMAT_VERSION)
                .put("id", id)
                .put("name", name)
                .put("opacity", round(opacity))
                .put("gamepad", gamepad)
                .put("controls", list);
        if (basedOn != null) {
            o.put("basedOn", basedOn);
        }
        if (portrait != null) {
            JSONArray tall = new JSONArray();
            for (Control c : portrait) {
                tall.put(c.toJson());
            }
            o.put("portrait", tall);
        }
        return o;
    }

    /**
     * Reads a layout (saved or shared), fixing out-of-range values and dropping controls this version can't use.
     *
     * @throws JSONException when it isn't a layout at all
     */
    public static GameLayout fromJson(JSONObject o) throws JSONException {
        if (!o.has("controls") && !o.optBoolean("gamepad", false)) {
            throw new JSONException("not a game controls layout");
        }
        GameLayout layout = new GameLayout();
        layout.id = o.optString("id", "");
        layout.name = limitName(o.optString("name", ""));
        layout.basedOn = o.isNull("basedOn") ? null : o.optString("basedOn", null);
        layout.opacity = clamp((float) o.optDouble("opacity", 0.6), MIN_OPACITY, 1f);
        layout.gamepad = o.optBoolean("gamepad", false);
        readControls(o.optJSONArray("controls"), layout.controls);
        JSONArray tall = o.optJSONArray("portrait");
        if (tall != null) {
            layout.portrait = new ArrayList<>();
            readControls(tall, layout.portrait);
        }
        layout.fixIds();
        return layout;
    }

    private static void readControls(JSONArray list, List<Control> into) {
        if (list == null) {
            return;
        }
        for (int i = 0; i < list.length() && into.size() < MAX_CONTROLS; i++) {
            JSONObject item = list.optJSONObject(i);
            Control c = item == null ? null : Control.fromJson(item);
            if (c != null) {
                into.add(c);
            }
        }
    }

    public static GameLayout fromJson(String text) throws JSONException {
        return fromJson(new JSONObject(text));
    }

    public GameLayout copy() {
        try {
            return fromJson(toJson());
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    // ---- Portrait and landscape ----

    /** Whether the person made a portrait version of this layout. */
    public boolean hasPortrait() {
        return portrait != null;
    }

    /**
     * The layout to show on a screen of this shape: a copy whose {@link #controls} are the portrait version on a tall
     * screen (made from the landscape controls when there is none, see {@link #portraitFallback}), else the landscape
     * controls. The copy has no {@link #portrait} of its own; save edits to it with {@link #withEdited}.
     *
     * @param tall            whether the screen is taller than it is wide
     * @param heightOverWidth the screen's height divided by its width (about 2.2 for a phone held upright)
     */
    public GameLayout forScreen(boolean tall, float heightOverWidth) {
        GameLayout shown = copy();
        shown.portrait = null;
        if (!tall || gamepad) {
            return shown;
        }
        shown.controls.clear();
        if (portrait != null) {
            for (Control c : portrait) {
                shown.controls.add(c.copy());
            }
        } else {
            for (Control c : controls) {
                shown.controls.add(portraitFallback(c, heightOverWidth));
            }
        }
        return shown;
    }

    /**
     * This layout as saved, with the edits made to {@code shown} (a {@link #forScreen} copy): edited on a tall screen
     * they become the portrait version, else the landscape one; the other version is kept as it was. The name and
     * opacity come from {@code shown}.
     */
    public GameLayout withEdited(GameLayout shown, boolean tall) {
        GameLayout result = copy();
        result.name = shown.name;
        result.opacity = shown.opacity;
        List<Control> edited = new ArrayList<>();
        for (Control c : shown.controls) {
            edited.add(c.copy());
        }
        if (tall && !gamepad) {
            result.portrait = edited;
        } else {
            result.controls.clear();
            result.controls.addAll(edited);
        }
        result.fixIds();
        return result;
    }

    /** Forgets the portrait version (the portrait controls are made from the landscape ones again). */
    public void clearPortrait() {
        portrait = null;
    }

    /**
     * A landscape control placed for a portrait screen when the layout has no portrait version: the landscape layout
     * is fitted into a box at the bottom of the screen (as wide as the screen, as tall as the phone is wide, at most
     * half the screen), so the top part, where the picture is, stays free. Buttons and sticks keep about their size on
     * the phone ({@link #PORTRAIT_SHRINK} smaller, as the box is narrower than a landscape screen) and stay inside it.
     */
    public static Control portraitFallback(Control landscape, float heightOverWidth) {
        float aspect = Float.isNaN(heightOverWidth) ? 1f : Math.max(1f, heightOverWidth);
        float box = Math.min(PORTRAIT_BOX_MAX, 1f / aspect);
        float top = 1f - box;
        Control c = landscape.copy();
        float halfWidth;
        float halfHeight;
        if (c.type == Type.LOOK) {
            c.height = clamp(landscape.height * box, 0.05f, box);
            halfWidth = c.width / 2;
            halfHeight = c.height / 2;
        } else {
            // A size is a fraction of the screen's height: the same part of the short side is size / aspect of it.
            float maxSize = Math.min(MAX_SIZE, box);
            c.size = clamp(landscape.size * PORTRAIT_SHRINK / aspect, Math.min(MIN_SIZE, maxSize), maxSize);
            halfWidth = c.size * aspect / 2;
            halfHeight = c.size / 2;
        }
        c.x = within(landscape.x, halfWidth, 1f - halfWidth);
        c.y = within(top + landscape.y * box, top + halfHeight, 1f - halfHeight);
        return c;
    }

    /** {@code v} kept between {@code min} and {@code max} (centred when the range is empty). */
    private static float within(float v, float min, float max) {
        if (min > max) {
            return (min + max) / 2;
        }
        return clamp(v, min, max);
    }

    /** The control with this id, or null. */
    public Control control(String controlId) {
        for (Control c : controls) {
            if (c.id.equals(controlId)) {
                return c;
            }
        }
        return null;
    }

    /** Adds a control with a fresh id (if it fits). */
    public boolean add(Control c) {
        if (controls.size() >= MAX_CONTROLS) {
            return false;
        }
        c.id = "";
        controls.add(c);
        fixIds();
        return true;
    }

    /** Gives every control a unique, non-empty id (in each version). */
    void fixIds() {
        fixIds(controls);
        if (portrait != null) {
            fixIds(portrait);
        }
    }

    private static void fixIds(List<Control> list) {
        java.util.Set<String> seen = new java.util.HashSet<>();
        int next = 1;
        for (Control c : list) {
            if (c.id == null || c.id.isEmpty() || !seen.add(c.id)) {
                while (seen.contains("c" + next)) {
                    next++;
                }
                c.id = "c" + next;
                seen.add(c.id);
            }
        }
    }

    // ---- Helpers ----

    static float clamp(float v, float min, float max) {
        if (Float.isNaN(v)) {
            return min;
        }
        return Math.max(min, Math.min(max, v));
    }

    private static double round(float v) {
        return Math.round(v * 1000.0) / 1000.0;
    }

    private static String limit(String label) {
        String s = label == null ? "" : label.trim();
        return s.length() > MAX_LABEL ? s.substring(0, MAX_LABEL) : s;
    }

    private static String limitName(String name) {
        String s = name == null ? "" : name.trim();
        return s.length() > 40 ? s.substring(0, 40) : s;
    }

    private static <E extends Enum<E>> E parseEnum(Class<E> type, String value, E fallback) {
        if (value == null) {
            return fallback;
        }
        try {
            return Enum.valueOf(type, value.trim().toUpperCase(Locale.ROOT));
        } catch (IllegalArgumentException e) {
            return fallback;
        }
    }
}
