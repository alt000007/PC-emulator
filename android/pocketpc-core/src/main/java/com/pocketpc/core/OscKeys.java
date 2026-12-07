package com.pocketpc.core;

import java.util.Collections;
import java.util.LinkedHashSet;
import java.util.Set;

/**
 * The on-screen controller as a keyboard and mouse, for PC games (Roblox and most others) when the PC has no virtual
 * gamepad driver, or for games that only read the keyboard. The stream sends real key presses, so nothing has to be
 * installed on the PC.
 *
 * <table>
 * <caption>Layout</caption>
 * <tr><td>Left stick</td><td>W A S D (walk)</td></tr>
 * <tr><td>Right stick</td><td>the mouse (look around; see {@link Look})</td></tr>
 * <tr><td>A</td><td>Space (jump)</td></tr>
 * <tr><td>B</td><td>Left Shift (Roblox: shift lock; other games: sprint)</td></tr>
 * <tr><td>X / Y</td><td>E (interact) / F</td></tr>
 * <tr><td>LB / RB</td><td>Q / R</td></tr>
 * <tr><td>LT / RT</td><td>right / left mouse button</td></tr>
 * <tr><td>D-pad</td><td>1 2 3 4 (up, right, down, left: the hotbar)</td></tr>
 * <tr><td>Start / Back</td><td>Esc / Tab</td></tr>
 * <tr><td>Guide</td><td>/ (opens the chat in Roblox and many games; the phone's keyboard opens with it)</td></tr>
 * <tr><td>Left stick click / right stick click</td><td>Left Ctrl / middle mouse button</td></tr>
 * </table>
 * <p>
 * This only works out what is held; the stream sends it. A stick direction is pressed past 40 % of the way and let go
 * below 30 %, so a thumb resting near the edge doesn't make the key flicker.
 */
public final class OscKeys {
    // Moonlight's controller button flags (ControllerPacket).
    public static final int UP = 0x0001;
    public static final int DOWN = 0x0002;
    public static final int LEFT = 0x0004;
    public static final int RIGHT = 0x0008;
    public static final int START = 0x0010;
    public static final int BACK = 0x0020;
    public static final int LS_CLICK = 0x0040;
    public static final int RS_CLICK = 0x0080;
    public static final int LB = 0x0100;
    public static final int RB = 0x0200;
    public static final int GUIDE = 0x0400;
    public static final int A = 0x1000;
    public static final int B = 0x2000;
    public static final int X = 0x4000;
    public static final int Y = 0x8000;

    // Windows virtual-key codes (what the stream sends for a key).
    public static final int VK_TAB = 0x09;
    public static final int VK_ESCAPE = 0x1B;
    public static final int VK_SPACE = 0x20;
    public static final int VK_1 = 0x31;
    public static final int VK_2 = 0x32;
    public static final int VK_3 = 0x33;
    public static final int VK_4 = 0x34;
    public static final int VK_A = 0x41;
    public static final int VK_D = 0x44;
    public static final int VK_E = 0x45;
    public static final int VK_F = 0x46;
    public static final int VK_Q = 0x51;
    public static final int VK_R = 0x52;
    public static final int VK_S = 0x53;
    public static final int VK_W = 0x57;
    public static final int VK_LSHIFT = 0xA0;
    public static final int VK_LCONTROL = 0xA2;
    /** The / key on a US keyboard (VK_OEM_2). */
    public static final int VK_SLASH = 0xBF;

    // Mouse buttons (Moonlight's MouseButtonPacket).
    public static final int MOUSE_LEFT = 1;
    public static final int MOUSE_MIDDLE = 2;
    public static final int MOUSE_RIGHT = 3;

    /** A stick direction is pressed past this (40 % of the way)... */
    static final int STICK_PRESS = 13107;
    /** ...and let go below this (30 %). */
    static final int STICK_RELEASE = 9830;
    /** A trigger (0 to 255) counts as pulled past a quarter of the way. */
    static final int TRIGGER_PRESS = 64;

    private static final int[][] BUTTON_KEYS = {
            {A, VK_SPACE},
            {B, VK_LSHIFT},
            {X, VK_E},
            {Y, VK_F},
            {LB, VK_Q},
            {RB, VK_R},
            {UP, VK_1},
            {RIGHT, VK_2},
            {DOWN, VK_3},
            {LEFT, VK_4},
            {START, VK_ESCAPE},
            {BACK, VK_TAB},
            {GUIDE, VK_SLASH},
            {LS_CLICK, VK_LCONTROL},
    };

    private boolean up;
    private boolean down;
    private boolean left;
    private boolean right;
    private int buttons;
    private Set<Integer> keys = Collections.emptySet();
    private Set<Integer> mouseButtons = Collections.emptySet();

