package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.EnumSet;
import java.util.List;
import java.util.Set;

import org.junit.jupiter.api.Test;

/**
 * Touches on the stream picture (trackpad and direct mode) with the Right-click button: every click, the two-finger
 * tap and long press, and that no mouse button is ever left down. A fake clock; the PC side records every button.
 */
class StreamTouchTest {
    private final List<String> out = new ArrayList<>();
    /** Buttons down on the "PC" right now: a second press or a release of a button that isn't down fails the test. */
    private final Set<ClickMode.Button> down = EnumSet.noneOf(ClickMode.Button.class);
    private final ClickMode clickMode = new ClickMode(ClickMode.Style.ONE_SHOT);
    private int movedX;
    private int movedY;
    private int scrolled;
    private final StreamTouch.Output output = new StreamTouch.Output() {
        @Override
        public void moveTo(int x, int y, int width, int height) {
            out.add("moveTo " + x + "," + y + " of " + width + "x" + height);
        }

        @Override
        public void move(int dx, int dy) {
            movedX += dx;
            movedY += dy;
        }

        @Override
        public void button(ClickMode.Button button, boolean isDown) {
            if (isDown) {
                assertTrue(down.add(button), button + " pressed while already down");
            } else {
                assertTrue(down.remove(button), button + " let go of while not down");
            }
            out.add(button + (isDown ? " down" : " up"));
        }

        @Override
        public void scroll(int amount) {
            scrolled += amount;
        }

        @Override
        public void feedback() {
            out.add("buzz");
        }
    };
    private long now = 10_000;

    private StreamTouch touch(boolean trackpad) {
        StreamTouch t = new StreamTouch(output, clickMode, trackpad);
        t.setViewSize(1280, 720);
        return t;
    }

    private void waitMs(StreamTouch t, long ms) {
        long end = now + ms;
        while (now < end) {
            now += 10;
            t.tick(now);
        }
    }

    /** A quick one-finger tap at (x, y), then long enough for every button to come up. */
    private void tap(StreamTouch t, int x, int y) {
        t.down(now, 0, x, y);
        now += 50;
        t.tick(now);
        t.up(now, 0, x, y);
        waitMs(t, 300);
    }

    private List<String> buttons() {
        List<String> b = new ArrayList<>();
        for (String s : out) {
            if (s.endsWith(" down") || s.endsWith(" up")) {
                b.add(s);
            }
        }
        return b;
    }

    // ---- Left clicks as before ----

    @Test
    void trackpadTapIsALeftClickReleasedALittleLater() {
        StreamTouch t = touch(true);
        t.down(now, 0, 400, 300);
        now += 60;
        t.up(now, 0, 400, 300);
        assertEquals(List.of("LEFT down"), buttons());
        assertEquals(now + StreamTouch.CLICK_RELEASE_MS, t.nextDeadline());
        waitMs(t, 120);
        assertEquals(List.of("LEFT down", "LEFT up"), buttons());
        assertEquals(-1, t.nextDeadline());
        assertEquals(0, movedX);
    }

    @Test
    void trackpadMovingIsNoTap() {
        StreamTouch t = touch(true);
        t.down(now, 0, 400, 300);
        for (int i = 1; i <= 10; i++) {
            now += 10;
            t.move(now, 0, 400 + i * 10, 300);
        }
        t.up(now, 0, 500, 300);
        waitMs(t, 300);
        assertTrue(buttons().isEmpty());
        assertEquals(100, movedX, "1280-wide view: one pixel is one unit");
    }

    @Test
    void trackpadTwoFingersMovingScroll() {
        StreamTouch t = touch(true);
        t.down(now, 0, 400, 300);
        t.down(now, 1, 500, 300);
        for (int i = 1; i <= 10; i++) {
            now += 10;
            t.move(now, 0, 400, 300 + i * 10);
            t.move(now, 1, 500, 300 + i * 10);
        }
        t.up(now, 0, 400, 400);
        t.up(now, 1, 500, 400);
        waitMs(t, 300);
        assertTrue(buttons().isEmpty(), "a scroll is no right click");
        assertTrue(scrolled > 0, "fingers down scroll up (content follows)");
    }

