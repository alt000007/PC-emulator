package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.junit.jupiter.api.Assertions.fail;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.function.Predicate;

import org.json.JSONArray;
import org.json.JSONObject;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable;

/**
 * The ways out, between this Java client and the real C# companion (pc/tools/PocketPC.TestHost): the PC's
 * {@code input} section, "Keep these settings?" (kept, undone, and undone by itself when nobody answers), reset from
 * the phone (input only and everything), settings backups and restoring one, and the PC knowing when a phone streams
 * with the on-screen controller. CI starts the host.
 */
@EnabledIfEnvironmentVariable(named = "POCKETPC_TESTHOST_URI_FILE", matches = ".+")
class SafetyInteropTest {
    private static final long KEEP_WINDOW_MS = 15_000;

    private CompanionClient client;

    @BeforeEach
    void pair() throws Exception {
        Path file = Path.of(System.getenv("POCKETPC_TESTHOST_URI_FILE"));
        PairingUri uri = PairingUri.parse(new String(Files.readAllBytes(file), StandardCharsets.UTF_8).trim());
        assertNotNull(uri, "test host wrote an invalid pairing link");
        client = CompanionClient.connectFirstReachable(new TestIdentity("Interop safety phone"), uri.hosts, uri.port, uri.serverFingerprint);
        TestPasskey.pairAndRegister(client, uri, "Safety phone");
    }

    @AfterEach
    void cleanUp() throws Exception {
        try {
            client.remoteCommand("settings.reset", new JSONObject().put("scope", "input"));
        } finally {
            client.unpair();
        }
    }

    @Test
    void inputSectionTellsThePhoneTheRulesAndTheWayOut() throws Exception {
        JSONObject input = client.remoteState().sections.getJSONObject("input");
        assertTrue(input.getBoolean("phoneInput"));
        assertTrue(input.getBoolean("overlayAllowed"));
        assertTrue(input.getBoolean("localInputWins"));
        assertFalse(input.getBoolean("safeMode"));
        assertEquals("Ctrl+Alt+Shift+P", input.getString("emergencyHotkey"));
        assertTrue(input.getBoolean("resetSupported"));
        assertFalse(input.getString("settingsFolder").isEmpty());
        assertEquals(60, input.getInt("displayAutoRestoreMinutes"));

        InputPolicy policy = InputPolicy.fromJson(input);
        assertTrue(policy.phoneInput);
        assertTrue(policy.overlayAllowed);
    }

    @Test
    void riskierChangeIsKeptOnlyWhenConfirmed() throws Exception {
        try (LiveStream live = client.openLive()) {
            assertEquals(LiveEvent.SNAPSHOT, live.next().name);

            // Phone input off is the safe direction: no question asked.
            JSONObject off = client.remoteCommand("input.set", new JSONObject().put("phoneInput", false));
            assertTrue(off.isNull("confirmId"));
            awaitInput(live, s -> !s.getBoolean("phoneInput"));

            // Back on: must be kept.
            JSONObject on = client.remoteCommand("input.set", new JSONObject().put("phoneInput", true));
            String id = on.getString("confirmId");
            assertEquals(15, on.getInt("seconds"));
            awaitInput(live, s -> s.getBoolean("phoneInput") && pendingHas(s, id));

            client.remoteCommand("confirm.keep", new JSONObject().put("id", id));
            JSONObject kept = awaitInput(live, s -> !pendingHas(s, id));
            assertTrue(kept.getBoolean("phoneInput"));

            // Answering twice: the PC says it's no longer waiting.
            CompanionException again = assertThrows(CompanionException.class,
                    () -> client.remoteCommand("confirm.keep", new JSONObject().put("id", id)));
            assertEquals("not_pending", again.error);

            // Undo now: back to what it was.
            JSONObject risky = client.remoteCommand("input.set", new JSONObject().put("localInputWins", false));
            String undoId = risky.getString("confirmId");
            client.remoteCommand("confirm.revert", new JSONObject().put("id", undoId));
            JSONObject undone = awaitInput(live, s -> s.getBoolean("localInputWins") && !pendingHas(s, undoId));
            assertTrue(undone.getBoolean("localInputWins"));
        }
    }

    @Test
    void changeNobodyKeepsGoesBackByItself() throws Exception {
        try (LiveStream live = client.openLive()) {
            assertEquals(LiveEvent.SNAPSHOT, live.next().name);
            JSONObject risky = client.remoteCommand("input.set", new JSONObject().put("localInputWins", false));
            String id = risky.getString("confirmId");
            awaitInput(live, s -> !s.getBoolean("localInputWins"));

            // Nobody answers (the phone went away): the PC changes it back after 15 s on its own.
            long start = System.nanoTime();
            JSONObject back = awaitInput(live, s -> s.getBoolean("localInputWins") && !pendingHas(s, id), KEEP_WINDOW_MS + 10_000);
            assertTrue(back.getBoolean("localInputWins"));
            assertTrue(System.nanoTime() - start >= (KEEP_WINDOW_MS - 2_000) * 1_000_000L, "went back too early");
        }
    }

