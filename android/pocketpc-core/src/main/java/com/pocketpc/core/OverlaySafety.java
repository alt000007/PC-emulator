package com.pocketpc.core;

/**
 * Whether a stream starts with the on-screen controller, and why not. The controller only appears when the person
 * turned it on, the PC allows it, and the last stream that used it ended normally; a newly turned-on controller must
 * be confirmed within 15 seconds or it switches itself off again.
 */
public final class OverlaySafety {

    public enum Decision {
        /** Not turned on: nothing to do. */
        OFF,
        /** Show it. */
        SHOW,
        /** Show it and ask "Keep the on-screen controller?" (it was just turned on). */
        SHOW_AND_CONFIRM,
        /** Switched off: the last stream with it on didn't end normally (the app was killed or crashed). */
        OFF_UNCLEAN_EXIT,
        /** Switched off: the PC doesn't allow it (emergency hotkey, safe mode, or a crash on the PC). */
        OFF_BLOCKED_BY_PC,
    }

    private OverlaySafety() {
    }

    /**
     * @param turnedOn        the person's setting
     * @param confirmed       the person already kept it after turning it on
     * @param lastStreamClean the last stream that showed it ended normally (false: the app was killed or crashed)
     * @param pc              what the PC allows (or {@link InputPolicy#DEFAULT} when the PC can't be asked)
     */
    public static Decision decide(boolean turnedOn, boolean confirmed, boolean lastStreamClean, InputPolicy pc) {
        if (!turnedOn) {
            return Decision.OFF;
        }
        if (!pc.overlayAllowed || !pc.phoneInput) {
            return Decision.OFF_BLOCKED_BY_PC;
        }
        if (!lastStreamClean) {
            return Decision.OFF_UNCLEAN_EXIT;
        }
        return confirmed ? Decision.SHOW : Decision.SHOW_AND_CONFIRM;
    }

    /** Whether the decision switches the person's setting off (so it stays off until they turn it on again). */
    public static boolean turnsSettingOff(Decision decision) {
        return decision == Decision.OFF_UNCLEAN_EXIT || decision == Decision.OFF_BLOCKED_BY_PC;
    }
}
