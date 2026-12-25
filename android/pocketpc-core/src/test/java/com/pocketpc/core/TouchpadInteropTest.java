package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;
import static org.junit.jupiter.api.Assertions.fail;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.concurrent.CopyOnWriteArrayList;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.function.Predicate;

import org.json.JSONArray;
import org.json.JSONObject;
import org.junit.jupiter.api.AfterEach;
import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable;

/**
 * The touchpad between this Java client and the real C# companion (pc/tools/PocketPC.TestHost), whose mouse and
 * keyboard are a recorder: moves, every click, drag, scroll, keys and text arrive; nothing stays held when the phone
 * drops off mid-drag; the PC explains when input is blocked (an administrator window, the secure desktop); and the
 * person at the PC (real input wins, the emergency hotkey) still beats the phone. CI starts the host; the real
 * Windows SendInput path is checked separately on Windows CI (PocketPC.Companion --test-touchpad).
 */
@EnabledIfEnvironmentVariable(named = "POCKETPC_TESTHOST_URI_FILE", matches = ".+")
class TouchpadInteropTest {
    private CompanionClient client;

    @BeforeEach
    void pair() throws Exception {
        Path file = Path.of(System.getenv("POCKETPC_TESTHOST_URI_FILE"));
        PairingUri uri = PairingUri.parse(new String(Files.readAllBytes(file), StandardCharsets.UTF_8).trim());
        assertNotNull(uri, "test host wrote an invalid pairing link");
        client = CompanionClient.connectFirstReachable(new TestIdentity("Interop touchpad phone"), uri.hosts, uri.port, uri.serverFingerprint);
        TestPasskey.pairAndRegister(client, uri, "Touchpad phone");
        pc(new JSONObject().put("clear", true).put("block", "none"));
    }

    @AfterEach
    void cleanUp() throws Exception {
        try {
            pc(new JSONObject().put("block", "none"));
            client.remoteCommand("settings.reset", new JSONObject().put("scope", "input"));
        } finally {
            client.unpair();
        }
    }

    @Test
    void movesClicksDragsScrollsAndTypes() throws Exception {
        Recorder events = new Recorder();
        try (TouchpadConnection pad = client.openTouchpad(events, true)) {
            assertTrue(events.hello.await(5, TimeUnit.SECONDS), "no hello from the PC");
            assertTrue(events.width > 0 && events.height > 0);
            events.awaitStatus(s -> s.reaching);

            // Absolute mode: the middle of the phone is the middle of the PC's screen.
            pad.moveTo(0.5, 0.5);
            int w = events.width;
            int h = events.height;
            JSONObject middle = awaitPc(s -> Math.abs(s.getInt("x") - (w - 1) / 2) <= 1 && Math.abs(s.getInt("y") - (h - 1) / 2) <= 1);

            // Relative moves add up (several touch events merged into one message are fine).
            pad.move(30, -10);
            pad.move(10, -10);
            int x0 = middle.getInt("x");
            int y0 = middle.getInt("y");
            awaitPc(s -> s.getInt("x") == x0 + 40 && s.getInt("y") == y0 - 20);

            // Tap = left, two-finger tap = right, three-finger tap = middle, double tap = double click.
            pad.click(TouchpadConnection.Button.LEFT, 1);
            pad.click(TouchpadConnection.Button.RIGHT, 1);
            pad.click(TouchpadConnection.Button.MIDDLE, 1);
            pad.click(TouchpadConnection.Button.LEFT, 2);
            awaitPc(s -> count(s, "left down") == 3 && count(s, "left up") == 3
                    && count(s, "right down") == 1 && count(s, "right up") == 1
                    && count(s, "middle down") == 1 && count(s, "middle up") == 1);

            // Drag: hold, move, let go.
            pad.button(TouchpadConnection.Button.LEFT, true);
            assertTrue(pad.isHeld(TouchpadConnection.Button.LEFT));
            pad.move(50, 0);
            awaitPc(s -> held(s, "left") && s.getInt("x") == x0 + 90);
            pad.button(TouchpadConnection.Button.LEFT, false);
            awaitPc(s -> s.getJSONArray("heldButtons").length() == 0 && count(s, "left up") == 4);

            // Two-finger scroll, both directions.
            pad.scroll(-240, 120);
            awaitPc(s -> s.getInt("wheelVertical") == -240 && s.getInt("wheelHorizontal") == 120);

            // Keys, shortcuts and text.
            pad.key("enter");
            pad.key("alt+tab");
            pad.text("hi");
            awaitPc(s -> count(s, "key 0D down") == 1 && count(s, "key 0D up") == 1
                    && count(s, "key 12 down") == 1 && count(s, "key 12 up") == 1
                    && "hi".equals(s.getString("typed")) && s.getInt("heldKeys") == 0);

            // Ctrl+Alt+Del can't be sent by any app: the PC says so instead of pressing a part of it.
            pad.key("ctrl+alt+del");
            events.awaitError("ctrl_alt_del");

            // Debug mode: a timed trace for each event, and the delay measured by pings.
            events.awaitTrace();
            long deadline = System.nanoTime() + 5_000_000_000L;
            while (pad.latencyMs() < 0 && System.nanoTime() < deadline) {
                Thread.sleep(50);
            }
            assertTrue(pad.latencyMs() >= 0, "no ping answer");
            assertTrue(pad.bytesSent() > 0 && pad.bytesReceived() > 0);
        }
        JSONObject after = awaitPc(s -> s.getInt("touchpadOpen") == 0);
        assertEquals(0, after.getJSONArray("heldButtons").length());
        assertNull(events.awaitClosed(), "closed here, so no error reason");
    }

