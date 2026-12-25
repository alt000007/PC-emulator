package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import com.pocketpc.core.StickyModifiers.Modifier;
import com.pocketpc.core.StickyModifiers.State;

import java.util.ArrayList;
import java.util.List;
import java.util.Set;
import java.util.TreeSet;

import org.junit.jupiter.api.Test;

/** Sticky Ctrl, Shift, Alt and Win: one time or locked, and never left down on the PC when used through the stream. */
class StickyModifiersTest {
    private final StickyModifiers sticky = new StickyModifiers();
    private final List<String> keys = new ArrayList<>();
    private final Set<Integer> down = new TreeSet<>();
    private final ModifierHold hold = new ModifierHold(new ModifierHold.Output() {
        @Override
        public void key(int vk, boolean isDown) {
            keys.add(Integer.toHexString(vk) + (isDown ? "+" : "-"));
            if (isDown) {
                down.add(vk);
            } else {
                down.remove(vk);
            }
        }

        @Override
        public boolean isDown(int vk) {
            return down.contains(vk);
        }
    });

    private void press(int vk, long time) {
        hold.before(sticky.take());
        hold.keyPressed();
        keys.add(Integer.toHexString(vk) + "+");
        keys.add(Integer.toHexString(vk) + "-");
        hold.after(time);
    }

    @Test
    void oneTapIsForOneKeyTwoTapsLockAndAThirdUnlocks() {
        assertEquals(State.ONCE, sticky.tap(Modifier.CTRL, 1000));
        assertEquals("Ctrl+", sticky.peek().prefix());
        assertFalse(sticky.peek().keep);
        assertTrue(sticky.take().has(Modifier.CTRL));
        assertTrue(sticky.take().isEmpty(), "used up");

        sticky.tap(Modifier.SHIFT, 2000);
        assertEquals(State.LOCKED, sticky.tap(Modifier.SHIFT, 2300));
        assertTrue(sticky.take().keep);
        assertTrue(sticky.take().has(Modifier.SHIFT), "still on");
        assertEquals(State.OFF, sticky.tap(Modifier.SHIFT, 9000));

        sticky.tap(Modifier.ALT, 10_000);
        assertEquals(State.OFF, sticky.tap(Modifier.ALT, 12_000), "a slow second tap switches it off");
    }

    @Test
    void scrollingDoesntUseUpAOneTimeModifierAndResetClearsAll() {
        sticky.tap(Modifier.CTRL, 0);
        sticky.peek();
        assertEquals(State.ONCE, sticky.state(Modifier.CTRL));
        sticky.tap(Modifier.WIN, 0);
        sticky.tap(Modifier.WIN, 100);
        int[] told = {0};
        sticky.setListener(() -> told[0]++);
        sticky.reset();
        assertFalse(sticky.anyActive());
        assertEquals(1, told[0]);
    }

    @Test
    void theStreamHoldsAModifierOnlyAroundTheKey() {
        sticky.tap(Modifier.CTRL, 0);
        press('Z', 10);
        assertEquals(List.of("a2+", "5a+", "5a-", "a2-"), keys);
        assertTrue(down.isEmpty());
        assertEquals(-1, hold.nextDeadline());
    }

    @Test
    void lockedAltStaysDownBetweenTabsAndThenLetsGoByItself() {
        sticky.tap(Modifier.ALT, 0);
        sticky.tap(Modifier.ALT, 100);
        press(0x09, 1000);
        press(0x09, 1500);
        assertEquals(1, keys.stream().filter("a4+"::equals).count(), "held through both tabs");
        assertTrue(hold.isHolding());
        hold.tick(1500 + ModifierHold.LINGER_MS);
        assertTrue(down.isEmpty());
        press(0x09, 9000);
        assertEquals(2, keys.stream().filter("a4+"::equals).count(), "still locked: pressed again");
        hold.reset();
        assertTrue(down.isEmpty());
    }

    @Test
    void altWithAClickOpensNoMenu() {
        sticky.tap(Modifier.ALT, 0);
        hold.before(sticky.take());
        hold.after(50);
        assertEquals(List.of("a4+", "e8+", "e8-", "a4-"), keys);
    }

    @Test
    void resetMidDragLetsGoAndAModifierTheStreamDroppedIsPressedAgain() {
        sticky.tap(Modifier.SHIFT, 0);
        sticky.tap(Modifier.SHIFT, 100);
        hold.before(sticky.take());
        hold.reset();
        assertTrue(down.isEmpty());
        hold.after(200); // the button-up that comes later changes nothing
        assertTrue(down.isEmpty());

        press('A', 1000);
        down.clear(); // the stream paused and let go of everything itself
        press('B', 1200);
        hold.reset();
        assertTrue(down.isEmpty());
        assertEquals(3, keys.stream().filter("a0+"::equals).count());
    }
}
