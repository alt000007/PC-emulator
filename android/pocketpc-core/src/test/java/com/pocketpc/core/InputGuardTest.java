package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.List;

import org.junit.jupiter.api.Test;

/**
 * The phone's input gate: nothing stays held on the PC, and real local input on the PC always wins. These replay the
 * touch sequences behind the controller-UI lockout (a drag whose finger-lift was swallowed) and every way out.
 */
class InputGuardTest {
    private static final byte LEFT = 1;
    private static final byte RIGHT = 3;
    private static final short VK_A = 0x41;
    private static final short VK_LSHIFT = 0xA0;
    private static final short VK_LCONTROL = 0xA2;

    /** Records what the guard lets go of, as the PC would see it. */
    private static final class PcSide implements InputGuard.Sink {
        final List<String> sent = new ArrayList<>();

        @Override
        public void mouseButtonUp(byte button) {
            sent.add("up " + button);
        }

        @Override
        public void keyUp(short keyCode, byte modifiers, byte flags) {
            sent.add("key up " + Integer.toHexString(keyCode));
        }

        @Override
        public void controllerNeutral(short controllerNumber, short activeGamepadMask) {
            sent.add("pad neutral " + controllerNumber);
        }

        @Override
        public void touchCancelAll() {
            sent.add("touch cancel all");
        }
    }

    private static final class FakeClock implements InputGuard.Clock {
        long now = 1_000_000;

        @Override
        public long millis() {
            return now;
        }
    }

    private final PcSide pc = new PcSide();
    private final FakeClock clock = new FakeClock();
    private final InputGuard guard = new InputGuard(pc, clock);

    @Test
    void lockout_replay_editing_the_layout_mid_drag_releases_the_button() {
        // A finger rests on the stream for 0.65 s: Moonlight starts a drag (left button down on the PC).
        guard.noteUserActivity();
        assertTrue(guard.mouseButtonDown(LEFT));
        assertTrue(guard.isHolding());

        // The gear is tapped: the stream stops passing touches on, so the finger-lift never arrives. Before the fix the
        // PC's left button stayed held until the stream ended. Now entering layout editing lets go at once.
        guard.setPaused(InputGuard.PAUSE_LAYOUT, true);
        assertEquals(List.of("up 1"), pc.sent);
        assertFalse(guard.isHolding());

        // While editing nothing reaches the PC.
        assertFalse(guard.mouseButtonDown(LEFT));
        assertFalse(guard.allowMotion());

        guard.setPaused(InputGuard.PAUSE_LAYOUT, false);
        guard.noteUserActivity();
        assertTrue(guard.allowMotion());
    }

    @Test
    void a_lost_finger_lift_is_released_after_the_idle_time() {
        guard.noteUserActivity();
        guard.mouseButtonDown(LEFT);
        guard.keyDown(VK_A, (byte) 0, (byte) 0);

        clock.now += 4_900;
        guard.tick();
        assertTrue(pc.sent.isEmpty()); // still within the 5 s

        clock.now += 100;
        guard.tick();
        assertEquals(List.of("up 1", "key up 41"), pc.sent);
        assertEquals("idle", guard.lastReleaseReason());
        assertFalse(guard.isHolding());

        // Generated movement (a stuck stick driving the mouse) is dropped until the person touches the phone again.
        assertFalse(guard.allowMotion());
        guard.noteUserActivity();
        assertTrue(guard.allowMotion());
    }

    @Test
    void real_local_input_on_the_PC_wins() {
        guard.noteUserActivity();
        guard.mouseButtonDown(RIGHT);
        assertTrue(guard.controller((short) 0, (short) 1, false));

        // The PC says someone moved its own mouse.
        assertTrue(guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, true));
        assertEquals(List.of("up 3", "pad neutral 0"), pc.sent);

        // Nothing from the phone gets through while the person at the PC is using it.
        assertFalse(guard.allowMotion());
        assertFalse(guard.mouseButtonDown(LEFT));
        assertFalse(guard.keyDown(VK_A, (byte) 0, (byte) 0));
        assertFalse(guard.controller((short) 0, (short) 1, false));
        assertFalse(guard.touchContact(0, true));

        // Letting go is always allowed (Moonlight's own finger-lift still goes through).
        guard.mouseButtonUp(RIGHT);
        assertTrue(guard.controller((short) 0, (short) 1, true));
        assertTrue(guard.touchContact(0, false));