    @Test
    void onMobileDataTheSaverStillMovesClicksAndKeepsTheConnectionAlive() throws Exception {
        Recorder events = new Recorder();
        try (TouchpadConnection pad = client.openTouchpad(events, false)) {
            pad.setDataSaver(true); // movement merged over longer, slower pings
            assertTrue(events.hello.await(5, TimeUnit.SECONDS), "no hello from the PC");
            events.awaitStatus(s -> s.reaching);
            // Start away from the screen's edges, so nothing is clamped.
            pad.moveTo(0.25, 0.25);
            int w = events.width;
            int h = events.height;
            JSONObject start = awaitPc(s -> Math.abs(s.getInt("x") - (w - 1) / 4) <= 1 && Math.abs(s.getInt("y") - (h - 1) / 4) <= 1);
            int x0 = start.getInt("x");
            int y0 = start.getInt("y");
            // A swipe: 40 touch events in about 200 ms, merged into a few messages, adding up to the same movement.
            for (int i = 0; i < 40; i++) {
                pad.move(1, 1);
                Thread.sleep(5);
            }
            awaitPc(s -> s.getInt("x") == x0 + 40 && s.getInt("y") == y0 + 40);
            pad.click(TouchpadConnection.Button.LEFT, 1);
            awaitPc(s -> count(s, "left down") == 1 && count(s, "left up") == 1);
            long deadline = System.nanoTime() + 5_000_000_000L;
            while (pad.latencyMs() < 0 && System.nanoTime() < deadline) {
                Thread.sleep(50);
            }
            assertTrue(pad.latencyMs() >= 0, "the slower ping still keeps the connection alive and measured");
        }
        awaitPc(s -> s.getInt("touchpadOpen") == 0);
    }

    private static StickyModifiers.Active with(boolean locked, StickyModifiers.Modifier... modifiers) {
        return new StickyModifiers.Active(List.of(modifiers), locked);
    }

    @Test
    void stickyModifiersApplyToKeysClicksAndScrollingAndNeverStay() throws Exception {
        Recorder events = new Recorder();
        TouchpadConnection pad = client.openTouchpad(events, false);
        try {
            events.awaitStatus(s -> s.reaching);
            assertTrue(pad.supports("modifiers") && pad.supports("char") && pad.supports("nudge"));

            pad.character("z", with(false, StickyModifiers.Modifier.CTRL)); // Ctrl on, "z" on the phone's keyboard
            awaitPc(s -> inOrder(s, "key 11 down", "key 5A down", "key 5A up", "key 11 up") && s.getInt("heldKeys") == 0);
            assertEquals("", pc(new JSONObject()).getString("typed"), "a shortcut, not the letter");

            pc(new JSONObject().put("clear", true));
            pad.click(TouchpadConnection.Button.LEFT, 1, with(false, StickyModifiers.Modifier.CTRL, StickyModifiers.Modifier.SHIFT));
            awaitPc(s -> inOrder(s, "key 11 down", "left down", "left up", "key 11 up") && s.getInt("heldKeys") == 0);

            // Locked: held between two scrolls, and let go of by itself soon after.
            pc(new JSONObject().put("clear", true));
            pad.scroll(120, 0, with(true, StickyModifiers.Modifier.CTRL));
            pad.scroll(120, 0, with(true, StickyModifiers.Modifier.CTRL));
            awaitPc(s -> s.getInt("wheelVertical") == 240 && count(s, "key 11 down") == 1);
            awaitPc(s -> s.getInt("heldKeys") == 0 && count(s, "key 11 up") == 1);

            // Shift+drag, then the phone's network is gone.
            pad.button(TouchpadConnection.Button.LEFT, true, with(true, StickyModifiers.Modifier.SHIFT));
            awaitPc(s -> held(s, "left") && s.getInt("heldKeys") == 1);
        } finally {
            pad.abort();
        }
        JSONObject after = awaitPc(s -> s.getInt("touchpadOpen") == 0, 15_000);
        assertEquals(0, after.getInt("heldKeys"));
        assertEquals(0, after.getJSONArray("heldButtons").length());
    }

