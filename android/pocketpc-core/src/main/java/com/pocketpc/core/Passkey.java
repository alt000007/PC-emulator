package com.pocketpc.core;

import java.nio.charset.StandardCharsets;
import java.security.GeneralSecurityException;

/**
 * The phone's passkey, as the PC sees it: an ECDSA P-256 key whose private half never leaves the phone's secure
 * hardware and is only usable right after the phone's fingerprint, face or screen lock. The PC keeps the public half
 * (registered once after pairing) and checks a signature over a one-time challenge before it hands out a short-lived
 * session token. See docs/REMOTE-API.md, "Passkey and sessions".
 */
public final class Passkey {
    /** Registering a new passkey (once after pairing, or after the PC reset it). */
    public static final String PURPOSE_REGISTER = "register";

    /** Unlocking: opening the app, after the lock timeout, or a fresh unlock for a risky action. */
    public static final String PURPOSE_UNLOCK = "unlock";

    private Passkey() {
    }

    /** Signs with the passkey. On the phone this happens inside the fingerprint prompt. */
    public interface Signer {
        /** The public key, X.509 SubjectPublicKeyInfo, Base64. */
        String publicKey();

        /** SHA256withECDSA over {@code data}. */
        byte[] sign(byte[] data) throws GeneralSecurityException;
    }

    /**
     * Exactly what gets signed: purpose, this phone's device id and the PC's challenge, so a signature can't be used
     * for another phone, another purpose or twice.
     */
    public static byte[] signedData(String purpose, String deviceId, String challenge) {
        return ("pocketpc-session-v1\n" + purpose + "\n" + deviceId + "\n" + challenge).getBytes(StandardCharsets.UTF_8);
    }

    /** A session the PC handed out: send {@link #token} with every request until it expires or the app locks. */
    public static final class Session {
        public final String token;
        public final String expiresAt;
        public final int idleTimeoutSeconds;

        Session(String token, String expiresAt, int idleTimeoutSeconds) {
            this.token = token;
            this.expiresAt = expiresAt;
            this.idleTimeoutSeconds = idleTimeoutSeconds;
        }
    }

    /** What the PC knows about this phone's passkey and session. */
    public static final class Status {
        /** The phone registered a passkey (false after pairing, or after the PC reset it). */
        public final boolean registered;
        /** The session token sent with this request is good. */
        public final boolean sessionValid;
        /** The PC asks for the passkey again for risky actions (shut down, Peek, the touchpad…). */
        public final boolean riskyNeedsPasskey;
        public final int idleTimeoutSeconds;

        Status(boolean registered, boolean sessionValid, boolean riskyNeedsPasskey, int idleTimeoutSeconds) {
            this.registered = registered;
            this.sessionValid = sessionValid;
            this.riskyNeedsPasskey = riskyNeedsPasskey;
            this.idleTimeoutSeconds = idleTimeoutSeconds;
        }
    }
}