    @Test
    void directTapClicksWhereItTouched() {
        StreamTouch t = touch(false);
        t.setViewSize(1080, 608);
        tap(t, 810, 152);
        assertEquals(List.of("moveTo 810,152 of 1080x608", "LEFT down", "LEFT up"), out);
    }

    @Test
    void directDragHoldsTheButtonUntilLift() {
        StreamTouch t = touch(false);
        t.down(now, 0, 100, 100);
        for (int i = 1; i <= 10; i++) {
            now += 30;
            t.tick(now);
            t.move(now, 0, 100 + i * 10, 100);
        }
        assertEquals(ClickMode.Button.LEFT, t.heldButton());
        t.up(now, 0, 200, 100);
        assertNull(t.heldButton());
        assertTrue(down.isEmpty());
        assertEquals("moveTo 200,100 of 1280x720", out.get(out.size() - 2));
    }

    // ---- Right-click button ----

    @Test
    void oneShotGivesExactlyOneRightClickThenLeftAgain() {
        for (boolean trackpad : new boolean[] {true, false}) {
            out.clear();
            StreamTouch t = touch(trackpad);
            clickMode.toggleRight();
            assertTrue(clickMode.isActive());
            assertEquals(ClickMode.Button.RIGHT, clickMode.peek());
            tap(t, 300, 300);
            assertFalse(clickMode.isActive(), "back to left by itself");
            tap(t, 300, 300);
            tap(t, 300, 300);
            assertEquals(List.of("RIGHT down", "RIGHT up", "LEFT down", "LEFT up", "LEFT down", "LEFT up"), buttons(),
                    trackpad ? "trackpad" : "direct");
        }
    }

    @Test
    void stickyMakesEveryTapARightClickUntilSwitchedOff() {
        for (boolean trackpad : new boolean[] {true, false}) {
            out.clear();
            clickMode.setStyle(ClickMode.Style.STICKY);
            StreamTouch t = touch(trackpad);
            clickMode.toggleRight();
            for (int i = 0; i < 4; i++) {
                tap(t, 300 + i * 100, 300); // apart: no double click in direct mode
            }
            assertTrue(clickMode.isActive(), "sticky stays on");
            clickMode.toggleRight();
            assertFalse(clickMode.isActive());
            tap(t, 800, 300);
            assertEquals(List.of("RIGHT down", "RIGHT up", "RIGHT down", "RIGHT up", "RIGHT down", "RIGHT up",
                    "RIGHT down", "RIGHT up", "LEFT down", "LEFT up"), buttons(), trackpad ? "trackpad" : "direct");
        }
    }

    @Test
    void middleClickFromTheMenu() {
        StreamTouch t = touch(true);
        clickMode.arm(ClickMode.Button.MIDDLE);
        tap(t, 300, 300);
        tap(t, 300, 300);
        assertEquals(List.of("MIDDLE down", "MIDDLE up", "LEFT down", "LEFT up"), buttons());
    }

    @Test
    void theAppResetsTheModeToLeft() {
        clickMode.setStyle(ClickMode.Style.STICKY);
        clickMode.toggleRight();
        List<String> seen = new ArrayList<>();
        clickMode.setListener((armed, style) -> seen.add(armed + " " + style));
        clickMode.reset(); // controls closed, app in the background, connection dropped
        assertFalse(clickMode.isActive());
        assertEquals(List.of("LEFT STICKY"), seen, "the button is redrawn");
        StreamTouch t = touch(true);
        tap(t, 300, 300);
        assertEquals(List.of("LEFT down", "LEFT up"), buttons());
    }