    @Test
    void closingThePanelLetsGoOfALockedModifierAtOnce() throws Exception {
        Recorder events = new Recorder();
        try (TouchpadConnection pad = client.openTouchpad(events, false)) {
            events.awaitStatus(s -> s.reaching);
            pad.key("tab", with(true, StickyModifiers.Modifier.ALT));
            awaitPc(s -> s.getInt("heldKeys") == 1);
            pad.releaseAll();
            awaitPc(s -> s.getInt("heldKeys") == 0, 1_000);
        }
    }

    @Test
    void nudgesAreExactAndAccentsArrive() throws Exception {
        Recorder events = new Recorder();
        try (TouchpadConnection pad = client.openTouchpad(events, false)) {
            events.awaitStatus(s -> s.reaching);
            pad.moveTo(0.5, 0.5);
            JSONObject at = awaitPc(s -> s.getInt("x") > 100);
            int x = at.getInt("x");
            int y = at.getInt("y");
            pad.nudge(1, 0);
            pad.nudge(0, -1);
            pad.nudge(1, 0);
            awaitPc(s -> s.getInt("x") == x + 2 && s.getInt("y") == y - 1);
            String sentence = LiveText.clean("Perché no? È già lunedì: più tardi andrò in città.");
            pad.text(sentence);
            awaitPc(s -> sentence.equals(s.getString("typed")));
        }
    }

    @Test
    void theShortcutSetFollowsTheProgramInFrontAndDesktopHelpersWork() throws Exception {
        client.remoteCommand("test.desktop", new JSONObject().put("app", "chrome").put("name", "Google Chrome"));
        Recorder events = new Recorder();
        ShortcutLibrary library = new ShortcutLibrary();
        try (TouchpadConnection pad = client.openTouchpad(events, false)) {
            events.awaitStatus(s -> s.reaching);
            events.awaitApp("chrome");
            assertTrue(pad.supports("app"));
            assertEquals("browser", library.setFor(events.app).id);
            client.remoteCommand("test.desktop", new JSONObject().put("app", "obs64").put("name", "OBS Studio"));
            events.awaitApp("obs64");
            assertEquals("obs", library.setFor(events.app).id);

            // Clipboard, both ways.
            client.remoteCommand("clipboard.set", new JSONObject().put("text", "così è"));
            assertEquals("così è", client.remoteCommand("test.desktop", null).getString("clipboard"));
            client.remoteCommand("test.desktop", new JSONObject().put("clipboard", "from the PC"));
            assertEquals("from the PC", client.remoteCommand("clipboard.get", null).getString("text"));

            // App switcher.
            JSONArray windows = client.remoteCommand("windows.list", null).getJSONArray("windows");
            String notepad = null;
            for (int i = 0; i < windows.length(); i++) {
                if ("notepad".equals(windows.getJSONObject(i).getString("app"))) {
                    notepad = windows.getJSONObject(i).getString("id");
                }
            }
            assertNotNull(notepad);
            client.remoteCommand("windows.activate", new JSONObject().put("id", notepad));
            windows = client.remoteCommand("windows.list", null).getJSONArray("windows");
            for (int i = 0; i < windows.length(); i++) {
                JSONObject w = windows.getJSONObject(i);
                assertEquals("notepad".equals(w.getString("app")), w.getBoolean("inFront"));
            }
        }
    }

