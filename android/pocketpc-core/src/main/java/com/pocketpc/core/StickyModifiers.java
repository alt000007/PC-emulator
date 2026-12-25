package com.pocketpc.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.EnumMap;
import java.util.List;
import java.util.Map;

/**
 * The Ctrl, Shift, Alt and Win buttons of the shortcuts panel. Tap once: on for the next key or click only. Tap twice
 * quickly: locked on until tapped again. They are only remembered here: the keys go down on the PC around each key,
 * click, drag or scroll ({@link TouchpadConnection}, {@link ModifierHold}), so nothing is held while nothing happens.
 */
public final class StickyModifiers {

    public enum Modifier {
        CTRL("ctrl", "Ctrl", GameKeys.VK_LCONTROL),
        SHIFT("shift", "Shift", GameKeys.VK_LSHIFT),
        ALT("alt", "Alt", GameKeys.VK_LMENU),
        WIN("win", "Win", GameKeys.VK_LWIN);

        /** The PC's name for it. */
        public final String wire;
        public final String label;
        /** Windows virtual-key code (what the stream sends). */
        public final int vk;

        Modifier(String wire, String label, int vk) {
            this.wire = wire;
            this.label = label;
            this.vk = vk;
        }
    }

    public enum State { OFF, ONCE, LOCKED }

    /** The modifiers for one key, click or scroll. */
    public static final class Active {
        public static final Active NONE = new Active(Collections.emptyList(), false);

        public final List<Modifier> modifiers;
        /** One of them is locked: the PC may keep them down a moment for the next key (Alt+Tab, Tab, Tab). */
        public final boolean keep;

        public Active(List<Modifier> modifiers, boolean keep) {
            this.modifiers = Collections.unmodifiableList(new ArrayList<>(modifiers));
            this.keep = keep;
        }

        public boolean isEmpty() {
            return modifiers.isEmpty();
        }

        public boolean has(Modifier modifier) {
            return modifiers.contains(modifier);
        }

        /** "Ctrl+Shift+", or "" for none. */
        public String prefix() {
            StringBuilder text = new StringBuilder();
            for (Modifier m : modifiers) {
                text.append(m.label).append('+');
            }
            return text.toString();
        }
    }

    public interface Listener {
        void onModifiersChanged();
    }

    /** A second tap within this time locks. */
    public static final long DOUBLE_TAP_MS = 400;

    private final Map<Modifier, State> states = new EnumMap<>(Modifier.class);
    private final Map<Modifier, Long> tappedAt = new EnumMap<>(Modifier.class);
    private Listener listener;

    public StickyModifiers() {
        for (Modifier m : Modifier.values()) {
            states.put(m, State.OFF);
        }
    }

    public void setListener(Listener listener) {
        this.listener = listener;
    }

    public State state(Modifier modifier) {
        return states.get(modifier);
    }

    public boolean anyActive() {
        for (State s : states.values()) {
            if (s != State.OFF) {
                return true;
            }
        }
        return false;
    }

    /** The modifier's button was tapped. Returns its new state. */
    public State tap(Modifier modifier, long time) {
        State now = states.get(modifier);
        Long last = tappedAt.get(modifier);
        boolean twice = last != null && time - last <= DOUBLE_TAP_MS;
        State next;
        if (now == State.OFF) {
            next = State.ONCE;
            tappedAt.put(modifier, time);
        } else if (now == State.ONCE && twice) {
            next = State.LOCKED;
            tappedAt.remove(modifier);
        } else {
            next = State.OFF;
            tappedAt.remove(modifier);
        }
        states.put(modifier, next);
        changed();
        return next;
    }

    /** For a key or a click: the active modifiers; the ones on for one time only are used up. */
    public Active take() {
        Active active = peek();
        boolean used = false;
        for (Modifier m : active.modifiers) {
            if (states.get(m) == State.ONCE) {
                states.put(m, State.OFF);
                tappedAt.remove(m);
                used = true;
            }
        }
        if (used) {
            changed();
        }
        return active;
    }

    /** For scrolling, which is many small events: the active modifiers, and nothing is used up. */
    public Active peek() {
        List<Modifier> on = new ArrayList<>();
        boolean locked = false;
        for (Modifier m : Modifier.values()) {
            State s = states.get(m);
            if (s != State.OFF) {
                on.add(m);
                locked |= s == State.LOCKED;
            }
        }
        return on.isEmpty() ? Active.NONE : new Active(on, locked);
    }

    /** All off: the panel closed, the app left the screen, or the connection dropped. */
    public void reset() {
        if (!anyActive()) {
            tappedAt.clear();
            return;
        }
        for (Modifier m : Modifier.values()) {
            states.put(m, State.OFF);
        }
        tappedAt.clear();
        changed();
    }

    private void changed() {
        if (listener != null) {
            listener.onModifiersChanged();
        }
    }
}