        // The PC went quiet: the phone works again.
        assertFalse(guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, false));
        assertTrue(guard.allowMotion());
        assertTrue(guard.mouseButtonDown(LEFT));
    }

    @Test
    void every_reason_must_clear_before_input_flows_again() {
        guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, true);
        guard.setPaused(InputGuard.PAUSE_BLOCKED, true);
        guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, false);
        assertTrue(guard.isPaused());
        assertTrue(guard.isPausedFor(InputGuard.PAUSE_BLOCKED));
        assertFalse(guard.allowMotion());
        guard.setPaused(InputGuard.PAUSE_BLOCKED, false);
        assertFalse(guard.isPaused());
    }

    @Test
    void leaving_the_screen_or_disconnecting_releases_everything_and_modifiers_last() {
        guard.noteUserActivity();
        guard.keyDown(VK_LCONTROL, (byte) 2, (byte) 0);
        guard.keyDown(VK_LSHIFT, (byte) 3, (byte) 0);
        guard.keyDown(VK_A, (byte) 3, (byte) 0);
        guard.mouseButtonDown(LEFT);
        guard.touchContact(4, true);
        guard.controller((short) 1, (short) 3, false);

        guard.setPaused(InputGuard.PAUSE_BACKGROUND, true);
        assertEquals(List.of("up 1", "key up 41", "key up a2", "key up a0", "pad neutral 1", "touch cancel all"), pc.sent);
        assertFalse(guard.isHolding());

        // Pausing again for the same reason doesn't send anything twice.
        pc.sent.clear();
        guard.setPaused(InputGuard.PAUSE_BACKGROUND, true);
        guard.releaseAll("stream ended");
        assertTrue(pc.sent.isEmpty());
    }

    @Test
    void a_real_gamepad_held_still_is_left_alone_but_the_on_screen_one_is_released() {
        guard.noteUserActivity();
        guard.controller((short) 0, (short) 1, false); // a real gamepad: stick held, no events while perfectly still
        clock.now += 10_000;
        guard.tick();
        assertTrue(pc.sent.isEmpty());

        guard.setIdleReleaseControllers(true); // the on-screen controller is shown: fingers on glass
        guard.tick();
        assertEquals(List.of("pad neutral 0"), pc.sent);

        // And a stuck on-screen stick can't keep driving the PC while nobody touches the phone.
        assertFalse(guard.controller((short) 0, (short) 1, false));
        assertTrue(guard.controller((short) 0, (short) 1, true));
    }

    @Test
    void a_finger_held_still_on_the_on_screen_controller_is_not_idle() {
        // The bug from the last update: holding the stick perfectly still sends no touch events, so after 5 s the
        // controller was released under the person's thumb and "did nothing" until they moved again.
        guard.setIdleReleaseControllers(true);
        guard.setFingersOnScreen(1);
        assertTrue(guard.controller((short) 0, (short) 1, false));
        clock.now += 30_000;
        guard.tick();
        assertTrue(pc.sent.isEmpty());
        assertTrue(guard.allowMotion());
        assertTrue(guard.controller((short) 0, (short) 1, false));

        // The finger lifts (and its lift was lost, or the stick stuck): now the idle time counts again.
        guard.setFingersOnScreen(0);
        clock.now += 4_000;
        guard.tick();
        assertTrue(pc.sent.isEmpty());
        clock.now += 1_000;
        guard.tick();
        assertEquals(List.of("pad neutral 0"), pc.sent);
        assertFalse(guard.allowMotion());
    }

    @Test
    void the_idle_time_follows_the_PC_and_is_clamped() {
        guard.setIdleReleaseMillis(InputPolicy.fromJson(new org.json.JSONObject().put("idleReleaseSeconds", 3)).idleReleaseMillis());
        assertEquals(3_000, guard.getIdleReleaseMillis());
        guard.setIdleReleaseMillis(50);
        assertEquals(InputGuard.MIN_IDLE_RELEASE_MS, guard.getIdleReleaseMillis());
        guard.setIdleReleaseMillis(3_600_000);
        assertEquals(InputGuard.MAX_IDLE_RELEASE_MS, guard.getIdleReleaseMillis());
    }

    @Test
    void a_failing_send_does_not_stop_the_other_releases() {
        List<String> sent = new ArrayList<>();
        InputGuard flaky = new InputGuard(new InputGuard.Sink() {
            @Override
            public void mouseButtonUp(byte button) {
                throw new IllegalStateException("connection gone");
            }

            @Override
            public void keyUp(short keyCode, byte modifiers, byte flags) {
                sent.add("key up");
            }

            @Override
            public void controllerNeutral(short controllerNumber, short activeGamepadMask) {
                sent.add("pad");
            }

            @Override
            public void touchCancelAll() {
                sent.add("touch");
            }
        }, clock);
        flaky.mouseButtonDown(LEFT);
        flaky.keyDown(VK_A, (byte) 0, (byte) 0);
        flaky.releaseAll("stream ended");
        assertEquals(List.of("key up"), sent);
        assertFalse(flaky.isHolding());
    }

    @Test
    void keys_mode_can_tell_a_key_was_let_go_during_a_pause_and_press_it_again() {
        // The on-screen controller in keys mode holds W (stick up) and the left mouse button (RT).
        assertTrue(guard.keyDown((short) 0x57, (byte) 0, (byte) 0));
        assertTrue(guard.mouseButtonDown(LEFT));
        assertTrue(guard.isKeyHeld((short) 0x57));
        assertTrue(guard.isMouseButtonHeld(LEFT));

        // Someone uses the PC's own mouse: everything is let go, and new presses wait.
        guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, true);
        assertFalse(guard.isKeyHeld((short) 0x57));
        assertFalse(guard.isMouseButtonHeld(LEFT));
        assertFalse(guard.keyDown((short) 0x57, (byte) 0, (byte) 0), "still paused");
        assertFalse(guard.isKeyHeld((short) 0x57));

        // The PC is quiet again and the thumb is still on the stick: the key goes down again.
        guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, false);
        assertTrue(guard.keyDown((short) 0x57, (byte) 0, (byte) 0));
        assertTrue(guard.isKeyHeld((short) 0x57));
    }

    @Test
    void modifier_keys_are_recognised() {
        assertTrue(InputGuard.isModifierKey((short) 0x10));
        assertTrue(InputGuard.isModifierKey((short) 0x5B));
        assertTrue(InputGuard.isModifierKey(VK_LCONTROL));
        assertFalse(InputGuard.isModifierKey(VK_A));
    }
}