    @Test
    void clickModeSettings() {
        assertEquals(ClickMode.Style.ONE_SHOT, ClickMode.Style.parse(null));
        assertEquals(ClickMode.Style.ONE_SHOT, ClickMode.Style.parse("one_shot"));
        assertEquals(ClickMode.Style.ONE_SHOT, ClickMode.Style.parse("nonsense"));
        assertEquals(ClickMode.Style.STICKY, ClickMode.Style.parse("sticky"));
        assertEquals("sticky", ClickMode.Style.STICKY.value());
        ClickMode m = new ClickMode(null);
        assertEquals(ClickMode.Style.ONE_SHOT, m.style());
        m.arm(ClickMode.Button.MIDDLE);
        m.toggleRight();
        assertFalse(m.isActive(), "tapping the button while something is armed switches it off");
    }

    // ---- Two-finger tap = right click ----

    @Test
    void twoFingerTapIsARightClickWhicheverFingerLiftsFirst() {
        for (boolean trackpad : new boolean[] {true, false}) {
            for (boolean firstLiftsFirst : new boolean[] {true, false}) {
                out.clear();
                StreamTouch t = touch(trackpad);
                t.down(now, 0, 300, 300);
                now += 20;
                t.down(now, 1, 420, 310);
                now += 80;
                t.tick(now);
                if (firstLiftsFirst) {
                    t.up(now, 0, 300, 300);
                    now += 30;
                    t.up(now, 1, 420, 310);
                } else {
                    t.up(now, 1, 420, 310);
                    now += 30;
                    t.up(now, 0, 300, 300);
                }
                waitMs(t, 300);
                String what = (trackpad ? "trackpad" : "direct") + (firstLiftsFirst ? ", first finger up first" : ", second finger up first");
                assertEquals(List.of("RIGHT down", "RIGHT up"), buttons(), what);
                if (!trackpad) {
                    assertEquals("moveTo 300,300 of 1280x720", out.get(0), "right click where the first finger touched");
                }
            }
        }
    }

    @Test
    void twoFingerTapUsesUpAOneShotButton() {
        StreamTouch t = touch(true);
        clickMode.toggleRight();
        t.down(now, 0, 300, 300);
        t.down(now, 1, 400, 300);
        now += 80;
        t.up(now, 0, 300, 300);
        t.up(now, 1, 400, 300);
        waitMs(t, 300);
        assertFalse(clickMode.isActive(), "one right click, then left again");
        tap(t, 300, 300);
        assertEquals(List.of("RIGHT down", "RIGHT up", "LEFT down", "LEFT up"), buttons());
    }

    @Test
    void slowTwoFingerTouchIsNoClick() {
        StreamTouch t = touch(true);
        t.down(now, 0, 300, 300);
        t.down(now, 1, 400, 300);
        now += StreamTouch.TWO_FINGER_TAP_MS + 100;
        t.up(now, 0, 300, 300);
        t.up(now, 1, 400, 300);
        waitMs(t, 300);
        assertTrue(buttons().isEmpty());
    }

    // ---- Long press = right click ----

