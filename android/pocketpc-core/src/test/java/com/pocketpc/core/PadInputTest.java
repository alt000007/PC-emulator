package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

/** The touchpad with its scroll strips, Scroll mode and precision mode; 1 px per dp, a pad of 400 × 800. */
class PadInputTest {
    private final List<String> out = new ArrayList<>();
    private int vertical;
    private int horizontal;
    private int movedX;
    private double absX = -1;
    private final TouchpadGestures.Settings pad = new TouchpadGestures.Settings();
    private final ScrollEngine.Settings scroll = new ScrollEngine.Settings();
    private final PadInput.Settings strips = new PadInput.Settings();
    private final TouchpadGestures.Output output = new TouchpadGestures.Output() {
        @Override
        public void move(int dx, int dy) {
            movedX += dx;
        }

        @Override
        public void moveTo(double x, double y) {
            absX = x;
        }

        @Override
        public void click(TouchpadConnection.Button button, int count) {
            out.add("click " + button + (count > 1 ? " x" + count : ""));
        }

        @Override
        public void button(TouchpadConnection.Button button, boolean down) {
            out.add(button + (down ? " down" : " up"));
        }

        @Override
        public void scroll(int v, int h) {
            vertical += v;
            horizontal += h;
        }
    };
    private final TouchpadGestures gestures = new TouchpadGestures(output, pad, 1f);
    private final PadInput input = new PadInput(gestures, new ScrollEngine(output::scroll, scroll), strips, 1f);
    private long now = 1_000;

    @BeforeEach
    void setUp() {
        gestures.setScroller(new ScrollEngine(output::scroll, scroll));
        input.setSize(400, 800);
        scroll.momentum = false;
    }

    private void drag(float x, float y, float dx, float dy, int events) {
        input.down(now, 0, x, y);
        for (int i = 1; i <= events; i++) {
            now += 10;
            input.move(now, 0, x + dx * i / events, y + dy * i / events);
            input.tick(now);
        }
        waitMs(300);
        input.up(now, 0);
        waitMs(400);
    }

    private void waitMs(long ms) {
        long end = now + ms;
        while (input.nextDeadline() >= 0 && input.nextDeadline() <= end) {
            now = Math.max(now, input.nextDeadline());
            input.tick(now);
        }
        now = end;
    }

    @Test
    void theRightEdgeScrollsVerticallyAndTheBottomSideways() {
        drag(390, 600, -30, -300, 30);
        assertEquals(-890, vertical, 15);
        assertEquals(0, horizontal);
        assertEquals(0, movedX);
        vertical = 0;
        drag(300, 790, -200, 5, 20);
        assertEquals(590, horizontal, 15);
        assertEquals(0, vertical);
        assertTrue(out.isEmpty(), "no clicks from the strips: " + out);
    }

    @Test
    void leftHandedPutsTheVerticalStripOnTheLeft() {
        strips.leftHanded = true;
        assertEquals(ScrollEngine.Axis.VERTICAL, input.stripAt(5, 100));
        assertNull(input.stripAt(395, 100));
        strips.strips = false;
        assertNull(input.stripAt(5, 100));
        assertEquals(0, input.stripSize());
    }

    @Test
    void aTapOnAStripClicksNothingAndAMoveOntoItStaysAPointerMove() {
        input.down(now, 0, 395, 300);
        now += 50;
        input.up(now, 0);
        waitMs(500);
        assertTrue(out.isEmpty());
        drag(300, 300, 95, 0, 20);
        assertTrue(movedX > 50, "started on the pad, so it moves the pointer");
        assertEquals(0, vertical);
    }

    @Test
    void scrollModeScrollsWithOneFingerAndTapsStillClick() {
        gestures.setScrollMode(true);
        drag(200, 600, 0, -200, 20);
        assertTrue(vertical < -500, "scrolled " + vertical);
        assertEquals(0, movedX);
        input.down(now, 0, 200, 300);
        now += 50;
        input.up(now, 0);
        waitMs(500);
        assertEquals(List.of("click LEFT"), out);
        gestures.setScrollMode(false);
        vertical = 0;
        drag(100, 300, 100, 0, 10);
        assertEquals(0, vertical);
        assertTrue(movedX > 0);
    }

    @Test
    void twoFingersScrollWithoutJumpingAndCanBeSwitchedOff() {
        twoFingers(-200);
        assertEquals(-576, vertical, 20); // 200 dp minus the 8 dp dead zone, 3 units each
        assertEquals(0, movedX);
        vertical = 0;
        pad.twoFingerScroll = false;
        twoFingers(-200);
        assertEquals(0, vertical);
        assertTrue(out.isEmpty());
    }

    private void twoFingers(float dy) {
        input.down(now, 0, 150, 500);
        input.down(now + 5, 1, 250, 505);
        for (int i = 1; i <= 20; i++) {
            now += 10;
            input.move(now, 0, 150, 500 + dy * i / 20);
            input.move(now, 1, 250, 505 + dy * i / 20);
            input.tick(now);
        }
        waitMs(200);
        input.up(now, 0);
        // The other finger still slides a little while lifting: nothing more scrolls, the pointer stays.
        input.move(now + 5, 1, 250, 320);
        now += 10;
        input.up(now, 1);
        waitMs(500);
    }

    @Test
    void aTouchThatStopsARollingPageDoesntClick() {
        scroll.momentum = true;
        input.down(now, 0, 395, 600);
        for (int i = 1; i <= 10; i++) {
            now += 10;
            input.move(now, 0, 395, 600 - 20 * i);
        }
        input.up(now, 0);
        waitMs(50);
        assertTrue(input.isStripScrolling());
        input.down(now, 0, 200, 300);
        int stopped = vertical;
        now += 40;
        input.up(now, 0);
        waitMs(1000);
        assertEquals(stopped, vertical);
        assertTrue(out.isEmpty(), "stopping the page is not a click: " + out);
        input.down(now, 0, 200, 300);
        now += 40;
        input.up(now, 0);
        waitMs(500);
        assertEquals(List.of("click LEFT"), out);
    }

    @Test
    void precisionIsAQuarterOfTheSpeedWithoutAcceleration() {
        pad.acceleration = 0;
        drag(100, 300, 200, 0, 20);
        int normal = movedX;
        movedX = 0;
        pad.acceleration = 2;
        pad.precision = true;
        drag(100, 300, 200, 0, 5); // a fast swipe: still slow on the PC
        assertEquals(normal * TouchpadGestures.PRECISION, movedX, 2);

        // In absolute mode the pad moves the pointer from where it is while precision is on.
        pad.absolute = true;
        absX = -1;
        movedX = 0;
        drag(100, 300, 100, 0, 10);
        assertEquals(-1, absX);
        assertTrue(movedX > 0);
    }

    @Test
    void goingAwayStopsEverything() {
        scroll.momentum = true;
        input.down(now, 0, 395, 600);
        for (int i = 1; i <= 10; i++) {
            now += 10;
            input.move(now, 0, 395, 600 - 20 * i);
        }
        input.up(now, 0);
        input.reset();
        int stopped = vertical;
        waitMs(3000);
        assertEquals(stopped, vertical);
        assertEquals(-1, input.nextDeadline());
        assertFalse(input.isStripScrolling());
    }
}
