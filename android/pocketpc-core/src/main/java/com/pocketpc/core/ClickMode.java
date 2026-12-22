package com.pocketpc.core;

/**
 * The Right-click button (see README, "Right-click button"): which mouse button a tap presses.
 * <ul>
 * <li>Normally a tap is a <b>left</b> click.</li>
 * <li><b>One-shot</b> (the default style): tapping the button arms a right click for the next tap only; after that one
 * click it goes back to left by itself.</li>
 * <li><b>Sticky</b>: every tap is a right click until the button is tapped again.</li>
 * <li>The button's menu can arm a <b>middle</b> click the same way.</li>
 * </ul>
 * Whatever is armed goes back to left when the stream's controls close, the app goes to the background or the
 * connection drops ({@link #reset}). Changing it never lets go of a button already held: whoever pressed a button
 * remembers which one and lets go of that one.
 */
public final class ClickMode {
    /** A mouse button a tap can press. */
    public enum Button {
        LEFT,
        MIDDLE,
        RIGHT,
    }

    /** How long an armed button lasts. */
    public enum Style {
        /** For the next click only. */
        ONE_SHOT,
        /** Until switched off. */
        STICKY;

        /** A stored setting; anything unknown is the default, one-shot. */
        public static Style parse(String value) {
            return "sticky".equals(value) ? STICKY : ONE_SHOT;
        }

        public String value() {
            return this == STICKY ? "sticky" : "one_shot";
        }
    }

    /** Told whenever the armed button changes (to redraw the button). */
    public interface Listener {
        void onClickModeChanged(Button armed, Style style);
    }

    private Style style;
    private Button armed = Button.LEFT;
    private Listener listener;

    public ClickMode(Style style) {
        this.style = style == null ? Style.ONE_SHOT : style;
    }

    public void setListener(Listener listener) {
        this.listener = listener;
    }

    /** The button the next tap presses (nothing changes). */
    public Button peek() {
        return armed;
    }

    /** Whether taps press something other than the left button right now. */
    public boolean isActive() {
        return armed != Button.LEFT;
    }

    public Style style() {
        return style;
    }

    /** The setting changed: an armed button keeps its new style. */
    public void setStyle(Style value) {
        Style next = value == null ? Style.ONE_SHOT : value;
        if (next != style) {
            style = next;
            notifyChanged();
        }
    }

    /** A tap on the Right-click button: arms a right click, or, when something is armed, goes back to left. */
    public void toggleRight() {
        set(armed == Button.LEFT ? Button.RIGHT : Button.LEFT);
    }

    /** Arms this button for the next tap (one-shot) or every tap (sticky); LEFT switches the mode off. */
    public void arm(Button button) {
        set(button == null ? Button.LEFT : button);
    }

    /**
     * A tap or press is about to click: the button it presses. A one-shot button is used up by this, so the next tap is
     * a left click again.
     */
    public Button take() {
        Button button = armed;
        if (button != Button.LEFT && style == Style.ONE_SHOT) {
            set(Button.LEFT);
        }
        return button;
    }

    /**
     * Some other click happened (a two-finger tap or a long press, which pick their own button): a one-shot button counts
     * as used, so "one right click, then left again" holds whichever way the right click came.
     */
    public void clicked() {
        if (armed != Button.LEFT && style == Style.ONE_SHOT) {
            set(Button.LEFT);
        }
    }

    /** Back to left clicks (controls closed, app in the background, connection lost). */
    public void reset() {
        set(Button.LEFT);
    }

    private void set(Button button) {
        if (button != armed) {
            armed = button;
            notifyChanged();
        }
    }

    private void notifyChanged() {
        Listener l = listener;
        if (l != null) {
            l.onClickModeChanged(armed, style);
        }
    }
}
