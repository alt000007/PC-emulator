package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;

import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable;

/**
 * The passkey lock between this Java client and the real C# companion (pc/tools/PocketPC.TestHost): a paired phone
 * still can't control the PC until it registered its passkey and unlocked; a missing, made-up or expired session
 * token is refused; a wrong, re-used or cancelled unlock gets no session; locking ends the live connection and the
 * touchpad at once. CI starts the host.
 */
@EnabledIfEnvironmentVariable(named = "POCKETPC_TESTHOST_URI_FILE", matches = ".+")
class SessionInteropTest {
    private PairingUri uri;
    private CompanionClient client;
    private String deviceId;

    @BeforeEach
    void pair() throws Exception {
        Path file = Path.of(System.getenv("POCKETPC_TESTHOST_URI_FILE"));
        uri = PairingUri.parse(new String(Files.readAllBytes(file), StandardCharsets.UTF_8).trim());
        assertNotNull(uri, "test host wrote an invalid pairing link");
        client = CompanionClient.connectFirstReachable(new TestIdentity("Interop session phone"), uri.hosts, uri.port, uri.serverFingerprint);
        deviceId = client.pair(uri.code, "Session phone", null).deviceId;
    }

    @AfterEach
    void unpair() throws Exception {
        client.unpair();
    }

    @Test
    void aNewPhoneRegistersItsPasskeyOnceBeforeItCanControlThePc() throws Exception {
        Passkey.Status before = client.authStatus();
        assertFalse(before.registered);
        assertFalse(before.sessionValid);
        assertTrue(before.riskyNeedsPasskey);
        assertTrue(before.idleTimeoutSeconds > 0);

        // Paired is not enough.
        assertTrue(assertThrows(CompanionException.class, client::remoteState).needsPasskey());
        assertTrue(assertThrows(CompanionException.class, () -> client.unlock(deviceId, new TestPasskey())).needsPasskey());

        TestPasskey passkey = new TestPasskey();
        Passkey.Session session = client.registerPasskey(deviceId, passkey);
        assertNotNull(session.token);
        assertEquals(session.token, client.sessionToken());
        assertTrue(session.idleTimeoutSeconds > 0);

        Passkey.Status after = client.authStatus();
        assertTrue(after.registered);
        assertTrue(after.sessionValid);
        assertTrue(client.remoteCommand("ping", null).getBoolean("pong"));

        // A second passkey from the phone alone is refused: only the PC (tray menu) can reset it.
        CompanionException again = assertThrows(CompanionException.class, () -> client.registerPasskey(deviceId, new TestPasskey()));
        assertEquals(409, again.httpStatus);
        assertEquals("passkey_already_registered", again.error);

        // The registered one unlocks.
        client.setSessionToken(null);
        client.unlock(deviceId, passkey);
        assertTrue(client.remoteCommand("ping", null).getBoolean("pong"));
    }

    @Test
    void aMissingMadeUpOrOldTokenIsRefused() throws Exception {
        TestPasskey passkey = new TestPasskey();
        client.registerPasskey(deviceId, passkey);
        String token = client.sessionToken();

        client.setSessionToken(null);
        assertEquals("session_required", assertThrows(CompanionException.class, client::remoteState).error);
        assertEquals("session_required", assertThrows(CompanionException.class, () -> client.remoteCommand("ping", null)).error);
        assertEquals("session_required", assertThrows(CompanionException.class, client::openLive).error);
        CompanionException touchpad = assertThrows(CompanionException.class, () -> client.openTouchpad(null, false));
        assertEquals(401, touchpad.httpStatus);
        assertTrue(touchpad.needsUnlock());
        assertEquals("session_required", client.pairSunshine("4821"));
        assertFalse(client.authStatus().sessionValid);

        client.setSessionToken("bm90LWEtcmVhbC10b2tlbi1hdC1hbGwtYWJjZGVmZ2hpams");
        CompanionException madeUp = assertThrows(CompanionException.class, client::remoteState);
        assertEquals("session_expired", madeUp.error);
        assertTrue(madeUp.needsUnlock());

        // The real token still works.
        client.setSessionToken(token);
        assertTrue(client.authStatus().sessionValid);
        assertTrue(client.remoteCommand("ping", null).getBoolean("pong"));
    }

