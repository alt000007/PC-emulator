package com.pocketpc.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * Everything a game control can press on the PC: keyboard keys (as Windows virtual-key codes, what the stream sends),
 * mouse buttons and the mouse wheel. Each has a stable name used in saved and shared layouts ("Space", "E",
 * "LCtrl", "MouseLeft", "WheelUp"...), so a layout file stays readable and survives app updates.
 */
public final class GameKeys {

    /** What kind of input a {@link Key} is. */
    public enum Kind {
        /** A keyboard key, held while the control is. */
        KEY,
        /** A mouse button, held while the control is. */
        MOUSE,
        /** One notch of the mouse wheel per press (it can't be held). */
        WHEEL,
    }

    /** Groups for the key picker. */
    public enum Group {
        COMMON,
        LETTERS,
        NUMBERS,
        MODIFIERS,
        ARROWS,
        FUNCTION,
        MOUSE,
        OTHER,
    }

    /** One key, mouse button or wheel direction. */
    public static final class Key {
        public final String name;
        public final Kind kind;
        /** Windows virtual-key code for keys; Moonlight's button number for mouse buttons; +1 / -1 for the wheel. */
        public final int code;
        /** Short text for a button face and the picker. */
        public final String label;
        public final Group group;

        Key(String name, Kind kind, int code, String label, Group group) {
            this.name = name;
            this.kind = kind;
            this.code = code;
            this.label = label;
            this.group = group;
        }

        @Override
        public String toString() {
            return name;
        }
    }

    // Windows virtual-key codes used by the engine and the presets.
    public static final int VK_BACK = 0x08;
    public static final int VK_TAB = 0x09;
    public static final int VK_RETURN = 0x0D;
    public static final int VK_ESCAPE = 0x1B;
    public static final int VK_SPACE = 0x20;
    public static final int VK_LEFT = 0x25;
    public static final int VK_UP = 0x26;
    public static final int VK_RIGHT = 0x27;
    public static final int VK_DOWN = 0x28;
    public static final int VK_LWIN = 0x5B;
    public static final int VK_LSHIFT = 0xA0;
    public static final int VK_RSHIFT = 0xA1;
    public static final int VK_LCONTROL = 0xA2;
    public static final int VK_RCONTROL = 0xA3;
    public static final int VK_LMENU = 0xA4;
    public static final int VK_RMENU = 0xA5;

    // Moonlight's mouse buttons (MouseButtonPacket).
    public static final int MOUSE_LEFT = 1;
    public static final int MOUSE_MIDDLE = 2;
    public static final int MOUSE_RIGHT = 3;
    public static final int MOUSE_X1 = 4;
    public static final int MOUSE_X2 = 5;

    // The modifier bits Moonlight sends with every key.
    public static final int MOD_SHIFT = 0x01;
    public static final int MOD_CTRL = 0x02;
    public static final int MOD_ALT = 0x04;
    public static final int MOD_META = 0x08;

    private static final Map<String, Key> BY_NAME = new LinkedHashMap<>();

