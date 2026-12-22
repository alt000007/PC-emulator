package com.pocketpc.core;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;
import org.junit.jupiter.api.Test;

import java.util.HashSet;
import java.util.Set;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

class GameLayoutTest {

    /** A 20:9 phone held sideways (like a Redmi Note 14). */
    private static final float ASPECT = 20f / 9f;

    @Test
    void every_preset_survives_saving_and_loading_unchanged() throws JSONException {
        for (GameLayout preset : GamePresets.all()) {
            String saved = preset.toJson().toString();
            GameLayout loaded = GameLayout.fromJson(saved);
            assertEquals(saved, loaded.toJson().toString(), preset.id);
            assertEquals(preset.controls.size(), loaded.controls.size());
        }
    }

    @Test
    void presets_have_the_controls_they_promise() {
        GameLayout fps = GamePresets.get(GamePresets.FPS);
        assertTrue(hasType(fps, GameLayout.Type.JOYSTICK) && hasType(fps, GameLayout.Type.LOOK));
        assertTrue(hasKey(fps, "Space") && hasKey(fps, "LCtrl") && hasKey(fps, "R") && hasKey(fps, "E") && hasKey(fps, "MouseLeft"));

        GameLayout roblox = GamePresets.get(GamePresets.ROBLOX);
        GameLayout.Control look = first(roblox, GameLayout.Type.LOOK);
        assertEquals("MouseRight", look.dragButton.name); // camera drag
        assertFalse(first(roblox, GameLayout.Type.JOYSTICK).sprint); // Shift is shift lock in Roblox
        assertTrue(hasKey(roblox, "Space") && hasKey(roblox, "LShift") && hasKey(roblox, "WheelUp") && hasKey(roblox, "WheelDown"));

        assertEquals(GameLayout.Directions.ARROWS, first(GamePresets.get(GamePresets.PLATFORMER), GameLayout.Type.JOYSTICK).directions);

        GameLayout mouse = GamePresets.get(GamePresets.MOUSE);
        assertFalse(hasType(mouse, GameLayout.Type.JOYSTICK) || hasType(mouse, GameLayout.Type.LOOK));
        assertTrue(hasKey(mouse, "MouseLeft") && hasKey(mouse, "MouseRight"));

        GameLayout gamepad = GamePresets.get(GamePresets.GAMEPAD);
        assertTrue(gamepad.gamepad);
        assertTrue(gamepad.controls.isEmpty());
    }

    @Test
    void presets_fit_the_screen_and_leave_the_stream_buttons_free() {
        for (GameLayout preset : GamePresets.all()) {
            Set<String> ids = new HashSet<>();
            for (GameLayout.Control c : preset.controls) {
                assertTrue(ids.add(c.id), preset.id + ": duplicate id " + c.id);
                float halfW = c.type == GameLayout.Type.LOOK ? c.width / 2 : c.size / 2 / ASPECT;
                float halfH = c.type == GameLayout.Type.LOOK ? c.height / 2 : c.size / 2;
                assertTrue(c.x - halfW >= -0.001f && c.x + halfW <= 1.001f, preset.id + " " + c.face() + " off the side");
                assertTrue(c.y - halfH >= -0.001f && c.y + halfH <= 1.001f, preset.id + " " + c.face() + " off the top or bottom");
                // Exit, ⌨, 🎮, 🔒 and ☀ sit at the top, from the middle to the right (on a 16:9 phone almost to the
                // edge).
                boolean underToolbar = c.y - halfH < 0.12f && c.x + halfW > 0.30f;
                assertFalse(underToolbar, preset.id + " " + c.face() + " covers the stream's buttons");
            }
        }
    }

    @Test
    void a_shared_file_with_bad_values_is_fixed_not_rejected() throws JSONException {
        JSONObject file = new JSONObject()
                .put("name", "Mine")
                .put("opacity", 7)
                .put("controls", new JSONArray()
                        .put(new JSONObject().put("type", "button").put("x", -3).put("y", 2).put("size", 9)
                                .put("keys", new JSONArray().put("Space").put("NoSuchKey").put("space"))
                                .put("behavior", "wiggle").put("label", "a very long label for a button"))
                        .put(new JSONObject().put("type", "button").put("keys", new JSONArray().put("NoSuchKey")))
                        .put(new JSONObject().put("type", "laser"))
                        .put(new JSONObject().put("type", "joystick").put("deadZone", 5).put("sprint", true).put("sprintKey", "WheelUp"))
                        .put(new JSONObject().put("type", "look").put("sensitivity", 99).put("dragButton", "Space")));
        GameLayout l = GameLayout.fromJson(file);
        assertEquals(1f, l.opacity);
        assertEquals(3, l.controls.size()); // the keyless button and the unknown type are dropped

        GameLayout.Control b = l.controls.get(0);
        assertEquals(0f, b.x);
        assertEquals(1f, b.y);
        assertEquals(GameLayout.MAX_SIZE, b.size);
        assertEquals(1, b.keys.size()); // unknown and duplicate keys dropped
        assertEquals(GameLayout.Behavior.HOLD, b.behavior);
        assertEquals(GameLayout.MAX_LABEL, b.label.length());

        GameLayout.Control stick = l.controls.get(1);
        assertEquals(0.7f, stick.deadZone);
        assertEquals("LShift", stick.sprintKey.name); // the wheel can't be held
        assertTrue(stick.sprintAt > stick.deadZone);

        GameLayout.Control look = l.controls.get(2);
        assertEquals(GameLayout.MAX_SENSITIVITY, look.sensitivity);
        assertNull(look.dragButton); // only a mouse button can be held while dragging

        Set<String> ids = new HashSet<>();
        for (GameLayout.Control c : l.controls) {
            assertTrue(ids.add(c.id));
        }
    }