    @Test
    void noStuckButtonWhenThePhoneDropsOffMidDrag() throws Exception {
        Recorder events = new Recorder();
        TouchpadConnection pad = client.openTouchpad(events, false);
        try {
            events.awaitStatus(s -> s.reaching);
            pad.button(TouchpadConnection.Button.LEFT, true);
            pad.move(25, 10);
            awaitPc(s -> held(s, "left"));
        } finally {
            // Mobile data gone, phone in a pocket: no goodbye, no button-up from the phone.
            pad.abort();
        }
        JSONObject after = awaitPc(s -> s.getInt("touchpadOpen") == 0, 15_000);
        assertEquals(0, after.getJSONArray("heldButtons").length());
        JSONArray log = after.getJSONArray("events");
        assertEquals("left up", log.getString(log.length() - 1));
    }

    @Test
    void thePcExplainsWhenInputIsBlocked() throws Exception {
        pc(new JSONObject().put("block", "admin_window"));
        Recorder events = new Recorder();
        try (TouchpadConnection pad = client.openTouchpad(events, false)) {
            Status blocked = events.awaitStatus(s -> !s.reaching);
            assertEquals("admin_window", blocked.reason);
            assertEquals("Task Manager (test)", blocked.window);
            assertFalse(pad.reaching());
            assertEquals("admin_window", pad.blockedReason());

            // Nothing is pressed into the administrator window.
            pad.click(TouchpadConnection.Button.LEFT, 1);
            Thread.sleep(300);
            assertEquals(0, count(pc(new JSONObject()), "left down"));

            pc(new JSONObject().put("block", "secure_desktop"));
            assertEquals("secure_desktop", events.awaitStatus(s -> !s.reaching && "secure_desktop".equals(s.reason)).reason);

            pc(new JSONObject().put("block", "none"));
            events.awaitStatus(s -> s.reaching);
            pad.click(TouchpadConnection.Button.LEFT, 1);
            awaitPc(s -> count(s, "left down") == 1 && count(s, "left up") == 1);
        }
    }

    @Test
    void realInputAndTheEmergencyHotkeyStillWinDuringRemoteControl() throws Exception {
        Recorder events = new Recorder();
        try (TouchpadConnection pad = client.openTouchpad(events, false)) {
            events.awaitStatus(s -> s.reaching);
            pad.button(TouchpadConnection.Button.LEFT, true);
            awaitPc(s -> held(s, "left"));

            // Someone moves the PC's real mouse: the phone pauses and its held button is let go.
            assertTrue(client.remoteCommand("test.realInput", null).getBoolean("reported"), "the PC isn't watching its own input");
            assertEquals("local_input", events.awaitStatus(s -> !s.reaching).reason);
            awaitPc(s -> s.getJSONArray("heldButtons").length() == 0);
            assertFalse(pad.isHeld(TouchpadConnection.Button.LEFT));

            // A few quiet seconds later the phone may go on.
            events.awaitStatus(s -> s.reaching, 10_000);
            pad.button(TouchpadConnection.Button.LEFT, true);
            awaitPc(s -> held(s, "left"));

            // Ctrl+Alt+Shift+P: phone input off, everything let go.
            client.remoteCommand("test.emergency", null);
            assertEquals("phone_input_off", events.awaitStatus(s -> !s.reaching && "phone_input_off".equals(s.reason)).reason);
            awaitPc(s -> s.getJSONArray("heldButtons").length() == 0);
            pad.click(TouchpadConnection.Button.RIGHT, 1);
            Thread.sleep(300);
            assertEquals(0, count(pc(new JSONObject()), "right down"));
        }
    }

    // ---- Helpers ----

    private JSONObject pc(JSONObject args) throws IOException, CompanionException {
        return client.remoteCommand("test.input", args);
    }

    private JSONObject awaitPc(Predicate<JSONObject> condition) throws Exception {
        return awaitPc(condition, 5_000);
    }

    /** Asks the test host what its recorder holds until the condition is met. */
    private JSONObject awaitPc(Predicate<JSONObject> condition, long timeoutMs) throws Exception {
        long deadline = System.nanoTime() + timeoutMs * 1_000_000L;
        JSONObject last = null;
        while (System.nanoTime() < deadline) {
            last = pc(new JSONObject());
            if (condition.test(last)) {
                return last;
            }
            Thread.sleep(40);
        }
        fail("the PC's input didn't get there in time; last: " + last);
        return null;
    }

    /** Whether these events are in the PC's log in this order (others may be between them). */
    private static boolean inOrder(JSONObject state, String... wanted) {
        JSONArray log = state.getJSONArray("events");
        int next = 0;
        for (int i = 0; i < log.length() && next < wanted.length; i++) {
            if (wanted[next].equals(log.getString(i))) {
                next++;
            }
        }
        return next == wanted.length;
    }

