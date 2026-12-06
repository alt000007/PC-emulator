package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.json.JSONObject;
import org.junit.jupiter.api.Test;

/** When the on-screen controller may appear, the "Keep it?" countdown, and the PC's input section. */
class OverlaySafetyTest {

    @Test
    void a_just_enabled_controller_must_be_confirmed() {
        assertEquals(OverlaySafety.Decision.SHOW_AND_CONFIRM,
                OverlaySafety.decide(true, false, true, InputPolicy.DEFAULT));
        assertEquals(OverlaySafety.Decision.SHOW, OverlaySafety.decide(true, true, true, InputPolicy.DEFAULT));
        assertEquals(OverlaySafety.Decision.OFF, OverlaySafety.decide(false, true, true, InputPolicy.DEFAULT));
    }

    @Test
    void killed_mid_stream_starts_next_time_with_it_off() {
        OverlaySafety.Decision decision = OverlaySafety.decide(true, true, false, InputPolicy.DEFAULT);
        assertEquals(OverlaySafety.Decision.OFF_UNCLEAN_EXIT, decision);
        assertTrue(OverlaySafety.turnsSettingOff(decision));
    }

    @Test
    void the_PC_can_switch_it_off() {
        InputPolicy emergency = InputPolicy.fromJson(new JSONObject()
                .put("phoneInput", false).put("overlayAllowed", false)
                .put("notice", "Stopped with the emergency hotkey").put("noticeId", "e1"));
        OverlaySafety.Decision decision = OverlaySafety.decide(true, true, true, emergency);
        assertEquals(OverlaySafety.Decision.OFF_BLOCKED_BY_PC, decision);
        assertTrue(OverlaySafety.turnsSettingOff(decision));
        assertEquals("Stopped with the emergency hotkey", emergency.notice);

        InputPolicy safeMode = InputPolicy.fromJson(new JSONObject().put("overlayAllowed", false).put("safeMode", true));
        assertEquals(OverlaySafety.Decision.OFF_BLOCKED_BY_PC, OverlaySafety.decide(true, true, true, safeMode));
        assertFalse(OverlaySafety.turnsSettingOff(OverlaySafety.Decision.SHOW));
    }

    @Test
    void the_countdown_reverts_by_itself_exactly_once() {
        KeepCountdown countdown = new KeepCountdown(0, KeepCountdown.DEFAULT_MILLIS);
        assertEquals(15, countdown.secondsLeft(0));
        assertEquals(15, countdown.secondsLeft(1));
        assertEquals(1, countdown.secondsLeft(14_001));
        assertFalse(countdown.tick(14_999));
        assertTrue(countdown.tick(15_000));
        assertFalse(countdown.tick(16_000));
        assertEquals(KeepCountdown.Outcome.REVERTED, countdown.outcome());
        assertFalse(countdown.keep()); // too late
        assertEquals(0, countdown.secondsLeft(16_000));
    }

    @Test
    void keeping_stops_the_countdown() {
        KeepCountdown countdown = new KeepCountdown(0, KeepCountdown.DEFAULT_MILLIS);
        assertTrue(countdown.keep());
        assertFalse(countdown.tick(60_000));
        assertEquals(KeepCountdown.Outcome.KEPT, countdown.outcome());
        assertFalse(countdown.revert());
    }

    @Test
    void the_input_section_of_an_older_PC_allows_everything() {
        InputPolicy policy = InputPolicy.fromJson(null);
        assertTrue(policy.phoneInput);
        assertTrue(policy.overlayAllowed);
        assertFalse(policy.pauseForLocalInput());
        assertEquals(5_000, policy.idleReleaseMillis());
        assertNull(policy.notice);

        InputPolicy busy = InputPolicy.fromJson(new JSONObject().put("localActive", true).put("notice", JSONObject.NULL));
        assertTrue(busy.pauseForLocalInput());
        assertNull(busy.notice);
        InputPolicy notWinning = InputPolicy.fromJson(new JSONObject().put("localActive", true).put("localInputWins", false));
        assertFalse(notWinning.pauseForLocalInput());
    }
}