    static {
        add("Space", Kind.KEY, VK_SPACE, "Space", Group.COMMON);
        add("Esc", Kind.KEY, VK_ESCAPE, "Esc", Group.COMMON);
        add("Tab", Kind.KEY, VK_TAB, "Tab", Group.COMMON);
        add("Enter", Kind.KEY, VK_RETURN, "Enter", Group.COMMON);
        add("Backspace", Kind.KEY, VK_BACK, "⌫", Group.COMMON);
        add("LShift", Kind.KEY, VK_LSHIFT, "Shift", Group.MODIFIERS);
        add("LCtrl", Kind.KEY, VK_LCONTROL, "Ctrl", Group.MODIFIERS);
        add("LAlt", Kind.KEY, VK_LMENU, "Alt", Group.MODIFIERS);
        add("RShift", Kind.KEY, VK_RSHIFT, "R Shift", Group.MODIFIERS);
        add("RCtrl", Kind.KEY, VK_RCONTROL, "R Ctrl", Group.MODIFIERS);
        add("RAlt", Kind.KEY, VK_RMENU, "R Alt", Group.MODIFIERS);
        add("Win", Kind.KEY, VK_LWIN, "Win", Group.MODIFIERS);
        for (char c = 'A'; c <= 'Z'; c++) {
            add(String.valueOf(c), Kind.KEY, c, String.valueOf(c), Group.LETTERS);
        }
        for (char c = '0'; c <= '9'; c++) {
            add(String.valueOf(c), Kind.KEY, c, String.valueOf(c), Group.NUMBERS);
        }
        add("Up", Kind.KEY, VK_UP, "↑", Group.ARROWS);
        add("Down", Kind.KEY, VK_DOWN, "↓", Group.ARROWS);
        add("Left", Kind.KEY, VK_LEFT, "←", Group.ARROWS);
        add("Right", Kind.KEY, VK_RIGHT, "→", Group.ARROWS);
        for (int i = 1; i <= 12; i++) {
            add("F" + i, Kind.KEY, 0x6F + i, "F" + i, Group.FUNCTION);
        }
        add("MouseLeft", Kind.MOUSE, MOUSE_LEFT, "Left click", Group.MOUSE);
        add("MouseRight", Kind.MOUSE, MOUSE_RIGHT, "Right click", Group.MOUSE);
        add("MouseMiddle", Kind.MOUSE, MOUSE_MIDDLE, "Middle click", Group.MOUSE);
        add("MouseBack", Kind.MOUSE, MOUSE_X1, "Mouse back", Group.MOUSE);
        add("MouseForward", Kind.MOUSE, MOUSE_X2, "Mouse forward", Group.MOUSE);
        add("WheelUp", Kind.WHEEL, 1, "Scroll up", Group.MOUSE);
        add("WheelDown", Kind.WHEEL, -1, "Scroll down", Group.MOUSE);
        // US keyboard positions, like every key the stream sends.
        add("/", Kind.KEY, 0xBF, "/", Group.OTHER);
        add("`", Kind.KEY, 0xC0, "`", Group.OTHER);
        add("-", Kind.KEY, 0xBD, "-", Group.OTHER);
        add("=", Kind.KEY, 0xBB, "=", Group.OTHER);
        add("[", Kind.KEY, 0xDB, "[", Group.OTHER);
        add("]", Kind.KEY, 0xDD, "]", Group.OTHER);
        add(";", Kind.KEY, 0xBA, ";", Group.OTHER);
        add("'", Kind.KEY, 0xDE, "'", Group.OTHER);
        add(",", Kind.KEY, 0xBC, ",", Group.OTHER);
        add(".", Kind.KEY, 0xBE, ".", Group.OTHER);
        add("\\", Kind.KEY, 0xDC, "\\", Group.OTHER);
        add("Insert", Kind.KEY, 0x2D, "Ins", Group.OTHER);
        add("Delete", Kind.KEY, 0x2E, "Del", Group.OTHER);
        add("Home", Kind.KEY, 0x24, "Home", Group.OTHER);
        add("End", Kind.KEY, 0x23, "End", Group.OTHER);
        add("PageUp", Kind.KEY, 0x21, "PgUp", Group.OTHER);
        add("PageDown", Kind.KEY, 0x22, "PgDn", Group.OTHER);
        add("CapsLock", Kind.KEY, 0x14, "Caps", Group.OTHER);
    }

    private GameKeys() {
    }

    private static void add(String name, Kind kind, int code, String label, Group group) {
        BY_NAME.put(name.toLowerCase(Locale.ROOT), new Key(name, kind, code, label, group));
    }

    /** The key with this name (any letter case), or null when there is none. */
    public static Key byName(String name) {
        return name == null ? null : BY_NAME.get(name.trim().toLowerCase(Locale.ROOT));
    }

    /** Every key, mouse button and wheel direction, in picker order. */
    public static List<Key> all() {
        return Collections.unmodifiableList(new ArrayList<>(BY_NAME.values()));
    }

    /** The keys of one picker group. */
    public static List<Key> group(Group group) {
        List<Key> keys = new ArrayList<>();
        for (Key k : BY_NAME.values()) {
            if (k.group == group) {
                keys.add(k);
            }
        }
        return keys;
    }

    /** Whether this key is Shift, Ctrl, Alt or Win (pressed first and let go last in a combo). */
    public static boolean isModifier(int vk) {
        return modifierBit(vk) != 0;
    }

    /** Moonlight's modifier bit for a key, 0 for keys that aren't modifiers. */
    public static int modifierBit(int vk) {
        switch (vk) {
            case VK_LSHIFT:
            case VK_RSHIFT:
                return MOD_SHIFT;
            case VK_LCONTROL:
            case VK_RCONTROL:
                return MOD_CTRL;
            case VK_LMENU:
            case VK_RMENU:
                return MOD_ALT;
            case VK_LWIN:
                return MOD_META;
            default:
                return 0;
        }
    }

    /** "Ctrl + C", "Left click", "Space": how a binding reads on a button face or in the editor. */
    public static String describe(List<Key> keys) {
        StringBuilder text = new StringBuilder();
        for (Key k : keys) {
            if (text.length() > 0) {
                text.append(" + ");
            }
            text.append(k.label);
        }
        return text.toString();
    }
}