    @Test
    void aWrongReusedOrCancelledUnlockGetsNoSession() throws Exception {
        TestPasskey passkey = new TestPasskey();
        client.registerPasskey(deviceId, passkey);
        client.setSessionToken(null);

        // Another key (someone else's phone, or a copied app).
        CompanionException wrongKey = assertThrows(CompanionException.class, () -> client.unlock(deviceId, new TestPasskey()));
        assertEquals("bad_signature", wrongKey.error);
        assertNull(client.sessionToken());

        // The right key, but signed for another purpose or another phone.
        String challenge = client.challenge();
        byte[] registerSignature = passkey.sign(Passkey.signedData(Passkey.PURPOSE_REGISTER, deviceId, challenge));
        assertEquals("bad_signature", assertThrows(CompanionException.class,
                () -> client.unlock(challenge, Base64Codec.encode(registerSignature))).error);
        String challenge2 = client.challenge();
        byte[] otherPhone = passkey.sign(Passkey.signedData(Passkey.PURPOSE_UNLOCK, "someone-else", challenge2));
        assertEquals("bad_signature", assertThrows(CompanionException.class,
                () -> client.unlock(challenge2, Base64Codec.encode(otherPhone))).error);

        // A good signature works once; the same challenge and signature again (a replay) don't.
        String challenge3 = client.challenge();
        String signature = Base64Codec.encode(passkey.sign(Passkey.signedData(Passkey.PURPOSE_UNLOCK, deviceId, challenge3)));
        client.unlock(challenge3, signature);
        assertTrue(client.remoteCommand("ping", null).getBoolean("pong"));
        client.setSessionToken(null);
        assertEquals("invalid_challenge", assertThrows(CompanionException.class, () -> client.unlock(challenge3, signature)).error);

        // Cancelled fingerprint prompt: the app asked for a challenge and never signed it. Nothing is accepted.
        client.challenge();
        assertTrue(assertThrows(CompanionException.class, () -> client.remoteCommand("ping", null)).needsUnlock());
        assertTrue(assertThrows(CompanionException.class, () -> client.remoteCommand("power.action",
                new org.json.JSONObject().put("action", "shutdown"))).needsUnlock());
    }

    @Test
    void lockingEndsTheLiveConnectionAndTheTouchpad() throws Exception {
        TestPasskey passkey = new TestPasskey();
        client.registerPasskey(deviceId, passkey);
        String token = client.sessionToken();

        CountDownLatch touchpadClosed = new CountDownLatch(1);
        AtomicReference<String> closedWhy = new AtomicReference<>();
        try (LiveStream live = client.openLive();
             TouchpadConnection pad = client.openTouchpad(new TouchpadConnection.Listener() {
                 @Override
                 public void onClosed(String reason) {
                     closedWhy.set(reason);
                     touchpadClosed.countDown();
                 }
             }, false)) {
            assertEquals(LiveEvent.SNAPSHOT, live.next().name);
            assertTrue(pad.isOpen());

            // The app went to the background for too long (or the person locked it).
            client.lock();
            assertNull(client.sessionToken());

            LiveEvent bye = live.next();
            while (bye != null && !LiveEvent.BYE.equals(bye.name)) {
                bye = live.next();
            }
            assertNotNull(bye, "the PC ended the live connection without saying why");
            assertEquals("locked", bye.reason());
            assertTrue(touchpadClosed.await(5, TimeUnit.SECONDS), "the touchpad stayed open after locking");
            assertEquals("session_expired", closedWhy.get());
        }

        // The old token is dead; a fresh unlock works.
        client.setSessionToken(token);
        assertEquals("session_expired", assertThrows(CompanionException.class, client::remoteState).error);
        client.unlock(deviceId, passkey);
        assertTrue(client.remoteCommand("ping", null).getBoolean("pong"));
    }
}
