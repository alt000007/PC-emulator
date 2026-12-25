package com.pocketpc.core;

import java.util.ArrayList;
import java.util.List;

/**
 * Presses the sticky modifiers around a key, click, drag or scroll sent through the stream (the touchpad's connection
 * leaves this to the PC). Nothing is held between events, except for {@link #LINGER_MS} after one with a locked
 * modifier, so Alt locked and Tab, Tab, Tab walks through the PC's windows.
 */
public final class ModifierHold {

    /** The stream's keyboard. */
    public interface Output {
        void key(int vk, boolean down);

        /** Whether the key is still down (the stream lets go of everything when it pauses). */
        boolean isDown(int vk);
    }

    public static final long LINGER_MS = 1200;
    /** A key no program uses: pressed before Alt or Win is let go of alone, so no menu opens. */
    public static final int VK_UNASSIGNED = 0xE8;

    private final Output output;
    private final List<StickyModifiers.Modifier> held = new ArrayList<>();
    private int nested;
    private boolean keep;
    private boolean keyPressed;
    private long releaseAt;

    public ModifierHold(Output output) {
        this.output = output;
    }

    /** Before a key or button goes down, or a scroll. Every call is followed by one {@link #after}. */
    public void before(StickyModifiers.Active active) {
        nested++;
        releaseAt = 0;
        if (nested > 1 && active.isEmpty()) {
            return; // something else during a drag keeps the drag's modifiers
        }
        for (int i = held.size() - 1; i >= 0; i--) {
            if (!active.has(held.get(i))) {
                release(i);
            }
        }
        if (held.isEmpty()) {
            keyPressed = false;
        }
        for (StickyModifiers.Modifier m : active.modifiers) {
            if (!held.contains(m)) {
                held.add(m);
                output.key(m.vk, true);
            } else if (!output.isDown(m.vk)) {
                output.key(m.vk, true); // the stream had let go of it meanwhile
            }
        }
        keep = active.keep;
    }

    /** A key (not a mouse button) goes down with them. */
    public void keyPressed() {
        keyPressed = true;
    }

    /** The key or button is up again, or the scroll was sent. */
    public void after(long time) {
        if (nested > 0) {
            nested--;
        }
        if (nested > 0 || held.isEmpty()) {
            return;
        }
        if (keep) {
            releaseAt = time + LINGER_MS;
        } else {
            releaseAll();
        }
    }

    public void tick(long time) {
        if (releaseAt != 0 && time >= releaseAt) {
            releaseAll();
        }
    }

    public long nextDeadline() {
        return releaseAt == 0 ? -1 : releaseAt;
    }

    /** Lets go of everything now (panel closed, background, stream ended). */
    public void reset() {
        nested = 0;
        releaseAll();
    }

    public boolean isHolding() {
        return !held.isEmpty();
    }

    private void releaseAll() {
        releaseAt = 0;
        for (int i = held.size() - 1; i >= 0; i--) {
            release(i);
        }
    }

    private void release(int index) {
        StickyModifiers.Modifier m = held.remove(index);
        if (!keyPressed && (m == StickyModifiers.Modifier.ALT || m == StickyModifiers.Modifier.WIN) && output.isDown(m.vk)) {
            output.key(VK_UNASSIGNED, true);
            output.key(VK_UNASSIGNED, false);
            keyPressed = true;
        }
        output.key(m.vk, false);
    }
}
