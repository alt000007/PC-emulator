package com.pocketpc.app;

import android.content.Context;

import com.limelight.LimeLog;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;
import com.pocketpc.core.Passkey;
import com.pocketpc.core.PairedPc;

import java.io.IOException;
import java.security.GeneralSecurityException;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * The session tokens the PCs handed out after a passkey unlock, kept in memory only (never written to storage): when
 * the app process ends or locks, they are gone and the next use needs the fingerprint, face or screen lock again.
 */
public final class Sessions {
    private static final Map<String, String> TOKENS = new ConcurrentHashMap<>();

    private Sessions() {
    }

    public static String token(String pcId) {
        return pcId == null ? null : TOKENS.get(pcId);
    }

    public static void put(String pcId, String token) {
        if (pcId != null && token != null) {
            TOKENS.put(pcId, token);
        }
    }

    public static void forget(String pcId) {
        if (pcId != null) {
            TOKENS.remove(pcId);
        }
    }

    /** Gives the client this PC's session token (or none). */
    public static void apply(CompanionClient client, String pcId) {
        client.setSessionToken(token(pcId));
    }

    /**
     * Unlocks this PC without asking the person, which only works for a few seconds after they unlocked the app (the
     * passkey stays usable for {@link PasskeyStore#AUTH_VALIDITY_SECONDS} s).
     *
     * @throws PasskeyStore.NeedsUserException the person must unlock (start {@link UnlockActivity})
     * @throws PasskeyStore.LostException      this phone lost its passkey: the PC must reset it
     */
    public static void unlockSilently(CompanionClient client, PairedPc pc)
            throws IOException, CompanionException, GeneralSecurityException {
        Passkey.Signer signer = PasskeyStore.signer(pc.pcId);
        signer.sign(new byte[] {0}); // usable right now? (throws NeedsUserException before a challenge is wasted)
        client.unlock(pc.deviceId, signer);
        put(pc.pcId, client.sessionToken());
    }

    /**
     * Right after the app unlocked, while the passkeys are usable for a few seconds: gets a session from every PC that
     * answers, in the background, so the Remote tab, the touchpad and the stream's link to the PC start without asking
     * again. A PC that is off is simply skipped; it asks for the passkey when it is used.
     */
    static void unlockAllSilently(Context context) {
        final Context app = context.getApplicationContext();
        Thread thread = new Thread(() -> {
            for (PairedPc pc : PairedPcStore.all(app)) {
                if (token(pc.pcId) != null || !PasskeyStore.hasKey(pc.pcId)) {
                    continue;
                }
                try {
                    CompanionClient client = CompanionClient.connectFirstReachable(
                            DeviceIdentity.get(), pc.hostsToTry(Networks.mayBeHome(app)), pc.port, pc.serverFingerprint);
                    client.setTimeouts(2500, 6000);
                    unlockSilently(client, pc);
                } catch (IOException | CompanionException | GeneralSecurityException e) {
                    LimeLog.info("PocketPC: no session with " + pc.name + " yet: " + e.getMessage());
                }
            }
        }, "PocketPC-unlock-all");
        thread.setDaemon(true);
        thread.start();
    }

    /**
     * Makes sure the client carries a session: the one in memory, else a silent unlock. A token the PC no longer
     * accepts is found out on the first request ({@link CompanionException#needsUnlock()}); call {@link #forget} and
     * this again then.
     */
    public static void ensure(CompanionClient client, PairedPc pc) throws IOException, CompanionException, GeneralSecurityException {
        apply(client, pc.pcId);
        if (client.sessionToken() == null) {
            unlockSilently(client, pc);
        }
    }

    /**
     * The app locked (in the background too long, or the person locked it): forget every session here and tell each
     * PC to end them and close this phone's live connections and touchpad (best effort, in the background; the PC
     * also ends idle sessions by itself).
     */
    public static void lockAll(Context context) {
        final List<Map.Entry<String, String>> ended = new ArrayList<>(TOKENS.entrySet());
        TOKENS.clear();
        if (ended.isEmpty()) {
            return;
        }
        final Context app = context.getApplicationContext();
        Thread thread = new Thread(() -> {
            for (Map.Entry<String, String> entry : ended) {
                PairedPc pc = PairedPcStore.findById(app, entry.getKey());
                if (pc == null) {
                    continue;
                }
                try {
                    CompanionClient client = CompanionClient.connectFirstReachable(
                            DeviceIdentity.get(), pc.hostsToTry(Networks.mayBeHome(app)), pc.port, pc.serverFingerprint);
                    client.setTimeouts(3000, 5000);
                    client.setSessionToken(entry.getValue());
                    client.lock();
                } catch (IOException | CompanionException | GeneralSecurityException e) {
                    LimeLog.info("PocketPC: couldn't tell " + pc.name + " that the app locked (it ends idle sessions itself): "
                            + e.getMessage());
                }
            }
        }, "PocketPC-lock");
        thread.setDaemon(true);
        thread.start();
    }

    /**
     * While the app is open, keeps its sessions from timing out on the PCs (the PC ends a session after 10 idle
     * minutes). Uses the unlogged status request; a session the PC no longer knows is forgotten here.
     */
    static void keepAlive(Context context) {
        final List<Map.Entry<String, String>> current = new ArrayList<>(TOKENS.entrySet());
        final Context app = context.getApplicationContext();
        for (Map.Entry<String, String> entry : current) {
            PairedPc pc = PairedPcStore.findById(app, entry.getKey());
            if (pc == null) {
                TOKENS.remove(entry.getKey());
                continue;
            }
            try {
                CompanionClient client = CompanionClient.connectFirstReachable(
                        DeviceIdentity.get(), pc.hostsToTry(Networks.mayBeHome(app)), pc.port, pc.serverFingerprint);
                client.setSessionToken(entry.getValue());
                if (!client.authStatus().sessionValid) {
                    TOKENS.remove(entry.getKey(), entry.getValue());
                }
            } catch (CompanionException e) {
                if (e.isNotPaired()) {
                    TOKENS.remove(entry.getKey());
                }
            } catch (IOException | GeneralSecurityException ignored) {
                // PC not reachable right now: try again next time.
            }
        }
    }
}
