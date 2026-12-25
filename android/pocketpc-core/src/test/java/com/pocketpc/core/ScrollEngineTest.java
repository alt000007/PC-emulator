package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.Test;

/** Scrolling: smooth without losing or adding anything, whole notches, momentum, dead zone, axis, and the buttons. */
class ScrollEngineTest {
    private final List<int[]> sent = new ArrayList<>();
    private final ScrollEngine.Settings settings = new ScrollEngine.Settings();
    private final ScrollEngine engine = new ScrollEngine((v, h) -> sent.add(new int[] {v, h}), settings);
    private final ScrollHold hold = new ScrollHold((v, h) -> sent.add(new int[] {v, h}), settings);
    private long now = 5_000;

    private int vertical() {
        return sent.stream().mapToInt(s -> s[0]).sum();
    }

    private int horizontal() {
        return sent.stream().mapToInt(s -> s[1]).sum();
    }

    private void run(long ms) {
        long end = now + ms;
        while (true) {
            long next = engine.nextDeadline();
            if (next < 0 || next > end) {
                break;
            }
            now = Math.max(now, next);
            engine.tick(now);
        }
        now = end;
    }

    /** A steady drag of {@code events} touch events, 10 ms apart, then the finger rests. */
    private void slowDrag(int events, double dx, double dy) {
        for (int i = 0; i < events; i++) {
            run(10);
            engine.drag(now, dx, dy);
        }
        run(300);
    }

    @Test
    void aSmoothDragSendsExactlyWhatTheFingerMovedInSmallEvenSteps() {
        engine.begin(now, ScrollEngine.Axis.VERTICAL, 0);
        slowDrag(50, 0, -2); // 100 dp up
        engine.end(now);
        run(1000);
        assertEquals(-300, vertical(), 1);
        assertEquals(0, horizontal());
        int biggest = sent.stream().mapToInt(s -> Math.abs(s[0])).max().orElse(0);
        assertTrue(biggest <= 30, "no jumps: biggest step " + biggest);
    }

    @Test
    void oneLateTouchEventIsSpreadOutInsteadOfJumping() {
        engine.begin(now, ScrollEngine.Axis.VERTICAL, 0);
        run(10);
        engine.drag(now, 0, -40); // 120 units at once
        assertTrue(Math.abs(vertical()) <= 60, "sent at once: " + vertical());
        run(300);
        assertEquals(-120, vertical(), 10);
        engine.end(now);
        run(200);
        assertEquals(-120, vertical(), 1);
    }

    @Test
    void stepByStepSendsWholeNotchesAndNoMomentum() {
        settings.stepByStep = true;
        engine.begin(now, ScrollEngine.Axis.VERTICAL, 0);
        slowDrag(13, 0, 10); // 130 dp down = 390 units = 3 notches
        assertEquals(360, vertical());
        assertTrue(sent.stream().allMatch(s -> s[0] % 120 == 0));
        run(5);
        engine.drag(now, 0, 90); // fast, then lifted
        int before = vertical();
        engine.end(now);
        run(2000);
        assertEquals(before, vertical());
    }

    @Test
    void aFlickRollsOnSlowsDownAndATouchStopsIt() {
        engine.begin(now, ScrollEngine.Axis.VERTICAL, 0);
        for (int i = 0; i < 10; i++) {
            now += 10;
            engine.drag(now, 0, -15);
        }
        engine.end(now);
        assertTrue(engine.isCoasting());
        run(100);
        int early = vertical();
        run(100);
        int later = vertical();
        assertTrue(later < early, "rolls on");
        assertTrue(engine.stop());
        run(3000);
        assertEquals(later, vertical(), "a touch stops it at once");

        // Left alone it comes to rest by itself.
        engine.begin(now, ScrollEngine.Axis.VERTICAL, 0);
        for (int i = 0; i < 10; i++) {
            now += 10;
            engine.drag(now, 0, -15);
        }
        engine.end(now);
        run(6000);
        assertFalse(engine.isCoasting());
        assertEquals(-1, engine.nextDeadline());
    }

    @Test
    void noMomentumWhenSwitchedOffOrWhenTheFingerStoppedFirst() {
        settings.momentum = false;
        engine.begin(now, ScrollEngine.Axis.VERTICAL, 0);
        for (int i = 0; i < 10; i++) {
            now += 10;
            engine.drag(now, 0, -15);
        }
        engine.end(now);
        assertFalse(engine.isCoasting());
        run(1000);
        assertEquals(-450, vertical(), 1);

        settings.momentum = true;
        engine.begin(now, ScrollEngine.Axis.VERTICAL, 0);
        now += 10;
        engine.drag(now, 0, -60);
        run(200);
        engine.end(now);
        assertFalse(engine.isCoasting());
    }

    @Test
    void theDeadZoneSwallowsAShakeAndDoesntJumpAfterwards() {
        engine.begin(now, ScrollEngine.Axis.AUTO, 8);
        for (int i = 0; i < 20; i++) {
            now += 10;
            engine.drag(now, i % 2 == 0 ? 2 : -2, i % 2 == 0 ? 3 : -3);
        }
        run(200);
        assertTrue(sent.isEmpty(), "a resting finger scrolls nothing");
        now += 10;
        engine.drag(now, 0, -9);
        run(300);
        engine.end(now);
        run(300);
        assertEquals(-3, vertical(), 1); // 1 dp beyond the zone
    }

    @Test
    void aClearlyVerticalOrSidewaysDragStaysOnItsAxis() {
        engine.begin(now, ScrollEngine.Axis.AUTO, 8);
        slowDrag(40, 0.5, -3);
        engine.end(now);
        run(200);
        assertTrue(vertical() < -300);
        assertEquals(0, horizontal());

        sent.clear();
        engine.begin(now, ScrollEngine.Axis.AUTO, 8);
        slowDrag(40, -3, 0.5);
        engine.end(now);
        run(200);
        assertTrue(horizontal() > 300, "finger left scrolls right");
        assertEquals(0, vertical());
    }

    @Test
    void speedAndReverse() {
        settings.speed = 2;
        settings.reverse = true;
        engine.begin(now, ScrollEngine.Axis.VERTICAL, 0);
        slowDrag(20, 0, -5);
        engine.end(now);
        run(200);
        assertEquals(600, vertical(), 1);
    }

    @Test
    void aTapOnAScrollButtonIsOneNotchAndHoldingGetsFaster() {
        hold.press(now, -1, 0);
        assertEquals(-120, vertical());
        hold.release();
        assertEquals(-1, hold.nextDeadline());

        sent.clear();
        hold.press(now, 0, 1);
        long start = now;
        int afterOne = 0;
        while (now < start + 3000) {
            now = Math.max(now + 1, hold.nextDeadline());
            hold.tick(now);
            if (afterOne == 0 && now >= start + 1000) {
                afterOne = horizontal();
            }
        }
        int lastSecondOn = horizontal() - afterOne;
        assertTrue(afterOne > 120, "keeps scrolling");
        assertTrue(lastSecondOn > 4 * afterOne, "faster the longer it is held: " + afterOne + " then " + lastSecondOn);
        hold.release();
        int end = horizontal();
        hold.tick(now + 1000);
        assertEquals(end, horizontal());
        assertEquals(0, vertical());
    }
}