    /**
     * Works out what is held from the controller's state.
     *
     * @param buttonFlags  Moonlight's button flags
     * @param leftTrigger  0 to 255
     * @param rightTrigger 0 to 255
     * @param leftStickX   -32768 to 32767, right is positive
     * @param leftStickY   -32768 to 32767, up is positive
     */
    public void update(int buttonFlags, int leftTrigger, int rightTrigger, int leftStickX, int leftStickY) {
        up = axis(up, leftStickY);
        down = axis(down, -leftStickY);
        right = axis(right, leftStickX);
        left = axis(left, -leftStickX);
        buttons = buttonFlags;

        Set<Integer> k = new LinkedHashSet<>();
        if (up) {
            k.add(VK_W);
        }
        if (left) {
            k.add(VK_A);
        }
        if (down) {
            k.add(VK_S);
        }
        if (right) {
            k.add(VK_D);
        }
        for (int[] mapping : BUTTON_KEYS) {
            if ((buttonFlags & mapping[0]) != 0) {
                k.add(mapping[1]);
            }
        }
        keys = Collections.unmodifiableSet(k);

        Set<Integer> m = new LinkedHashSet<>();
        if ((rightTrigger & 0xFF) >= TRIGGER_PRESS) {
            m.add(MOUSE_LEFT);
        }
        if ((leftTrigger & 0xFF) >= TRIGGER_PRESS) {
            m.add(MOUSE_RIGHT);
        }
        if ((buttonFlags & RS_CLICK) != 0) {
            m.add(MOUSE_MIDDLE);
        }
        mouseButtons = Collections.unmodifiableSet(m);
    }

    /** Lets go of everything (the controller left keys mode, or the stream stopped). */
    public void reset() {
        up = down = left = right = false;
        buttons = 0;
        keys = Collections.emptySet();
        mouseButtons = Collections.emptySet();
    }

    /** The keys that should be held on the PC now (Windows virtual-key codes), in a fixed order. */
    public Set<Integer> keys() {
        return keys;
    }

    /** The mouse buttons that should be held on the PC now. */
    public Set<Integer> mouseButtons() {
        return mouseButtons;
    }

    /** The button flags from the last update. */
    public int buttons() {
        return buttons;
    }

    /** Whether {@code flag} went down between two states (for the chat button opening the phone's keyboard). */
    public static boolean pressed(int before, int after, int flag) {
        return (before & flag) == 0 && (after & flag) != 0;
    }

    /** The modifier bits Moonlight sends with a key (shift 1, ctrl 2) for the keys held. */
    public static byte modifiers(Set<Integer> held) {
        int m = 0;
        if (held.contains(VK_LSHIFT)) {
            m |= 0x01;
        }
        if (held.contains(VK_LCONTROL)) {
            m |= 0x02;
        }
        return (byte) m;
    }

    private static boolean axis(boolean wasPressed, int value) {
        return wasPressed ? value > STICK_RELEASE : value > STICK_PRESS;
    }

    /**
     * The right stick as mouse movement, sent a little at a time ({@link #step} each frame). There's a 12 % dead zone,
     * then speed grows with the square of the tilt (fine aiming near the middle), up to {@code pixelsPerSecond} at
     * full tilt. Fractions of a pixel carry over, so slow movement isn't lost.
     */
    public static final class Look {
        /** The middle 12 % of the stick does nothing. */
        static final double DEAD_ZONE = 0.12;

        private double carryX;
        private double carryY;

        /**
         * The movement for the stick held at ({@code stickX}, {@code stickY}) for {@code elapsedMillis}.
         *
         * @return {dx, dy} in pixels, dy positive downwards (screen coordinates)
         */
        public int[] step(int stickX, int stickY, long elapsedMillis, double pixelsPerSecond) {
            double x = clamp(stickX / 32767.0);
            double y = clamp(-stickY / 32767.0); // stick up = mouse up
            double magnitude = Math.sqrt(x * x + y * y);
            if (magnitude <= DEAD_ZONE || elapsedMillis <= 0) {
                carryX = 0;
                carryY = 0;
                return new int[]{0, 0};
            }
            double tilt = Math.min(1.0, (magnitude - DEAD_ZONE) / (1.0 - DEAD_ZONE));
            double speed = pixelsPerSecond * tilt * tilt * (Math.min(elapsedMillis, 100) / 1000.0);
            double dx = x / magnitude * speed + carryX;
            double dy = y / magnitude * speed + carryY;
            int ix = (int) dx; // toward zero
            int iy = (int) dy;
            carryX = dx - ix;
            carryY = dy - iy;
            return new int[]{ix, iy};
        }

        /** Forgets carried fractions (the stick was let go). */
        public void reset() {
            carryX = 0;
            carryY = 0;
        }

        private static double clamp(double v) {
            return Math.max(-1.0, Math.min(1.0, v));
        }
    }
}
