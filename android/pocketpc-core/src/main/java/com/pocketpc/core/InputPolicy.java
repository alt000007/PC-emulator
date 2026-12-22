package com.pocketpc.core;

import org.json.JSONObject;

/**
 * What the PC allows the phone's stream to do with its input: the PC's {@code input} section on the live connection
 * (docs/REMOTE-API.md). A PC whose PocketPC is too old to send it allows everything, like before.
 */
public final class InputPolicy {
    /** Phone input (mouse, keyboard, controller) may reach the PC. Off after the emergency hotkey or in safe mode. */
    public final boolean phoneInput;
    /** The on-screen controller may be shown. */
    public final boolean overlayAllowed;
    /** Someone is using the PC's own mouse or keyboard right now: phone input pauses. */
    public final boolean localActive;
    /** Whether real local input pauses the phone at all. */
    public final boolean localInputWins;
    /** How long without touching the phone before held input is let go. */
    public final int idleReleaseSeconds;
    /** The PC started in safe mode. */
    public final boolean safeMode;
    /** Something the person should be told (why the controller is off), or null. */
    public final String notice;
    /** Changes whenever there's a new notice, so it is shown once. */
    public final String noticeId;

    public static final InputPolicy DEFAULT = new InputPolicy(true, true, false, true, 5, false, null, null);

    public InputPolicy(boolean phoneInput, boolean overlayAllowed, boolean localActive, boolean localInputWins,
                       int idleReleaseSeconds, boolean safeMode, String notice, String noticeId) {
        this.phoneInput = phoneInput;
        this.overlayAllowed = overlayAllowed;
        this.localActive = localActive;
        this.localInputWins = localInputWins;
        this.idleReleaseSeconds = idleReleaseSeconds;
        this.safeMode = safeMode;
        this.notice = notice;
        this.noticeId = noticeId;
    }

    /** Reads the PC's {@code input} section; null (an older PC) means everything is allowed. */
    public static InputPolicy fromJson(JSONObject json) {
        if (json == null) {
            return DEFAULT;
        }
        int idle = json.optInt("idleReleaseSeconds", DEFAULT.idleReleaseSeconds);
        return new InputPolicy(
                json.optBoolean("phoneInput", true),
                json.optBoolean("overlayAllowed", true),
                json.optBoolean("localActive", false),
                json.optBoolean("localInputWins", true),
                Math.max(1, Math.min(60, idle)),
                json.optBoolean("safeMode", false),
                stringOrNull(json, "notice"),
                stringOrNull(json, "noticeId"));
    }

    /** The idle release time for {@link InputGuard#setIdleReleaseMillis(long)}. */
    public long idleReleaseMillis() {
        return idleReleaseSeconds * 1000L;
    }

    /** Whether the phone must pause because someone is at the PC. */
    public boolean pauseForLocalInput() {
        return localInputWins && localActive;
    }

    // Android's org.json returns "null" from optString for JSON null, so check explicitly.
    private static String stringOrNull(JSONObject json, String key) {
        if (!json.has(key) || json.isNull(key)) {
            return null;
        }
        String value = json.optString(key, "");
        return value.isEmpty() ? null : value;
    }
}