    @Test
    void resetFromThePhoneAndBackups() throws Exception {
        // "Never" is riskier (dark screens stay dark): kept, or a reset would undo it as never confirmed.
        JSONObject never = client.remoteCommand("input.set", new JSONObject().put("displayAutoRestoreMinutes", 0));
        client.remoteCommand("confirm.keep", new JSONObject().put("id", never.getString("confirmId")));
        client.remoteCommand("input.set", new JSONObject().put("overlayAllowed", false));
        JSONObject changed = client.remoteState().sections.getJSONObject("input");
        assertEquals(0, changed.getInt("displayAutoRestoreMinutes"));
        assertFalse(changed.getBoolean("overlayAllowed"));

        JSONObject reset = client.remoteCommand("settings.reset", new JSONObject().put("scope", "input"));
        assertFalse(reset.getBoolean("restart"), "the test host changes the files in place");
        JSONObject defaults = client.remoteState().sections.getJSONObject("input");
        assertEquals(60, defaults.getInt("displayAutoRestoreMinutes"));
        assertTrue(defaults.getBoolean("overlayAllowed"));
        assertTrue(defaults.getBoolean("phoneInput"));

        // The reset backed the old settings up first.
        JSONObject backups = client.remoteCommand("settings.backups", null);
        assertFalse(backups.getString("folder").isEmpty());
        JSONArray list = backups.getJSONArray("backups");
        assertTrue(list.length() > 0);
        JSONObject newest = list.getJSONObject(0);
        assertTrue(newest.getString("id").matches("[0-9]{8}-[0-9]{6}-[0-9]{3}"));
        assertTrue(newest.getString("reason").contains("reset"), newest.toString());

        // Restoring it brings the settings back.
        JSONObject restored = client.remoteCommand("settings.restore", new JSONObject().put("id", newest.getString("id")));
        assertFalse(restored.getBoolean("restart"));
        JSONObject back = client.remoteState().sections.getJSONObject("input");
        assertEquals(0, back.getInt("displayAutoRestoreMinutes"));
        assertFalse(back.getBoolean("overlayAllowed"));

        // Everything (pairing kept): this phone still works afterwards.
        JSONObject all = client.remoteCommand("settings.reset", new JSONObject().put("scope", "everything"));
        assertFalse(all.getBoolean("restart"));
        assertTrue(client.remoteCommand("ping", null).getBoolean("pong"));
        assertEquals(60, client.remoteState().sections.getJSONObject("input").getInt("displayAutoRestoreMinutes"));

        CompanionException unknown = assertThrows(CompanionException.class,
                () -> client.remoteCommand("settings.restore", new JSONObject().put("id", "20000101-000000-000")));
        assertEquals("unknown_backup", unknown.error);
        CompanionException bad = assertThrows(CompanionException.class,
                () -> client.remoteCommand("settings.restore", new JSONObject().put("id", "../devices")));
        assertEquals("invalid_args", bad.error);
        CompanionException badScope = assertThrows(CompanionException.class,
                () -> client.remoteCommand("settings.reset", new JSONObject().put("scope", "the-world")));
        assertEquals("invalid_args", badScope.error);
    }

    @Test
    void resetUndoesAChangeNobodyKept() throws Exception {
        JSONObject never = client.remoteCommand("input.set", new JSONObject().put("displayAutoRestoreMinutes", 0));
        assertFalse(never.isNull("confirmId"));
        client.remoteCommand("settings.reset", new JSONObject().put("scope", "input"));
        JSONObject input = client.remoteState().sections.getJSONObject("input");
        assertEquals(60, input.getInt("displayAutoRestoreMinutes"));
        assertEquals(0, input.getJSONArray("pending").length());
    }

    @Test
    void pcKnowsWhenThePhoneStreamsWithTheOnScreenController() throws Exception {
        try (LiveStream watcher = client.openLive()) {
            assertEquals(LiveEvent.SNAPSHOT, watcher.next().name);
            LiveStream stream = client.openLive(true, true);
            try {
                assertEquals(LiveEvent.SNAPSHOT, stream.next().name);
                awaitInput(watcher, s -> s.getInt("streaming") == 1 && s.getInt("overlayInUse") == 1);
            } finally {
                stream.close();
            }
            // The stream's connection is gone (disconnect, sleep, app killed): the PC knows at once.
            awaitInput(watcher, s -> s.getInt("streaming") == 0 && s.getInt("overlayInUse") == 0);
        }
    }

    // ---- Helpers ----

    private static boolean pendingHas(JSONObject section, String id) {
        JSONArray pending = section.optJSONArray("pending");
        for (int i = 0; pending != null && i < pending.length(); i++) {
            if (id.equals(pending.getJSONObject(i).getString("id"))) {
                return true;
            }
        }
        return false;
    }

    private static JSONObject awaitInput(LiveStream live, Predicate<JSONObject> condition) throws IOException {
        return awaitInput(live, condition, 10_000);
    }

    /** Reads live updates until the input section matches (keep-alives arrive every 2 s on the test host). */
    private static JSONObject awaitInput(LiveStream live, Predicate<JSONObject> condition, long timeoutMs) throws IOException {
        long deadline = System.nanoTime() + timeoutMs * 1_000_000L;
        while (System.nanoTime() < deadline) {
            LiveEvent event = live.next();
            if (event == null) {
                fail("the PC ended the live connection");
            }
            if (LiveEvent.STATE.equals(event.name) && "input".equals(event.section()) && event.value() != null
                    && condition.test(event.value())) {
                return event.value();
            }
        }
        fail("the input section didn't change as expected in time");
        return null;
    }
}