    private static int count(JSONObject state, String event) {
        JSONArray events = state.getJSONArray("events");
        int n = 0;
        for (int i = 0; i < events.length(); i++) {
            if (event.equals(events.getString(i))) {
                n++;
            }
        }
        return n;
    }

    private static boolean held(JSONObject state, String button) {
        JSONArray held = state.getJSONArray("heldButtons");
        for (int i = 0; i < held.length(); i++) {
            if (button.equals(held.getString(i))) {
                return true;
            }
        }
        return false;
    }

    private static final class Status {
        final boolean reaching;
        final String reason;
        final String window;

        Status(boolean reaching, String reason, String window) {
            this.reaching = reaching;
            this.reason = reason;
            this.window = window;
        }

        @Override
        public String toString() {
            return reaching ? "reaching" : "blocked: " + reason + (window != null ? " (" + window + ")" : "");
        }
    }

    /** Records what the PC says, for the test thread to wait on. */
    private static final class Recorder implements TouchpadConnection.Listener {
        volatile String app;

        @Override
        public void onApp(String app, String name) {
            this.app = app;
        }

        void awaitApp(String wanted) throws InterruptedException {
            long deadline = System.nanoTime() + 5_000_000_000L;
            while (!wanted.equals(app) && System.nanoTime() < deadline) {
                Thread.sleep(20);
            }
            assertEquals(wanted, app);
        }

        final CountDownLatch hello = new CountDownLatch(1);
        final List<Status> statuses = new CopyOnWriteArrayList<>();
        final List<String> errors = new CopyOnWriteArrayList<>();
        final List<JSONObject> traces = new CopyOnWriteArrayList<>();
        final List<String> closedReason = new CopyOnWriteArrayList<>();
        volatile int width;
        volatile int height;

        @Override
        public void onHello(int screenWidth, int screenHeight, boolean elevated) {
            width = screenWidth;
            height = screenHeight;
            hello.countDown();
        }

        @Override
        public void onStatus(boolean reaching, String reason, String window, long injected) {
            statuses.add(new Status(reaching, reason, window));
        }

        @Override
        public void onError(String error, String detail) {
            errors.add(error);
        }

        @Override
        public void onTrace(JSONObject trace) {
            traces.add(trace);
        }

        @Override
        public void onClosed(String reason) {
            closedReason.add(reason);
        }

        Status awaitStatus(Predicate<Status> condition) throws InterruptedException {
            return awaitStatus(condition, 5_000);
        }

        /** The newest status if it matches, or the next one that does. */
        Status awaitStatus(Predicate<Status> condition, long timeoutMs) throws InterruptedException {
            long deadline = System.nanoTime() + timeoutMs * 1_000_000L;
            while (System.nanoTime() < deadline) {
                if (!statuses.isEmpty()) {
                    Status latest = statuses.get(statuses.size() - 1);
                    if (condition.test(latest)) {
                        return latest;
                    }
                }
                Thread.sleep(20);
            }
            fail("the PC didn't send the expected status; got " + statuses);
            return null;
        }

        void awaitError(String error) throws InterruptedException {
            long deadline = System.nanoTime() + 5_000_000_000L;
            while (!errors.contains(error) && System.nanoTime() < deadline) {
                Thread.sleep(20);
            }
            assertTrue(errors.contains(error), "expected error " + error + ", got " + errors);
        }

        String awaitClosed() throws InterruptedException {
            long deadline = System.nanoTime() + 5_000_000_000L;
            while (closedReason.isEmpty() && System.nanoTime() < deadline) {
                Thread.sleep(20);
            }
            assertEquals(1, closedReason.size(), "onClosed must come exactly once");
            return closedReason.get(0);
        }

        void awaitTrace() throws InterruptedException {
            long deadline = System.nanoTime() + 5_000_000_000L;
            while (System.nanoTime() < deadline) {
                for (JSONObject trace : traces) {
                    // Each step: when the PC received it and finished it, the result, and the whole trip from the phone.
                    if (trace.has("rx") && trace.has("done") && trace.has("type") && trace.has("result")
                            && trace.optLong("roundTripMs", -1) >= 0) {
                        return;
                    }
                }
                Thread.sleep(20);
            }
            fail("no debug trace from the PC; got " + traces);
        }
    }
}
