package com.pocketpc.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * Keys and shortcuts by the PC's names ({@code ctrl+shift+t}, {@code f5}, {@code left}): checked before they are saved
 * or sent, readable on a button ("Ctrl+Shift+T"), and as Windows key codes for the stream. The names are the ones
 * PocketPC on the PC takes (pc/src/PocketPC.Core/Remote/Input/KeyCombos.cs).
 */
public final class PcKeys {

    /** One key or shortcut. */
    public static final class Combo {
        /** As the PC takes it, modifiers in a fixed order: {@code ctrl+shift+t}. */
        public final String name;
        /** For people: "Ctrl+Shift+T". */
        public final String label;
        public final List<StickyModifiers.Modifier> modifiers;
        /** Windows virtual-key code; 0 for the Windows key alone. */
        public final int vk;

        Combo(String name, String label, List<StickyModifiers.Modifier> modifiers, int vk) {
            this.name = name;
            this.label = label;
            this.modifiers = Collections.unmodifiableList(modifiers);
            this.vk = vk;
        }

        /** Ctrl+Alt+Del: Windows only takes it from a real keyboard. */
        public boolean isCtrlAltDel() {
            return vk == 0x2E && modifiers.contains(StickyModifiers.Modifier.CTRL) && modifiers.contains(StickyModifiers.Modifier.ALT);
        }
    }

    private static final class Key {
        final String label;
        final int vk;

        Key(String label, int vk) {
            this.label = label;
            this.vk = vk;
        }
    }

    private static final Map<String, Key> KEYS = new LinkedHashMap<>();
    private static final Map<String, String> ALIASES = new LinkedHashMap<>();

    static {
        for (char c = 'a'; c <= 'z'; c++) {
            KEYS.put(String.valueOf(c), new Key(String.valueOf(Character.toUpperCase(c)), Character.toUpperCase(c)));
        }
        for (char c = '0'; c <= '9'; c++) {
            KEYS.put(String.valueOf(c), new Key(String.valueOf(c), c));
        }
        KEYS.put("enter", new Key("Enter", 0x0D));
        KEYS.put("esc", new Key("Esc", 0x1B));
        KEYS.put("tab", new Key("Tab", 0x09));
        KEYS.put("space", new Key("Space", 0x20));
        KEYS.put("backspace", new Key("⌫", 0x08));
        KEYS.put("delete", new Key("Del", 0x2E));
        KEYS.put("insert", new Key("Ins", 0x2D));
        KEYS.put("up", new Key("↑", 0x26));
        KEYS.put("down", new Key("↓", 0x28));
        KEYS.put("left", new Key("←", 0x25));
        KEYS.put("right", new Key("→", 0x27));
        KEYS.put("home", new Key("Home", 0x24));
        KEYS.put("end", new Key("End", 0x23));
        KEYS.put("pageup", new Key("PgUp", 0x21));
        KEYS.put("pagedown", new Key("PgDn", 0x22));
        KEYS.put("plus", new Key("Plus", 0xBB));
        KEYS.put("minus", new Key("Minus", 0xBD));
        KEYS.put("comma", new Key("Comma", 0xBC));
        KEYS.put("period", new Key("Period", 0xBE));
        KEYS.put("printscreen", new Key("PrtSc", 0x2C));
        KEYS.put("menu", new Key("Menu", 0x5D));
        for (int i = 1; i <= 24; i++) {
            KEYS.put("f" + i, new Key("F" + i, 0x6F + i));
        }
        ALIASES.put("escape", "esc");
        ALIASES.put("del", "delete");
    }

    private PcKeys() {
    }

    /** A combo with more modifiers added, for people and in the usual order: "shift" on and "ctrl+c" is "Ctrl+Shift+C". */
    public static String labelWith(String combo, StickyModifiers.Active with) {
        Combo parsed = parse(combo);
        if (parsed == null) {
            return with.prefix() + combo;
        }
        StringBuilder text = new StringBuilder();
        for (StickyModifiers.Modifier m : StickyModifiers.Modifier.values()) {
            if (parsed.modifiers.contains(m) || with.has(m)) {
                text.append(text.length() > 0 ? "+" : "").append(m.label);
            }
        }
        if (parsed.vk != 0) {
            text.append(text.length() > 0 ? "+" : "").append(parsed.label.substring(parsed.label.lastIndexOf('+') + 1));
        }
        return text.toString();
    }

    /** Every key a custom shortcut can use, in picker order (names as the PC takes them). */
    public static List<String> names() {
        return new ArrayList<>(KEYS.keySet());
    }

    /** A key's name on a button. */
    public static String label(String key) {
        Key k = KEYS.get(key);
        return k == null ? key : k.label;
    }

    /** The name of a Windows key code, for telling what was sent; empty when it has none here. */
    public static String labelOf(int vk) {
        for (Key key : KEYS.values()) {
            if (key.vk == vk) {
                return key.label;
            }
        }
        return "";
    }

    /** The key or shortcut, or null when the PC wouldn't take it. */
    public static Combo parse(String text) {
        if (text == null || text.length() > 40) {
            return null;
        }
        List<StickyModifiers.Modifier> modifiers = new ArrayList<>();
        String key = null;
        for (String raw : text.toLowerCase(Locale.ROOT).split("\\+", -1)) {
            String part = raw.trim();
            StickyModifiers.Modifier modifier = modifier(part);
            if (modifier != null) {
                if (modifiers.contains(modifier)) {
                    return null;
                }
                modifiers.add(modifier);
            } else if (key == null) {
                key = ALIASES.getOrDefault(part, part);
                if (!KEYS.containsKey(key)) {
                    return null;
                }
            } else {
                return null;
            }
        }
        if (key == null && !(modifiers.size() == 1 && modifiers.get(0) == StickyModifiers.Modifier.WIN)) {
            return null; // a modifier alone is only useful for Windows (opens Start)
        }
        Collections.sort(modifiers);
        StringBuilder name = new StringBuilder();
        StringBuilder label = new StringBuilder();
        for (StickyModifiers.Modifier m : modifiers) {
            name.append(name.length() > 0 ? "+" : "").append(m.wire);
            label.append(label.length() > 0 ? "+" : "").append(m.label);
        }
        if (key != null) {
            name.append(name.length() > 0 ? "+" : "").append(key);
            label.append(label.length() > 0 ? "+" : "").append(KEYS.get(key).label);
        }
        return new Combo(name.toString(), label.toString(), modifiers, key == null ? 0 : KEYS.get(key).vk);
    }

    /**
     * The key for a letter, digit or space typed on the phone's keyboard while a modifier is on (for the stream, which
     * sends keys by their place on a US keyboard), or 0 when it isn't one of those.
     */
    public static int vkForChar(char c) {
        char lower = Character.toLowerCase(c);
        if ((lower >= 'a' && lower <= 'z') || (lower >= '0' && lower <= '9')) {
            return Character.toUpperCase(lower);
        }
        switch (c) {
            case ' ':
                return 0x20;
            case '-':
                return 0xBD;
            case '+':
            case '=':
                return 0xBB;
            case ',':
                return 0xBC;
            case '.':
                return 0xBE;
            default:
                return 0;
        }
    }

    private static StickyModifiers.Modifier modifier(String name) {
        for (StickyModifiers.Modifier m : StickyModifiers.Modifier.values()) {
            if (m.wire.equals(name)) {
                return m;
            }
        }
        return null;
    }
}
