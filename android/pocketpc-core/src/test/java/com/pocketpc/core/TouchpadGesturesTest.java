package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.Test;

/** The phone's touchpad gestures: every click, drag, scroll and the pointer's speed, with a fake clock. */
class TouchpadGesturesTest {
    private static final float DENSITY = 2f; // 2 px per dp

    private final List<String> out = new ArrayList<>();
    private final TouchpadGestures.Settings settings = new TouchpadGestures.Settings();
    private int movedX;
    private int movedY;
    private int scrolledV;
    private int scrolledH;
    private final TouchpadGestures gestures = new TouchpadGestures(new TouchpadGestures.Output() {
        @Override
        public void move(int dx, int dy) {
            movedX += dx;
            movedY += dy;
        }

        @Override
        public void moveTo(double x, double y) {
            out.add(String.format(java.util.Locale.ROOT, "moveTo %.2f %.2f", x, y));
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
        public void scroll(int vertical, int horizontal) {
            scrolledV += vertical;
            scrolledH += horizontal;
        }

        @Override
        public void holdChanged(boolean held) {
            out.add("hold " + held);
        }
    }, settings, DENSITY);

    private long now = 10_000;

    private void tap(int fingers) {
        for (int i = 0; i < fingers; i++) {
            gestures.down(now, i, 100 + 40 * i, 100);
        }
        now += 60;
        for (int i = 0; i < fingers; i++) {
            gestures.up(now, i);
        }
    }

    private void waitMs(long ms) {
        long end = now + ms;
        while (now < end) {
            now += 10;
            gestures.tick(now);
        }
    }

    @Test
    void tapIsALeftClickAfterTheDoubleTapWindow() {
        tap(1);
        assertTrue(out.isEmpty(), "waits for a possible second tap");
        assertEquals(now + TouchpadGestures.DOUBLE_TAP_MS, gestures.nextDeadline());
        waitMs(TouchpadGestures.DOUBLE_TAP_MS + 20);
        assertEquals(List.of("click LEFT"), out);
        assertEquals(-1, gestures.nextDeadline());
    }

    @Test
    void doubleTapIsADoubleClick() {
        tap(1);
        waitMs(100);
        tap(1);
        assertEquals(List.of("click LEFT x2"), out);
        waitMs(500);
        assertEquals(List.of("click LEFT x2"), out, "no extra click afterwards");
    }

    @Test
    void twoFingerTapIsARightClickAndThreeFingerTapAMiddleClick() {
        tap(2);
        assertEquals(List.of("click RIGHT"), out);
        tap(3);
        assertEquals(List.of("click RIGHT", "click MIDDLE"), out);
        waitMs(500);
        assertEquals(2, out.size());
    }

    @Test
    void longPressIsARightClickWhenSwitchedOn() {
        gestures.down(now, 0, 100, 100);
        waitMs(TouchpadGestures.LONG_PRESS_MS + 20);
        assertEquals(List.of("click RIGHT"), out);
        now += 10;
        gestures.up(now, 0);
        waitMs(500);
        assertEquals(List.of("click RIGHT"), out, "lifting after a long press clicks nothing more");

        out.clear();
        settings.longPressRightClick = false;
        gestures.down(now, 0, 100, 100);
        waitMs(TouchpadGestures.LONG_PRESS_MS + 200);
        gestures.up(now, 0);
        waitMs(500);
        assertTrue(out.isEmpty(), "a long touch without the setting is nothing");
    }

    @Test
    void tapThenTouchAndMoveIsADragAndLiftingLetsGo() {
        tap(1);
        waitMs(100);
        gestures.down(now, 0, 100, 100);
        for (int i = 1; i <= 10; i++) {
            now += 16;
            gestures.move(now, 0, 100 + 10 * i, 100);
        }
        assertEquals(List.of("LEFT down"), out);
        assertTrue(movedX > 0);
        now += 16;
        gestures.up(now, 0);
        assertEquals(List.of("LEFT down", "LEFT up"), out);
        waitMs(500);
        assertEquals(2, out.size(), "the first tap didn't become a click as well");
    }

    @Test
    void holdToggleDragsWithOneFingerAndATapLetsGo() {
        gestures.setHold(true);
        assertTrue(gestures.isHolding());
        gestures.down(now, 0, 100, 100);
        for (int i = 1; i <= 5; i++) {
            now += 16;
            gestures.move(now, 0, 100, 100 + 20 * i);
        }
        gestures.up(now, 0);
        assertTrue(movedY > 0);
        assertEquals(List.of("LEFT down"), out);

        tap(1);
        assertEquals(List.of("LEFT down", "LEFT up", "hold false"), out);
        assertFalse(gestures.isHolding());
        waitMs(500);
        assertEquals(3, out.size());
    }

    @Test
    void twoFingersScrollBothWaysAndContentFollowsTheFingers() {
        gestures.down(now, 0, 100, 400);
        gestures.down(now, 1, 160, 400);
        for (int i = 1; i <= 20; i++) {
            now += 16;
            gestures.move(now, 0, 100, 400 - 10 * i);
            gestures.move(now, 1, 160, 400 - 10 * i);
        }
        // Fingers up 200 px = 100 dp: the page moves up = scroll down, 3 wheel units per dp.
        assertTrue(scrolledV <= -280 && scrolledV >= -300, "scrolled " + scrolledV);
        assertEquals(0, scrolledH);
        gestures.up(now, 0);
        gestures.up(now, 1);
        assertTrue(out.isEmpty(), "a scroll is not a right click");
        assertEquals(0, movedX + movedY, "and doesn't move the pointer");

        scrolledV = 0;
        gestures.down(now, 0, 300, 100);
        gestures.down(now, 1, 300, 160);
        for (int i = 1; i <= 10; i++) {
            now += 16;
            gestures.move(now, 0, 300 - 10 * i, 100);
            gestures.move(now, 1, 300 - 10 * i, 160);
        }
        assertTrue(scrolledH > 100, "fingers left scroll right: " + scrolledH);

        settings.reverseScroll = true;
        scrolledH = 0;
        for (int i = 1; i <= 10; i++) {
            now += 16;
            gestures.move(now, 0, 200 - 10 * i, 100);
            gestures.move(now, 1, 200 - 10 * i, 160);
        }
        assertTrue(scrolledH < -100, "reversed: " + scrolledH);
    }

    @Test
    void smallShakesDontMoveThePointerAndFastSwipesGoFurther() {
        gestures.down(now, 0, 100, 100);
        now += 30;
        gestures.move(now, 0, 104, 103); // 2.5 dp: inside the slop
        gestures.up(now, 0);
        assertEquals(0, movedX);
        waitMs(500);
        assertEquals(List.of("click LEFT"), out, "a slightly shaky tap is still a click");
        out.clear();

        // Slow: 200 px (100 dp) in 1 s.
        movedX = 0;
        gestures.down(now, 0, 0, 100);
        for (int i = 1; i <= 50; i++) {
            now += 20;
            gestures.move(now, 0, 4 * i, 100);
        }
        gestures.up(now, 0);
        int slow = movedX;
        assertTrue(slow >= 150 && slow <= 170, "1.6 px per dp at speed 1: " + slow);

        // Fast: the same 200 px in 100 ms.
        movedX = 0;
        gestures.down(now, 0, 0, 100);
        for (int i = 1; i <= 10; i++) {
            now += 10;
            gestures.move(now, 0, 20 * i, 100);
        }
        gestures.up(now, 0);
        assertTrue(movedX > slow * 3 / 2, "acceleration: " + movedX + " vs " + slow); // 1 dp/ms: 1.7 x at the default

        // Twice the speed setting, slow again.
        movedX = 0;
        settings.speed = 2;
        gestures.down(now, 0, 0, 100);
        for (int i = 1; i <= 50; i++) {
            now += 20;
            gestures.move(now, 0, 4 * i, 100);
        }
        gestures.up(now, 0);
        assertTrue(Math.abs(movedX - 2 * slow) <= 4, movedX + " vs 2 x " + slow);
        waitMs(500);
        assertTrue(out.isEmpty(), "moving is never a click");
    }

    @Test
    void absoluteModePutsThePointerWhereTheFingerIs() {
        settings.absolute = true;
        gestures.setSize(1000, 500);
        gestures.down(now, 0, 250, 250);
        assertEquals(List.of("moveTo 0.25 0.50"), out);
        now += 50;
        gestures.up(now, 0);
        waitMs(400);
        assertEquals(List.of("moveTo 0.25 0.50", "click LEFT"), out);

        // A quick tap somewhere far away right after is its own single click there, not a double click.
        out.clear();
        tap(1);
        gestures.down(now + 50, 0, 900, 400);
        gestures.up(now + 100, 0);
        now += 100;
        waitMs(400);
        assertEquals(List.of("moveTo 0.10 0.20", "click LEFT", "moveTo 0.90 0.80", "click LEFT"), out);
    }

    @Test
    void goingAwayMidDragOrHoldLetsGoAndSendsAWaitingClick() {
        tap(1);
        waitMs(50);
        gestures.down(now, 0, 100, 100);
        now += 16;
        gestures.move(now, 0, 160, 100);
        assertEquals(List.of("LEFT down"), out);
        gestures.reset();
        assertEquals(List.of("LEFT down", "LEFT up"), out);

        out.clear();
        gestures.setHold(true);
        gestures.reset();
        assertEquals(List.of("LEFT down", "LEFT up", "hold false"), out);

        out.clear();
        tap(1);
        gestures.reset();
        assertEquals(List.of("click LEFT"), out);

        out.clear();
        tap(1);
        waitMs(50);
        gestures.down(now, 0, 100, 100);
        now += 16;
        gestures.move(now, 0, 160, 100);
        gestures.cancel(); // the system took the touch (e.g. a notification pulled down)
        assertEquals(List.of("LEFT down", "LEFT up"), out);
    }

    // ---- The Right-click button on the touchpad screen ----

    @Test
    void oneShotRightClickIsExactlyOneTapThenLeftAgain() {
        ClickMode mode = new ClickMode(ClickMode.Style.ONE_SHOT);
        gestures.setClickMode(mode);
        mode.toggleRight();
        tap(1);
        assertEquals(List.of("click RIGHT"), out, "at once: no waiting for a double tap");
        assertFalse(mode.isActive());
        tap(1);
        waitMs(TouchpadGestures.DOUBLE_TAP_MS + 20);
        assertEquals(List.of("click RIGHT", "click LEFT"), out);
    }

    @Test
    void stickyRightClickIsEveryTapUntilSwitchedOff() {
        ClickMode mode = new ClickMode(ClickMode.Style.STICKY);
        gestures.setClickMode(mode);
        mode.toggleRight();
        for (int i = 0; i < 3; i++) {
            tap(1);
            waitMs(300);
        }
        mode.toggleRight();
        tap(1);
        waitMs(300);
        assertEquals(List.of("click RIGHT", "click RIGHT", "click RIGHT", "click LEFT"), out);
    }

    @Test
    void middleClickFromTheButtonsMenu() {
        ClickMode mode = new ClickMode(ClickMode.Style.ONE_SHOT);
        gestures.setClickMode(mode);
        mode.arm(ClickMode.Button.MIDDLE);
        tap(1);
        assertEquals(List.of("click MIDDLE"), out);
        assertFalse(mode.isActive());
    }

    @Test
    void gestureRightClicksUseUpAOneShotButton() {
        ClickMode mode = new ClickMode(ClickMode.Style.ONE_SHOT);
        gestures.setClickMode(mode);
        mode.toggleRight();
        tap(2); // two-finger tap: already a right click
        assertEquals(List.of("click RIGHT"), out);
        assertFalse(mode.isActive(), "one right click, then left again");

        out.clear();
        mode.toggleRight();
        gestures.down(now, 0, 100, 100);
        waitMs(TouchpadGestures.LONG_PRESS_MS + 20); // long press
        gestures.up(now, 0);
        assertEquals(List.of("click RIGHT"), out);
        assertFalse(mode.isActive());
    }

    @Test
    void holdIsLetGoOfBeforeAnArmedButtonClicks() {
        ClickMode mode = new ClickMode(ClickMode.Style.STICKY);
        gestures.setClickMode(mode);
        gestures.setHold(true);
        mode.toggleRight();
        tap(1);
        assertEquals(List.of("LEFT down", "LEFT up", "hold false"), out, "the tap that ends Hold clicks nothing else");
        tap(1);
        assertEquals("click RIGHT", out.get(out.size() - 1));
    }

    @Test
    void absoluteModeOnAnUprightTouchpadMapsTheWholeScreen() {
        settings.absolute = true;
        gestures.setSize(1080, 1900); // the touchpad screen held upright
        gestures.down(now, 0, 810, 475);
        now += 50;
        gestures.up(now, 0);
        waitMs(400);
        assertEquals(List.of("moveTo 0.75 0.25", "click LEFT"), out);
        gestures.setSize(2200, 900); // and sideways
        out.clear();
        gestures.down(now, 0, 550, 675);
        now += 50;
        gestures.up(now, 0);
        waitMs(400);
        assertEquals(List.of("moveTo 0.25 0.75", "click LEFT"), out);
    }
}
