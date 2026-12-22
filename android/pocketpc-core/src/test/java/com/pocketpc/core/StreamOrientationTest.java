package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import org.junit.jupiter.api.Test;

/** The Orientation button: the cycle, locked modes staying locked, and the memory per game and for the desktop. */
class StreamOrientationTest {
    // Android's ActivityInfo values the app's own turning uses.
    private static final int UNSPECIFIED = -1;
    private static final int SENSOR = 4;
    private static final int SENSOR_LANDSCAPE = 6;
    private static final int USER_LANDSCAPE = 11;
    private static final int[] APP_CHOICES = {UNSPECIFIED, SENSOR, SENSOR_LANDSCAPE, USER_LANDSCAPE,
        StreamOrientation.ANDROID_PORTRAIT, StreamOrientation.ANDROID_LANDSCAPE};

    @Test
    void theButtonCyclesAutoLandscapePortrait() {
        StreamOrientation.Mode m = StreamOrientation.Mode.AUTO;
        m = m.next();
        assertEquals(StreamOrientation.Mode.LANDSCAPE, m);
        m = m.next();
        assertEquals(StreamOrientation.Mode.PORTRAIT, m);
        m = m.next();
        assertEquals(StreamOrientation.Mode.AUTO, m);
        assertFalse(StreamOrientation.Mode.AUTO.isLocked());
        assertTrue(StreamOrientation.Mode.LANDSCAPE.isLocked());
        assertTrue(StreamOrientation.Mode.PORTRAIT.isLocked());
    }

    @Test
    void lockedModesStayLockedWhateverTheSensorOrTheAppWants() {
        // Turning the phone makes the app ask again with whatever its own logic picks (it may follow the sensor):
        // a locked mode answers the same fixed orientation every time.
        for (int appChoice : APP_CHOICES) {
            assertEquals(StreamOrientation.ANDROID_LANDSCAPE, StreamOrientation.Mode.LANDSCAPE.request(appChoice));
            assertEquals(StreamOrientation.ANDROID_PORTRAIT, StreamOrientation.Mode.PORTRAIT.request(appChoice));
            assertEquals(appChoice, StreamOrientation.Mode.AUTO.request(appChoice), "Auto is the app's own choice");
        }
    }

    @Test
    void modeNamesAreStable() {
        for (StreamOrientation.Mode m : StreamOrientation.Mode.values()) {
            assertEquals(m, StreamOrientation.Mode.parse(m.value()));
        }
        assertNull(StreamOrientation.Mode.parse("sideways"));
        assertNull(StreamOrientation.Mode.parse(null));
    }

    @Test
    void theDesktopHasOneMemoryForEveryPc() {
        assertEquals(StreamOrientation.DESKTOP_KEY, StreamOrientation.key("pc1", "explorer", 5, "Steam"));
        assertEquals(StreamOrientation.DESKTOP_KEY, StreamOrientation.key("pc2", "Explorer", 5, "Steam"));
        // Before the PC says what's in front: the stream's Desktop app is the desktop.
        assertEquals(StreamOrientation.DESKTOP_KEY, StreamOrientation.key("pc1", null, 881448767, "Desktop"));
        assertEquals(StreamOrientation.DESKTOP_KEY, StreamOrientation.key("pc1", "", 881448767, "desktop"));
        // A game in front, or another stream app.
        assertEquals(ControlsMemory.foregroundKey("pc1", "robloxplayerbeta"),
                StreamOrientation.key("pc1", "RobloxPlayerBeta", 881448767, "Desktop"));
        assertEquals(ControlsMemory.streamAppKey("pc1", 5, "Steam"), StreamOrientation.key("pc1", null, 5, "Steam"));
    }

    @Test
    void choicesAreRememberedPerGameAndForTheDesktop() {
        StreamOrientation memory = new StreamOrientation();
        String roblox = StreamOrientation.key("pc1", "robloxplayerbeta", 1, "Desktop");
        String desktop = StreamOrientation.key("pc1", "explorer", 1, "Desktop");
        assertNull(memory.remembered(roblox), "nothing remembered: keeps what is in use");
        assertEquals(StreamOrientation.Mode.AUTO, memory.startMode(roblox), "a stream starts on Auto");

        memory.remember(roblox, StreamOrientation.Mode.LANDSCAPE);
        memory.remember(desktop, StreamOrientation.Mode.PORTRAIT);
        StreamOrientation loaded = StreamOrientation.fromJson(memory.toJson());
        assertEquals(StreamOrientation.Mode.LANDSCAPE, loaded.remembered(roblox));
        assertEquals(StreamOrientation.Mode.PORTRAIT, loaded.startMode(StreamOrientation.key("pc9", null, 3, "Desktop")),
                "the desktop's choice is the same on every PC");

        loaded.remember(roblox, StreamOrientation.Mode.AUTO);
        assertEquals(StreamOrientation.Mode.AUTO, loaded.remembered(roblox), "Auto is remembered too");
    }

    @Test
    void theOldestGamesAreForgottenButNeverTheDesktop() {
        StreamOrientation memory = new StreamOrientation();
        memory.remember(StreamOrientation.DESKTOP_KEY, StreamOrientation.Mode.PORTRAIT);
        memory.remember("fg:pc1:first", StreamOrientation.Mode.LANDSCAPE);
        for (int i = 0; i < StreamOrientation.MAX_APPS + 30; i++) {
            memory.remember("fg:pc1:game" + i, StreamOrientation.Mode.LANDSCAPE);
        }
        assertEquals(StreamOrientation.MAX_APPS + 1, memory.size());
        assertNull(memory.remembered("fg:pc1:first"));
        assertEquals(StreamOrientation.Mode.PORTRAIT, memory.remembered(StreamOrientation.DESKTOP_KEY));
        assertEquals(StreamOrientation.Mode.LANDSCAPE, memory.remembered("fg:pc1:game" + (StreamOrientation.MAX_APPS + 29)));

        assertEquals(0, StreamOrientation.fromJson("garbage").size());
        assertEquals(0, StreamOrientation.fromJson(null).size());
        assertEquals(0, StreamOrientation.fromJson("{\"desktop\":\"upside-down\"}").size());
    }
}
