package com.pocketpc.core;

/**
 * An error answer from the PC companion. {@link #error} is a stable machine-readable code
 * (see docs/PAIRING.md and docs/REMOTE-API.md), e.g. {@code wrong_code}, {@code not_paired},
 * {@code remote_not_allowed}, {@code invalid_args}.
 */
public class CompanionException extends Exception {
    private static final long serialVersionUID = 1L;

    public final int httpStatus;
    public final String error;
    /** Extra detail some errors carry (e.g. which argument was invalid), or null. */
    public final String detail;

    public CompanionException(int httpStatus, String error) {
        this(httpStatus, error, null);
    }

    public CompanionException(int httpStatus, String error, String detail) {
        super("PocketPC companion error " + httpStatus + ": " + error + (detail == null ? "" : " (" + detail + ")"));
        this.httpStatus = httpStatus;
        this.error = error;
        this.detail = detail;
    }

    /** True when the PC no longer knows this phone (it was revoked or never paired). */
    public boolean isNotPaired() {
        // A bare 403 without a PocketPC error body also means "not paired"; 403 remote_not_allowed doesn't.
        return "not_paired".equals(error) || (httpStatus == 403 && error != null && error.startsWith("http_"));
    }

    /** True when the PC is paired but switched off the Remote tab for this phone. */
    public boolean isRemoteNotAllowed() {
        return "remote_not_allowed".equals(error);
    }

    /**
     * True when the app must unlock with the passkey (again): no session yet, or it expired, or the PC forgot it
     * (restart, lock). Unlock and retry.
     */
    public boolean needsUnlock() {
        return "session_required".equals(error) || "session_expired".equals(error);
    }

    /** True when this phone has no passkey on the PC yet (just paired, or the PC reset it): register one. */
    public boolean needsPasskey() {
        return "passkey_not_registered".equals(error);
    }

    /** True when this action is risky and the passkey must be used right before it; {@link #detail} says what. */
    public boolean needsFreshUnlock() {
        return "fresh_unlock_required".equals(error);
    }

    /** True when the PC runs a PocketPC version without the Remote tab (the route doesn't exist there). */
    public boolean isRemoteUnsupported() {
        return httpStatus == 404 && "http_404".equals(error);
    }
}
