package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.junit.jupiter.api.Assertions.fail;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;

import org.json.JSONObject;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable;

/**
 * The Remote tab's API between this Java client and the real C# companion (pc/tools/PocketPC.TestHost):
 * state, commands, the live connection and what revoking does to it. Each phone registers its passkey right after
 * pairing, like the app. CI starts the host.
 */
@EnabledIfEnvironmentVariable(named = "POCKETPC_TESTHOST_URI_FILE", matches = ".+")
class RemoteInteropTest {
    private PairingUri uri;

    @BeforeEach
    void readPairingLink() throws IOException {
        Path file = Path.of(System.getenv("POCKETPC_TESTHOST_URI_FILE"));
        uri = PairingUri.parse(new String(Files.readAllBytes(file), StandardCharsets.UTF_8).trim());
        assertNotNull(uri, "test host wrote an invalid pairing link");
    }

    @Test
    void stateCommandsLiveUpdatesAndRevoke() throws Exception {
        CompanionClient client = CompanionClient.connectFirstReachable(
                new TestIdentity("Interop remote phone"), uri.hosts, uri.port, uri.serverFingerprint);
        TestPasskey.pairAndRegister(client, uri, "Remote phone");

        RemoteState state = client.remoteState();
        assertEquals(RemoteState.SUPPORTED_API, state.apiVersion);
        assertNotNull(state.sections);

        assertTrue(client.remoteCommand("ping", null).getBoolean("pong"));

        CompanionException unknown = assertThrows(CompanionException.class,
                () -> client.remoteCommand("display.selfDestruct", new JSONObject()));
        assertEquals("unknown_action", unknown.error);
        assertFalse(unknown.isRemoteUnsupported());

        CompanionException badName = assertThrows(CompanionException.class, () -> client.remoteCommand("Bad Name", null));
        assertEquals("invalid_action", badName.error);

        long marker = System.nanoTime();
        try (LiveStream live = client.openLive()) {
            LiveEvent snapshot = live.next();
            assertEquals(LiveEvent.SNAPSHOT, snapshot.name);
            assertEquals(RemoteState.SUPPORTED_API, snapshot.remoteApi());

            JSONObject published = client.remoteCommand("test.publish", new JSONObject().put("marker", marker));
            assertTrue(published.getBoolean("published"));

            LiveEvent change = live.next();
            assertEquals(LiveEvent.STATE, change.name);
            assertEquals("test", change.section());
            assertEquals(marker, change.value().getLong("marker"));

            // "Forget this PC" on the phone = revoke: the PC ends the live connection right away.
            client.unpair();
            LiveEvent bye = live.next();
            assertEquals(LiveEvent.BYE, bye.name);
            assertEquals("revoked", bye.reason());
            assertNull(live.next());
        }

        CompanionException after = assertThrows(CompanionException.class, client::remoteState);
        assertTrue(after.isNotPaired());
        CompanionException afterLive = assertThrows(CompanionException.class, client::openLive);
        assertTrue(afterLive.isNotPaired());
    }

    @Test
    void closingTheLiveConnectionFromAnotherThreadUnblocksTheReader() throws Exception {
        CompanionClient client = CompanionClient.connectFirstReachable(
                new TestIdentity("Interop closing phone"), uri.hosts, uri.port, uri.serverFingerprint);
        TestPasskey.pairAndRegister(client, uri, "Closing phone");
        try {
            LiveStream live = client.openLive();
            assertEquals(LiveEvent.SNAPSHOT, live.next().name);

            Thread closer = new Thread(() -> {
                try {
                    Thread.sleep(300);
                } catch (InterruptedException ignored) {
                    Thread.currentThread().interrupt();
                }
                live.close();
            });
            closer.start();
            long start = System.nanoTime();
            assertThrows(IOException.class, () -> {
                // Keep-alives arrive every 2 s on the test host; reading must stop soon after close().
                while (true) {
                    if (live.next() == null) {
                        fail("the PC ended the stream instead");
                    }
                }
            });
            assertTrue(live.isClosed());
            assertTrue(System.nanoTime() - start < 10_000_000_000L);
            closer.join();
        } finally {
            client.unpair();
        }
    }

    @Test
    void strangerCannotUseRemote() throws Exception {
        CompanionClient stranger = new CompanionClient(new TestIdentity("Remote stranger"), uri.hosts.get(0), uri.port, uri.serverFingerprint);
        assertTrue(assertThrows(CompanionException.class, stranger::remoteState).isNotPaired());
        assertTrue(assertThrows(CompanionException.class, () -> stranger.remoteCommand("ping", null)).isNotPaired());
        assertTrue(assertThrows(CompanionException.class, stranger::openLive).isNotPaired());
    }
}
