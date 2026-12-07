package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertArrayEquals;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.List;
import java.util.Set;

import org.junit.jupiter.api.Test;

/** The on-screen controller as keys: the stick walks (W A S D), the buttons are the game keys, nothing flickers. */
class OscKeysTest {
    private static final int FULL = 32767;

    @Test
    void theLeftStickWalksWithWasd() {
        OscKeys keys = new OscKeys();

        keys.update(0, 0, 0, 0, FULL);
        assertEquals(Set.of(OscKeys.VK_W), keys.keys(), "stick up = W");

        keys.update(0, 0, 0, 0, -FULL);
        assertEquals(Set.of(OscKeys.VK_S), keys.keys(), "stick down = S");

        keys.update(0, 0, 0, -FULL, 0);
        assertEquals(Set.of(OscKeys.VK_A), keys.keys(), "stick left = A");

        keys.update(0, 0, 0, FULL, 0);
        assertEquals(Set.of(OscKeys.VK_D), keys.keys(), "stick right = D");

        keys.update(0, 0, 0, 23000, 23000);
        assertEquals(Set.of(OscKeys.VK_W, OscKeys.VK_D), keys.keys(), "diagonal = both keys");

        keys.update(0, 0, 0, 0, 0);
        assertTrue(keys.keys().isEmpty(), "centred = nothing held");
    }

    @Test
    void aThumbNearTheEdgeDoesNotFlicker() {
        OscKeys keys = new OscKeys();

        keys.update(0, 0, 0, 0, 12000); // 37 %: not yet
        assertFalse(keys.keys().contains(OscKeys.VK_W));

        keys.update(0, 0, 0, 0, 14000); // 43 %: pressed
        assertTrue(keys.keys().contains(OscKeys.VK_W));

        keys.update(0, 0, 0, 0, 11000); // 34 %: still held (let go below 30 %)
        assertTrue(keys.keys().contains(OscKeys.VK_W));

        keys.update(0, 0, 0, 0, 9000); // 27 %: let go
        assertFalse(keys.keys().contains(OscKeys.VK_W));
    }

    @Test
    void buttonsAreTheGameKeys() {
        OscKeys keys = new OscKeys();
        int all = OscKeys.A | OscKeys.B | OscKeys.X | OscKeys.Y | OscKeys.LB | OscKeys.RB | OscKeys.UP | OscKeys.RIGHT
                | OscKeys.DOWN | OscKeys.LEFT | OscKeys.START | OscKeys.BACK | OscKeys.GUIDE | OscKeys.LS_CLICK;

        keys.update(all, 0, 0, 0, 0);

        assertEquals(List.of(OscKeys.VK_SPACE, OscKeys.VK_LSHIFT, OscKeys.VK_E, OscKeys.VK_F, OscKeys.VK_Q, OscKeys.VK_R,
                OscKeys.VK_1, OscKeys.VK_2, OscKeys.VK_3, OscKeys.VK_4, OscKeys.VK_ESCAPE, OscKeys.VK_TAB,
                OscKeys.VK_SLASH, OscKeys.VK_LCONTROL), List.copyOf(keys.keys()));
        assertTrue(keys.mouseButtons().isEmpty());
        assertEquals(0x03, OscKeys.modifiers(keys.keys()), "shift and ctrl held");
    }

    @Test
    void triggersAndTheRightStickClickAreMouseButtons() {
        OscKeys keys = new OscKeys();

        keys.update(0, 0, 255, 0, 0);
        assertEquals(Set.of(OscKeys.MOUSE_LEFT), keys.mouseButtons(), "RT = left click");

        keys.update(0, 255, 0, 0, 0);
        assertEquals(Set.of(OscKeys.MOUSE_RIGHT), keys.mouseButtons(), "LT = right click");

        keys.update(OscKeys.RS_CLICK, 30, 30, 0, 0);
        assertEquals(Set.of(OscKeys.MOUSE_MIDDLE), keys.mouseButtons(), "a light touch on a trigger isn't a click");
        assertTrue(keys.keys().isEmpty());
    }

    @Test
    void resetLetsGoOfEverything() {
        OscKeys keys = new OscKeys();
        keys.update(OscKeys.A, 255, 255, 0, FULL);

        keys.reset();

        assertTrue(keys.keys().isEmpty());
        assertTrue(keys.mouseButtons().isEmpty());
        assertEquals(0, keys.buttons());
        keys.update(0, 0, 0, 0, 12000); // after a reset, the edge needs the full press again
        assertFalse(keys.keys().contains(OscKeys.VK_W));
    }

    @Test
    void theChatButtonIsSeenOnceWhenPressed() {
        assertTrue(OscKeys.pressed(0, OscKeys.GUIDE, OscKeys.GUIDE));
        assertFalse(OscKeys.pressed(OscKeys.GUIDE, OscKeys.GUIDE, OscKeys.GUIDE), "held: not again");
        assertFalse(OscKeys.pressed(OscKeys.GUIDE, 0, OscKeys.GUIDE), "let go");
    }

    @Test
    void theRightStickLooksAroundSmoothly() {
        OscKeys.Look look = new OscKeys.Look();

        assertArrayEquals(new int[]{0, 0}, look.step(3000, 0, 16, 1200), "dead zone");

        int fullTilt = 0;
        for (int i = 0; i < 10; i++) {
            fullTilt += look.step(FULL, 0, 100, 1200)[0];
        }
        assertEquals(1200, fullTilt, 1, "full tilt = 1200 px/s");
        assertArrayEquals(new int[]{120, 0}, look.step(FULL, 0, 5000, 1200),
                "a long gap (the app was busy) moves at most 0.1 s worth, not a jump");
        look.reset();

        int[] upward = look.step(0, FULL, 100, 1200);
        assertEquals(0, upward[0]);
        assertEquals(-120, upward[1], "stick up = mouse up");

        // Half tilt is slower than half speed (fine aiming), and fractions add up instead of being lost.
        look.reset();
        int total = 0;
        for (int i = 0; i < 100; i++) {
            total += look.step(FULL / 4, 0, 10, 1200)[0];
        }
        double tilt = (0.25 - 0.12) / 0.88;
        assertEquals((int) (1200 * tilt * tilt), total, 1, "one second at a quarter tilt");
        assertTrue(total > 0);
    }
}