    @Test
    void too_many_controls_are_cut_and_non_layouts_are_refused() throws JSONException {
        JSONArray many = new JSONArray();
        for (int i = 0; i < 100; i++) {
            many.put(new JSONObject().put("type", "button").put("id", "same").put("keys", new JSONArray().put("E")));
        }
        GameLayout l = GameLayout.fromJson(new JSONObject().put("controls", many));
        assertEquals(GameLayout.MAX_CONTROLS, l.controls.size());
        assertEquals(GameLayout.MAX_CONTROLS, l.controls.stream().map(c -> c.id).distinct().count());

        assertThrows(JSONException.class, () -> GameLayout.fromJson("{\"hello\":1}"));
        assertThrows(JSONException.class, () -> GameLayout.fromJson("not json"));
    }

    @Test
    void key_names_are_stable_and_combos_read_well() {
        assertEquals(0x20, GameKeys.byName("space").code);
        assertEquals('E', GameKeys.byName("E").code);
        assertEquals(GameKeys.Kind.MOUSE, GameKeys.byName("MouseRight").kind);
        assertEquals(-1, GameKeys.byName("WheelDown").code);
        assertNull(GameKeys.byName("Laser"));
        assertEquals("Ctrl + C", GameKeys.describe(java.util.List.of(GameKeys.byName("LCtrl"), GameKeys.byName("C"))));
        assertEquals(GameKeys.MOD_CTRL | GameKeys.MOD_SHIFT,
                GameKeys.modifierBit(GameKeys.VK_LCONTROL) | GameKeys.modifierBit(GameKeys.VK_RSHIFT));
        Set<String> names = new HashSet<>();
        for (GameKeys.Key k : GameKeys.all()) {
            assertTrue(names.add(k.name.toLowerCase(java.util.Locale.ROOT)), "duplicate " + k.name);
        }
        assertTrue(GameKeys.all().size() > 80);
    }

    @Test
    void controls_memory_remembers_per_game_and_forgets_the_oldest() {
        ControlsMemory memory = new ControlsMemory();
        String roblox = ControlsMemory.foregroundKey("pc1", "RobloxPlayerBeta");
        String desktop = ControlsMemory.streamAppKey("pc1", 881448767, "Desktop");
        assertNull(memory.get(roblox));
        memory.remember(roblox, true, GamePresets.ROBLOX);
        memory.remember(desktop, false, null);
        assertEquals(roblox, ControlsMemory.foregroundKey("pc1", "robloxplayerbeta")); // letter case doesn't matter

        ControlsMemory loaded = ControlsMemory.fromJson(memory.toJson());
        assertTrue(loaded.get(roblox).on);
        assertEquals(GamePresets.ROBLOX, loaded.get(roblox).layoutId);
        assertFalse(loaded.get(desktop).on);
        assertNull(loaded.get(desktop).layoutId);

        loaded.forgetLayout(GamePresets.ROBLOX);
        assertTrue(loaded.get(roblox).on);
        assertNull(loaded.get(roblox).layoutId);
        loaded.turnAllOff();
        assertFalse(loaded.get(roblox).on);

        for (int i = 0; i < ControlsMemory.MAX_APPS + 50; i++) {
            memory.remember("app" + i, true, null);
        }
        assertEquals(ControlsMemory.MAX_APPS, memory.size());
        assertNull(memory.get(roblox)); // the oldest went first
        assertNotNull(memory.get("app" + (ControlsMemory.MAX_APPS + 49)));

        assertEquals(0, ControlsMemory.fromJson("garbage").size());
        assertEquals(0, ControlsMemory.fromJson(null).size());
    }

    // ---- Portrait ----

    /** A 20:9 phone held upright: its height over its width. */
    private static final float TALL = 20f / 9f;

