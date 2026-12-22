package com.pocketpc.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

/**
 * The ready-made layouts. Positions are for a phone held sideways; the top middle of the screen is left free for
 * the stream's own buttons (Exit, ⌨, 🎮, 🔒, ☀).
 */
public final class GamePresets {
    public static final String FPS = "fps";
    public static final String ROBLOX = "roblox";
    public static final String PLATFORMER = "platformer";
    public static final String MOUSE = "mouse";
    public static final String GAMEPAD = "gamepad";

    /** In menu order. */
    public static final List<String> IDS = Collections.unmodifiableList(java.util.Arrays.asList(FPS, ROBLOX, PLATFORMER, MOUSE, GAMEPAD));

    private GamePresets() {
    }

    /** Whether this id is a ready-made layout. */
    public static boolean isPreset(String id) {
        return IDS.contains(id);
    }

    /** Every ready-made layout, in menu order. */
    public static List<GameLayout> all() {
        List<GameLayout> list = new ArrayList<>();
        for (String id : IDS) {
            list.add(get(id));
        }
        return list;
    }

    /** A fresh copy of a ready-made layout, or null for an unknown id. */
    public static GameLayout get(String id) {
        if (id == null) {
            return null;
        }
        switch (id) {
            case FPS:
                return fps();
            case ROBLOX:
                return roblox();
            case PLATFORMER:
                return platformer();
            case MOUSE:
                return mouseOnly();
            case GAMEPAD:
                return gamepad();
            default:
                return null;
        }
    }

    /** First-person and third-person 3D games: walk, look, shoot, jump, crouch, reload, use. */
    static GameLayout fps() {
        GameLayout l = layout(FPS, "FPS / 3D");
        l.controls.add(joystick(0.15f, 0.70f, 0.42f, GameLayout.Directions.WASD, true));
        l.controls.add(look(0.70f, 0.56f, 0.56f, 0.72f, null, false));
        l.controls.add(button("Fire", "🔫", 0.80f, 0.50f, 0.17f, GameLayout.Behavior.HOLD, "MouseLeft"));
        l.controls.add(button("Aim", "", 0.65f, 0.38f, 0.12f, GameLayout.Behavior.HOLD, "MouseRight"));
        l.controls.add(button("Jump", "", 0.90f, 0.78f, 0.18f, GameLayout.Behavior.HOLD, "Space"));
        l.controls.add(button("Crouch", "", 0.77f, 0.86f, 0.13f, GameLayout.Behavior.TOGGLE, "LCtrl"));
        l.controls.add(button("Reload", "", 0.93f, 0.52f, 0.12f, GameLayout.Behavior.TAP, "R"));
        l.controls.add(button("Use", "", 0.64f, 0.82f, 0.12f, GameLayout.Behavior.TAP, "E"));
        l.controls.add(button("1", "", 0.80f, 0.25f, 0.10f, GameLayout.Behavior.TAP, "1"));
        l.controls.add(button("2", "", 0.87f, 0.25f, 0.10f, GameLayout.Behavior.TAP, "2"));
        l.controls.add(button("3", "", 0.94f, 0.25f, 0.10f, GameLayout.Behavior.TAP, "3"));
        l.controls.add(button("Esc", "", 0.05f, 0.11f, 0.11f, GameLayout.Behavior.TAP, "Esc"));
        l.controls.add(button("Tab", "", 0.05f, 0.27f, 0.10f, GameLayout.Behavior.HOLD, "Tab"));
        l.fixIds();
        return l;
    }

    /**
     * Roblox: W A S D (Shift is shift lock there, so no sprint ring), drag the right side to turn the camera (the
     * right mouse button is held while dragging, like on a PC), tap it to click, jump, shift lock, zoom with the
     * wheel, E for prompts, the hotbar, chat and the menu.
     */
    static GameLayout roblox() {
        GameLayout l = layout(ROBLOX, "Roblox");
        l.controls.add(joystick(0.15f, 0.70f, 0.42f, GameLayout.Directions.WASD, false));
        l.controls.add(look(0.70f, 0.56f, 0.56f, 0.72f, GameKeys.byName("MouseRight"), true));
        l.controls.add(button("Jump", "", 0.90f, 0.78f, 0.18f, GameLayout.Behavior.HOLD, "Space"));
        l.controls.add(button("Shift lock", "🔒", 0.93f, 0.52f, 0.12f, GameLayout.Behavior.TAP, "LShift"));
        l.controls.add(button("E", "", 0.78f, 0.62f, 0.12f, GameLayout.Behavior.HOLD, "E"));
        GameLayout.Control zoomIn = button("Zoom in", "+", 0.64f, 0.86f, 0.10f, GameLayout.Behavior.REPEAT, "WheelUp");
        GameLayout.Control zoomOut = button("Zoom out", "−", 0.72f, 0.86f, 0.10f, GameLayout.Behavior.REPEAT, "WheelDown");
        zoomIn.repeatPerSecond = 8;
        zoomOut.repeatPerSecond = 8;
        l.controls.add(zoomIn);
        l.controls.add(zoomOut);
        l.controls.add(button("1", "", 0.80f, 0.25f, 0.10f, GameLayout.Behavior.TAP, "1"));
        l.controls.add(button("2", "", 0.87f, 0.25f, 0.10f, GameLayout.Behavior.TAP, "2"));
        l.controls.add(button("3", "", 0.94f, 0.25f, 0.10f, GameLayout.Behavior.TAP, "3"));
        GameLayout.Control chat = button("Chat", "💬", 0.05f, 0.27f, 0.10f, GameLayout.Behavior.TAP, "/");
        chat.phoneKeyboard = true;
        l.controls.add(chat);
        l.controls.add(button("Menu", "Esc", 0.05f, 0.11f, 0.11f, GameLayout.Behavior.TAP, "Esc"));
        l.fixIds();
        return l;
    }