    @Test
    void trackpadLongPressThenLiftIsARightClick() {
        StreamTouch t = touch(true);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.DRAG_TIME_MS + 50);
        assertEquals(List.of("buzz"), out, "felt when it's ready; nothing pressed yet");
        t.move(now, 0, 305, 303); // a little shake doesn't count
        t.up(now, 0, 305, 303);
        waitMs(t, 300);
        assertEquals(List.of("buzz", "RIGHT down", "RIGHT up"), out);
        assertEquals(0, movedX, "the pointer stayed where it was held");
    }

    @Test
    void trackpadHoldThenMoveDragsWithTheLeftButton() {
        StreamTouch t = touch(true);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.DRAG_TIME_MS + 50);
        for (int i = 1; i <= 10; i++) {
            now += 10;
            t.move(now, 0, 300 + i * 10, 300);
        }
        assertEquals(ClickMode.Button.LEFT, t.heldButton());
        assertTrue(movedX > 0);
        t.up(now, 0, 400, 300);
        assertEquals(List.of("buzz", "LEFT down", "LEFT up"), out);
    }

    @Test
    void directLongPressHoldsTheRightButtonUntilLift() {
        StreamTouch t = touch(false);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.LONG_PRESS_MS + 50);
        assertEquals(ClickMode.Button.RIGHT, t.heldButton());
        t.up(now, 0, 300, 300);
        waitMs(t, 300);
        assertEquals(List.of("moveTo 300,300 of 1280x720", "LEFT down", "LEFT up", "RIGHT down", "buzz", "RIGHT up"), out);
    }

    @Test
    void longPressUsesUpAOneShotButton() {
        StreamTouch t = touch(true);
        clickMode.arm(ClickMode.Button.MIDDLE);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.DRAG_TIME_MS + 50);
        t.up(now, 0, 300, 300);
        waitMs(t, 300);
        assertFalse(clickMode.isActive());
        assertEquals(List.of("RIGHT down", "RIGHT up"), buttons());
    }

    // ---- Nothing stays stuck ----

    @Test
    void switchingTheModeMidDragLetsGoOfTheButtonThatWasPressed() {
        for (boolean trackpad : new boolean[] {true, false}) {
            out.clear();
            clickMode.setStyle(ClickMode.Style.STICKY);
            clickMode.arm(ClickMode.Button.RIGHT);
            StreamTouch t = touch(trackpad);
            t.down(now, 0, 300, 300);
            waitMs(t, trackpad ? StreamTouch.DRAG_TIME_MS + 50 : StreamTouch.DEAD_ZONE_MS + 20);
            for (int i = 1; i <= 5; i++) {
                now += 10;
                t.move(now, 0, 300 + i * 10, 300);
            }
            assertEquals(ClickMode.Button.RIGHT, t.heldButton(), "a right drag");
            clickMode.toggleRight(); // switched to left mid-drag
            assertFalse(clickMode.isActive());
            t.move(now + 10, 0, 380, 300);
            t.up(now + 20, 0, 380, 300);
            waitMs(t, 300);
            assertTrue(down.isEmpty(), "nothing stuck");
            assertEquals(List.of("RIGHT down", "RIGHT up"), buttons(), trackpad ? "trackpad" : "direct");
        }
    }

    @Test
    void resetMidDragLetsGoOfEverything() {
        StreamTouch t = touch(true);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.DRAG_TIME_MS + 50);
        t.move(now, 0, 400, 300);
        assertEquals(ClickMode.Button.LEFT, t.heldButton());
        t.reset(); // disconnected, app in the background
        assertTrue(down.isEmpty());
        assertEquals(-1, t.nextDeadline());
        // The finger lifting later does nothing.
        t.up(now + 50, 0, 400, 300);
        assertEquals(List.of("LEFT down", "LEFT up"), buttons());
    }

    @Test
    void resetSendsAWaitingButtonUpAtOnce() {
        StreamTouch t = touch(true);
        clickMode.toggleRight();
        t.down(now, 0, 300, 300);
        t.up(now + 50, 0, 300, 300);
        assertEquals(List.of("RIGHT down"), buttons());
        t.reset();
        assertEquals(List.of("RIGHT down", "RIGHT up"), buttons());
        assertTrue(down.isEmpty());
    }

    @Test
    void directLongPressThenResetLetsGoOfTheRightButton() {
        StreamTouch t = touch(false);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.LONG_PRESS_MS + 50);
        assertEquals(ClickMode.Button.RIGHT, t.heldButton());
        t.reset();
        assertTrue(down.isEmpty());
    }

    @Test
    void switchingTrackpadAndDirectMidDragLetsGo() {
        StreamTouch t = touch(false);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.DEAD_ZONE_MS + 20);
        assertEquals(ClickMode.Button.LEFT, t.heldButton());
        t.setTrackpad(true);
        assertTrue(down.isEmpty());
        assertTrue(t.isTrackpad());
    }

    @Test
    void secondFingerInDirectModeLetsGoOfTheFirstOnesButton() {
        StreamTouch t = touch(false);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.LONG_PRESS_MS + 50);
        assertEquals(ClickMode.Button.RIGHT, t.heldButton());
        t.down(now, 1, 500, 300);
        assertTrue(down.isEmpty());
        for (int i = 1; i <= 5; i++) {
            now += 10;
            t.move(now, 1, 500, 300 + i * 10);
        }
        assertTrue(scrolled > 0, "the second finger scrolls");
        t.up(now, 1, 500, 350);
        t.up(now, 0, 300, 300);
        waitMs(t, 300);
        assertTrue(down.isEmpty());
    }

    @Test
    void threeFingersClickNothingAndLetGoOfADrag() {
        StreamTouch t = touch(true);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.DRAG_TIME_MS + 50);
        t.move(now, 0, 400, 300);
        assertEquals(ClickMode.Button.LEFT, t.heldButton());
        t.down(now, 1, 500, 300);
        t.down(now, 2, 600, 300); // the keyboard gesture
        assertTrue(down.isEmpty());
        now += 50;
        t.up(now, 0, 400, 300);
        t.up(now, 1, 500, 300);
        t.up(now, 2, 600, 300);
        waitMs(t, 300);
        assertEquals(List.of("LEFT down", "LEFT up"), buttons());
    }

    @Test
    void cancelLetsGoAndClicksNothing() {
        StreamTouch t = touch(false);
        t.down(now, 0, 300, 300);
        waitMs(t, StreamTouch.DEAD_ZONE_MS + 20);
        t.cancel();
        waitMs(t, 300);
        assertTrue(down.isEmpty());
        assertEquals(List.of("LEFT down", "LEFT up"), buttons());
    }

    @Test
    void ignoredTouchClicksNothing() {
        StreamTouch t = touch(true);
        t.down(now, 0, 300, 300);
        t.ignore(); // pan mode started
        now += 50;
        t.up(now, 0, 300, 300);
        waitMs(t, 300);
        assertTrue(out.isEmpty());
    }

    @Test
    void manySwitchesAndTapsNeverLeaveAButtonDown() {
        // A long mixed session: whatever happens, every press is matched by a release of the same button.
        StreamTouch t = touch(true);
        java.util.Random random = new java.util.Random(7);
        for (int round = 0; round < 400; round++) {
            switch (random.nextInt(8)) {
                case 0:
                    clickMode.toggleRight();
                    break;
                case 1:
                    clickMode.setStyle(random.nextBoolean() ? ClickMode.Style.STICKY : ClickMode.Style.ONE_SHOT);
                    break;
                case 2:
                    t.setTrackpad(!t.isTrackpad());
                    break;
                case 3:
                    clickMode.arm(ClickMode.Button.MIDDLE);
                    break;
                default: {
                    int fingers = 1 + random.nextInt(2);
                    for (int f = 0; f < fingers; f++) {
                        t.down(now, f, 300 + f * 100, 300);
                    }
                    waitMs(t, random.nextInt(900));
                    for (int i = 0; i < random.nextInt(6); i++) {
                        now += 10;
                        t.move(now, 0, 300 + random.nextInt(80), 300 + random.nextInt(80));
                        if (random.nextInt(4) == 0) {
                            clickMode.toggleRight();
                        }
                    }
                    if (random.nextInt(10) == 0) {
                        t.reset();
                    }
                    for (int f = 0; f < fingers; f++) {
                        t.up(now, f, 300, 300);
                    }
                    waitMs(t, random.nextInt(200));
                    break;
                }
            }
        }
        waitMs(t, 300);
        assertTrue(down.isEmpty(), "still down: " + down);
    }

    // ---- Scroll mode, smoother scrolling, precision ----

    private final StreamTouch touch = touch(true);
    private int engineV;
    private int engineH;

    private void useEngine(boolean momentum) {
        ScrollEngine.Settings settings = new ScrollEngine.Settings();
        settings.momentum = momentum;
        touch.setScroller(new ScrollEngine((v, h) -> {
            engineV += v;
            engineH += h;
        }, settings), 1f);
    }

    private void swipe(int id, int dx, int dy) {
        for (int i = 1; i <= 20; i++) {
            now += 10;
            touch.move(now, id, 500 + dx * i / 20, 500 + dy * i / 20);
            touch.tick(now);
        }
    }

    private void settle() {
        for (int i = 0; i < 60; i++) {
            now += 10;
            touch.tick(now);
        }
    }

    @Test
    void scrollModeScrollsWithOneFingerInBothModesAndClicksNothing() {
        useEngine(false);
        for (boolean trackpad : new boolean[] {true, false}) {
            touch.setTrackpad(trackpad);
            touch.setScrollMode(true);
            engineV = 0;
            movedX = movedY = 0;
            out.clear();
            touch.down(now, 0, 500, 500);
            swipe(0, 5, -200);
            settle();
            touch.up(now, 0, 505, 300);
            settle();
            assertEquals(-540, engineV, 20, "trackpad " + trackpad);
            assertEquals(0, movedY);
            assertTrue(out.stream().noneMatch(o -> o.contains("down")), "no click: " + out);

            // A tap still clicks, once.
            touch.down(now, 0, 500, 500);
            now += 40;
            touch.up(now, 0, 500, 500);
            settle();
            assertEquals(1, out.stream().filter("LEFT down"::equals).count(), "trackpad " + trackpad + ": " + out);
            assertTrue(down.isEmpty());
        }
    }

    @Test
    void twoFingersScrollSidewaysTooAndATwoFingerTapStaysARightClick() {
        useEngine(false);
        touch.setTrackpad(true);
        touch.down(now, 0, 500, 500);
        touch.down(now, 1, 500, 500);
        for (int i = 1; i <= 20; i++) {
            now += 10;
            touch.move(now, 0, 500 - 10 * i, 500);
            touch.move(now, 1, 500 - 10 * i, 500);
            touch.tick(now);
        }
        settle();
        touch.up(now, 0, 300, 500);
        touch.up(now, 1, 300, 500);
        settle();
        assertEquals(576, engineH, 30);
        assertEquals(0, engineV);
        assertEquals(0, scrolled, "nothing through the old way as well");
        assertTrue(out.stream().noneMatch(o -> o.contains("down")), out.toString());

        touch.down(now, 0, 500, 500);
        touch.down(now + 10, 1, 600, 500);
        now += 60;
        touch.up(now, 0, 500, 500);
        touch.up(now, 1, 600, 500);
        settle();
        assertTrue(out.contains("RIGHT down"), out.toString());
        assertTrue(down.isEmpty());
    }

    @Test
    void aRollingPageKeepsTickingAfterLiftingAndATouchOnlyStopsIt() {
        useEngine(true);
        touch.setTrackpad(true);
        touch.setScrollMode(true);
        touch.down(now, 0, 500, 500);
        swipe(0, 0, -300);
        touch.up(now, 0, 500, 200);
        int atLift = engineV;
        assertTrue(touch.nextDeadline() > 0);
        for (int i = 0; i < 10; i++) {
            now += 16;
            touch.tick(now);
        }
        assertTrue(engineV < atLift, "rolls on");
        out.clear();
        touch.down(now, 0, 500, 500);
        int stopped = engineV;
        now += 40;
        touch.up(now, 0, 500, 500);
        settle();
        assertEquals(stopped, engineV);
        assertTrue(out.isEmpty(), out.toString());
    }

    @Test
    void precisionMovesTheTrackpadAQuarterAsFar() {
        touch.setTrackpad(true);
        touch.down(now, 0, 500, 500);
        swipe(0, 200, 0);
        touch.up(now, 0, 700, 500);
        int normal = movedX;
        movedX = 0;
        touch.setPrecision(true);
        touch.down(now, 0, 500, 500);
        swipe(0, 200, 0);
        touch.up(now, 0, 700, 500);
        assertEquals(normal / 4.0, movedX, Math.abs(normal) * 0.05 + 3);
    }
}