    @Test
    void without_a_portrait_version_every_preset_fits_an_upright_phone_below_the_picture() {
        for (GameLayout preset : GamePresets.all()) {
            GameLayout shown = preset.forScreen(true, TALL);
            assertEquals(preset.controls.size(), shown.controls.size(), preset.id);
            Set<String> ids = new HashSet<>();
            for (GameLayout.Control c : shown.controls) {
                assertTrue(ids.add(c.id), preset.id + ": duplicate id " + c.id);
                // Upright, a size (a fraction of the height) is size * TALL of the width.
                float halfW = c.type == GameLayout.Type.LOOK ? c.width / 2 : c.size * TALL / 2;
                float halfH = c.type == GameLayout.Type.LOOK ? c.height / 2 : c.size / 2;
                String what = preset.id + " " + c.face() + " (" + c.x + ", " + c.y + ")";
                assertTrue(c.x - halfW >= -0.001f && c.x + halfW <= 1.001f, what + " off the side");
                assertTrue(c.y + halfH <= 1.001f, what + " off the bottom");
                // The picture is at the top (about the top third with the quick buttons): the controls stay below it.
                assertTrue(c.y - halfH >= 1f - GameLayout.PORTRAIT_BOX_MAX - 0.001f, what + " covers the picture");
                if (c.type != GameLayout.Type.LOOK) {
                    float px = c.size * 2400; // on a 1080 x 2400 phone
                    assertTrue(px >= 100 && px <= 1080, what + " is " + px + " px");
                }
            }
        }
    }

    @Test
    void the_fallback_keeps_left_and_right_and_top_and_bottom() {
        GameLayout fps = GamePresets.get(GamePresets.FPS);
        GameLayout shown = fps.forScreen(true, TALL);
        GameLayout.Control stick = first(fps, GameLayout.Type.JOYSTICK);
        GameLayout.Control tallStick = shown.control(stick.id);
        assertTrue(tallStick.x < 0.5f, "the stick stays on the left");
        GameLayout.Control look = first(fps, GameLayout.Type.LOOK);
        GameLayout.Control tallLook = shown.control(look.id);
        assertTrue(tallLook.x > 0.5f, "the look area stays on the right");
        assertTrue(tallLook.height < look.height, "and fits in the bottom part");
        assertFalse(fps.hasPortrait(), "showing it changes nothing saved");
    }

    @Test
    void a_wide_screen_shows_the_landscape_controls_unchanged() throws JSONException {
        GameLayout fps = GamePresets.get(GamePresets.FPS);
        fps.portrait = new java.util.ArrayList<>();
        GameLayout shown = fps.forScreen(false, 1f / TALL);
        GameLayout plain = GamePresets.get(GamePresets.FPS);
        assertEquals(plain.toJson().toString(), shown.toJson().toString());
    }

    @Test
    void a_portrait_version_is_saved_separately_and_used_upright() throws JSONException {
        GameLayout fps = GamePresets.get(GamePresets.FPS);
        // Edited upright: one button moved to the very top left.
        GameLayout tall = fps.forScreen(true, TALL);
        tall.controls.get(0).x = 0.1f;
        tall.controls.get(0).y = 0.6f;
        tall.opacity = 0.9f;
        GameLayout saved = fps.withEdited(tall, true);
        assertTrue(saved.hasPortrait());
        assertEquals(0.9f, saved.opacity);
        assertEquals(fps.controls.get(0).x, saved.controls.get(0).x, "the landscape version is kept as it was");

        GameLayout loaded = GameLayout.fromJson(saved.toJson().toString());
        assertTrue(loaded.hasPortrait());
        GameLayout upright = loaded.forScreen(true, TALL);
        assertEquals(0.1f, upright.controls.get(0).x, 0.001f);
        assertEquals(0.6f, upright.controls.get(0).y, 0.001f);
        GameLayout sideways = loaded.forScreen(false, 1f / TALL);
        assertEquals(fps.controls.get(0).x, sideways.controls.get(0).x, 0.001f);

        // Edited sideways later: the portrait version stays.
        sideways.controls.get(0).x = 0.33f;
        GameLayout again = loaded.withEdited(sideways, false);
        assertTrue(again.hasPortrait());
        assertEquals(0.33f, again.controls.get(0).x, 0.001f);
        assertEquals(0.1f, again.portrait.get(0).x, 0.001f);

        again.clearPortrait();
        assertFalse(GameLayout.fromJson(again.toJson()).hasPortrait());
    }

    @Test
    void a_layout_from_before_portrait_versions_still_loads() throws JSONException {
        JSONObject old = GamePresets.get(GamePresets.MOUSE).toJson();
        old.remove("portrait");
        GameLayout l = GameLayout.fromJson(old);
        assertFalse(l.hasPortrait());
        assertEquals(l.controls.size(), l.forScreen(true, TALL).controls.size());
        // The gamepad layout is Moonlight's controller: no controls to place either way.
        assertTrue(GamePresets.get(GamePresets.GAMEPAD).forScreen(true, TALL).controls.isEmpty());
    }

    private static boolean hasType(GameLayout l, GameLayout.Type type) {
        return l.controls.stream().anyMatch(c -> c.type == type);
    }

    private static boolean hasKey(GameLayout l, String key) {
        return l.controls.stream().anyMatch(c -> c.keys.stream().anyMatch(k -> k.name.equals(key)));
    }

    private static GameLayout.Control first(GameLayout l, GameLayout.Type type) {
        return l.controls.stream().filter(c -> c.type == type).findFirst().orElseThrow();
    }
}