    /** 2D platformers: arrow keys, jump (held for a higher jump), run, two action keys. */
    static GameLayout platformer() {
        GameLayout l = layout(PLATFORMER, "Platformer");
        GameLayout.Control stick = joystick(0.15f, 0.70f, 0.42f, GameLayout.Directions.ARROWS, false);
        stick.deadZone = 0.3f;
        l.controls.add(stick);
        l.controls.add(button("Jump", "", 0.88f, 0.76f, 0.20f, GameLayout.Behavior.HOLD, "Space"));
        l.controls.add(button("Run", "", 0.71f, 0.82f, 0.15f, GameLayout.Behavior.HOLD, "LShift"));
        l.controls.add(button("Z", "", 0.76f, 0.55f, 0.14f, GameLayout.Behavior.HOLD, "Z"));
        l.controls.add(button("X", "", 0.92f, 0.48f, 0.14f, GameLayout.Behavior.HOLD, "X"));
        l.controls.add(button("Esc", "", 0.05f, 0.11f, 0.11f, GameLayout.Behavior.TAP, "Esc"));
        l.controls.add(button("Enter", "", 0.05f, 0.27f, 0.10f, GameLayout.Behavior.TAP, "Enter"));
        l.fixIds();
        return l;
    }

    /**
     * Strategy games and clickers: the rest of the screen is the stream's own touch (tap = click there), plus mouse
     * buttons, a drag lock (holds the left button for box selection), the wheel, Shift, Ctrl, Space and Esc.
     */
    static GameLayout mouseOnly() {
        GameLayout l = layout(MOUSE, "Mouse only");
        l.controls.add(button("Left click", "L", 0.92f, 0.80f, 0.16f, GameLayout.Behavior.HOLD, "MouseLeft"));
        l.controls.add(button("Right click", "R", 0.92f, 0.56f, 0.14f, GameLayout.Behavior.HOLD, "MouseRight"));
        l.controls.add(button("Drag", "✋", 0.80f, 0.68f, 0.12f, GameLayout.Behavior.TOGGLE, "MouseLeft"));
        GameLayout.Control up = button("Scroll up", "▲", 0.05f, 0.55f, 0.12f, GameLayout.Behavior.REPEAT, "WheelUp");
        GameLayout.Control down = button("Scroll down", "▼", 0.05f, 0.75f, 0.12f, GameLayout.Behavior.REPEAT, "WheelDown");
        up.repeatPerSecond = 8;
        down.repeatPerSecond = 8;
        l.controls.add(up);
        l.controls.add(down);
        l.controls.add(button("Shift", "", 0.80f, 0.90f, 0.11f, GameLayout.Behavior.HOLD, "LShift"));
        l.controls.add(button("Ctrl", "", 0.69f, 0.90f, 0.11f, GameLayout.Behavior.HOLD, "LCtrl"));
        l.controls.add(button("Space", "", 0.17f, 0.90f, 0.11f, GameLayout.Behavior.TAP, "Space"));
        l.controls.add(button("Esc", "", 0.05f, 0.11f, 0.11f, GameLayout.Behavior.TAP, "Esc"));
        l.fixIds();
        return l;
    }

    /** The Xbox-style virtual gamepad, for games that only read a controller (needs the PC's gamepad driver). */
    static GameLayout gamepad() {
        GameLayout l = layout(GAMEPAD, "Gamepad");
        l.gamepad = true;
        return l;
    }

    // ---- Builders ----

    private static GameLayout layout(String id, String name) {
        GameLayout l = new GameLayout();
        l.id = id;
        l.name = name;
        l.basedOn = id;
        l.opacity = 0.6f;
        return l;
    }

    static GameLayout.Control joystick(float x, float y, float size, GameLayout.Directions directions, boolean sprint) {
        GameLayout.Control c = new GameLayout.Control();
        c.type = GameLayout.Type.JOYSTICK;
        c.x = x;
        c.y = y;
        c.size = size;
        c.directions = directions;
        c.deadZone = 0.2f;
        c.sprint = sprint;
        c.label = directions == GameLayout.Directions.WASD ? "WASD" : "";
        return c;
    }

    static GameLayout.Control look(float x, float y, float width, float height, GameKeys.Key dragButton, boolean tapClick) {
        GameLayout.Control c = new GameLayout.Control();
        c.type = GameLayout.Type.LOOK;
        c.x = x;
        c.y = y;
        c.width = width;
        c.height = height;
        c.dragButton = dragButton;
        c.tapClick = tapClick;
        c.label = "Look";
        return c;
    }

    /**
     * @param name  what the button is for (shown when there's no icon)
     * @param icon  an emoji or short text for the face, or "" to show the name
     */
    static GameLayout.Control button(String name, String icon, float x, float y, float size, GameLayout.Behavior behavior, String... keys) {
        GameLayout.Control c = new GameLayout.Control();
        c.type = GameLayout.Type.BUTTON;
        c.x = x;
        c.y = y;
        c.size = size;
        c.behavior = behavior;
        c.label = icon.isEmpty() ? name : icon;
        for (String k : keys) {
            GameKeys.Key key = GameKeys.byName(k);
            if (key == null) {
                throw new IllegalArgumentException("unknown key " + k);
            }
            c.keys.add(key);
        }
        return c;
    }
}
