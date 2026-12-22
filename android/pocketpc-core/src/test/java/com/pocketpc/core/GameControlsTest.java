package com.pocketpc.core;

import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;

import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

class GameControlsTest {

    /** Stands in for the stream and its input gate: records what's sent and what the PC holds. */
    static final class FakeOutput implements GameControls.Output {
        boolean mayPress = true;
        final Set<Integer> keys = new LinkedHashSet<>();
        final Set<Integer> buttons = new LinkedHashSet<>();
        final List<String> log = new ArrayList<>();
        int moveX;
        int moveY;
        int scrolled;
        int keyboards;

        @Override
        public boolean mayPress() {
            return mayPress;
        }

        @Override
        public boolean isKeyHeld(int vk) {
            return keys.contains(vk);
        }

        @Override
        public boolean isMouseHeld(int button) {
            return buttons.contains(button);
        }

        @Override
        public void keyDown(int vk, int modifiers) {
            keys.add(vk);
            log.add("down " + name(vk) + " mods " + modifiers);
        }

        @Override
        public void keyUp(int vk, int modifiers) {
            keys.remove(vk);
            log.add("up " + name(vk) + " mods " + modifiers);
        }

        @Override
        public void mouseDown(int button) {
            buttons.add(button);
            log.add("mouse down " + button);
        }

        @Override
        public void mouseUp(int button) {
            buttons.remove(button);
            log.add("mouse up " + button);
        }

        @Override
        public void mouseMove(int dx, int dy) {
            moveX += dx;
            moveY += dy;
            log.add("move " + dx + "," + dy);
        }

        @Override
        public void scroll(int notches) {
            scrolled += notches;
            log.add("scroll " + notches);
        }

        @Override
        public void openKeyboard() {
            keyboards++;
        }

        /** The input gate lets go of everything (a pause, or the phone idle). */
        void gateLetsGo() {
            keys.clear();
            buttons.clear();
        }

        boolean holds(String... names) {
            Set<Integer> want = new LinkedHashSet<>();
            for (String n : names) {
                want.add(GameKeys.byName(n).code);
            }
            return keys.equals(want);
        }

        private static String name(int vk) {
            for (GameKeys.Key k : GameKeys.all()) {
                if (k.kind == GameKeys.Kind.KEY && k.code == vk) {
                    return k.name;
                }
            }
            return String.valueOf(vk);
        }
    }

    private FakeOutput out;
    private GameControls controls;
    private GameLayout layout;
    private long now;

    @BeforeEach
    void setUp() {
        out = new FakeOutput();
        controls = new GameControls(out);
        layout = new GameLayout();
        now = 1000;
    }

    private String addButton(GameLayout.Behavior behavior, String... keys) {
        GameLayout.Control c = GamePresets.button("b", "", 0.5f, 0.5f, 0.1f, behavior, keys);
        layout.add(c);
        controls.setLayout(layout);
        return c.id;
    }

    private void advance(long millis) {
        long end = now + millis;
        while (now < end) {
            now = Math.min(end, now + 16);
            controls.tick(now);
        }
    }

    // ---- Joystick ----

    @Test
    void joystick_holds_wasd_with_a_dead_zone_and_diagonals() {
        GameLayout.Control stick = GamePresets.joystick(0.2f, 0.7f, 0.4f, GameLayout.Directions.WASD, false);
        stick.deadZone = 0.25f;
        layout.add(stick);
        controls.setLayout(layout);

        controls.stick(stick.id, 0.1f, -0.1f, now); // inside the dead zone
        assertTrue(out.keys.isEmpty());

        controls.stick(stick.id, 0f, -0.8f, now);
        assertTrue(out.holds("W"));

        controls.stick(stick.id, 0.6f, -0.6f, now); // up and right
        assertTrue(out.holds("W", "D"));

        controls.stick(stick.id, -0.7f, 0.05f, now); // left
        assertTrue(out.holds("A"));

        controls.stick(stick.id, 0f, 0.9f, now);
        assertTrue(out.holds("S"));

        controls.stickUp(stick.id, now);
        assertTrue(out.keys.isEmpty());
    }

    @Test
    void joystick_does_not_flicker_at_the_edge_of_the_dead_zone() {
        GameLayout.Control stick = GamePresets.joystick(0.2f, 0.7f, 0.4f, GameLayout.Directions.WASD, false);
        stick.deadZone = 0.25f;
        layout.add(stick);
        controls.setLayout(layout);

        controls.stick(stick.id, 0f, -0.26f, now);
        assertTrue(out.holds("W"));
        controls.stick(stick.id, 0f, -0.22f, now); // a little back in: still held (let go at 80 % of the dead zone)
        assertTrue(out.holds("W"));
        controls.stick(stick.id, 0f, -0.19f, now);
        assertTrue(out.keys.isEmpty());
        controls.stick(stick.id, 0f, -0.22f, now); // not pressed again until past the dead zone
        assertTrue(out.keys.isEmpty());
    }

    @Test
    void joystick_with_arrow_keys() {
        GameLayout.Control stick = GamePresets.joystick(0.2f, 0.7f, 0.4f, GameLayout.Directions.ARROWS, false);
        layout.add(stick);
        controls.setLayout(layout);
        controls.stick(stick.id, -0.7f, -0.7f, now);
        assertTrue(out.holds("Up", "Left"));
    }

    @Test
    void sprint_ring_holds_shift_at_the_edge_and_lets_go_inside() {
        GameLayout.Control stick = GamePresets.joystick(0.2f, 0.7f, 0.4f, GameLayout.Directions.WASD, true);
        stick.sprintAt = 0.9f;
        layout.add(stick);
        controls.setLayout(layout);

        controls.stick(stick.id, 0f, -0.7f, now);
        assertTrue(out.holds("W"));
        assertFalse(controls.isSprinting(stick.id));

        controls.stick(stick.id, 0f, -1.4f, now); // past the edge counts as the edge
        assertTrue(out.holds("W", "LShift"));
        assertEquals("down LShift mods 1", out.log.get(out.log.size() - 1));
        assertTrue(controls.isSprinting(stick.id));
        assertEquals(-1f, controls.knob(stick.id)[1], 0.001f);

        controls.stick(stick.id, 0f, -0.87f, now); // just inside the ring: kept (no flicker)
        assertTrue(out.holds("W", "LShift"));
        controls.stick(stick.id, 0f, -0.8f, now);
        assertTrue(out.holds("W"));
    }

    // ---- Look area ----

    @Test
    void look_area_moves_the_mouse_with_sensitivity_invert_and_no_lost_fractions() {
        GameLayout.Control look = GamePresets.look(0.7f, 0.5f, 0.5f, 0.7f, null, false);
        look.sensitivity = 0.5f;
        layout.add(look);
        controls.setLayout(layout);

        controls.lookDown(look.id, now);
        controls.lookMove(look.id, 10f, 4f, now); // 0.5 × 2 counts per dp
        assertEquals(10, out.moveX);
        assertEquals(4, out.moveY);
        for (int i = 0; i < 12; i++) {
            controls.lookMove(look.id, 0.25f, 0f, now); // a quarter count each: carried over, not lost
        }
        assertEquals(13, out.moveX);
        controls.lookUp(look.id, now);

        look.invertY = true;
        controls.setLayout(layout);
        controls.lookDown(look.id, now);
        controls.lookMove(look.id, 0f, 10f, now);
        assertEquals(4 - 10, out.moveY);
        assertTrue(out.keys.isEmpty() && out.buttons.isEmpty());
    }

    @Test
    void roblox_camera_drag_holds_the_right_button_before_moving_and_a_tap_clicks() {
        GameLayout.Control look = GamePresets.look(0.7f, 0.5f, 0.5f, 0.7f, GameKeys.byName("MouseRight"), true);
        layout.add(look);
        controls.setLayout(layout);

        controls.lookDown(look.id, now);
        controls.lookMove(look.id, 3f, 0f, now); // within the slop: nothing yet
        assertTrue(out.log.isEmpty());
        controls.lookMove(look.id, 5f, 0f, now);
        assertEquals("mouse down 3", out.log.get(0));
        assertEquals("move 16,0", out.log.get(1)); // the held-back 3 dp come with it
        controls.lookUp(look.id, now + 400);
        assertEquals("mouse up 3", out.log.get(out.log.size() - 1));
        assertFalse(out.buttons.contains(1)); // a drag doesn't click

        out.log.clear();
        controls.lookDown(look.id, now);
        controls.lookMove(look.id, 2f, 1f, now);
        now += 120;
        controls.lookUp(look.id, now);
        assertEquals("mouse down 1", out.log.get(0));
        advance(GameControls.TAP_MILLIS + 20);
        assertEquals("mouse up 1", out.log.get(out.log.size() - 1));
        assertTrue(out.buttons.isEmpty());
    }

    // ---- Buttons ----

    @Test
    void hold_button_is_held_while_the_finger_is_down() {
        String jump = addButton(GameLayout.Behavior.HOLD, "Space");
        controls.buttonDown(jump, now);
        advance(500);
        assertTrue(out.holds("Space"));
        controls.buttonUp(jump, now);
        assertTrue(out.keys.isEmpty());
    }

    @Test
    void tap_button_presses_briefly_and_a_quick_second_tap_is_not_lost() {
        String reload = addButton(GameLayout.Behavior.TAP, "R");
        controls.buttonDown(reload, now);
        assertTrue(out.holds("R"));
        advance(300); // the finger stays: still only one short press
        controls.buttonUp(reload, now);
        assertTrue(out.keys.isEmpty());
        assertEquals(List.of("down R mods 0", "up R mods 0"), out.log);

        out.log.clear();
        controls.buttonDown(reload, now);
        controls.buttonUp(reload, now + 5);
        now += 20;
        controls.buttonDown(reload, now); // before the first tap ended
        assertEquals(List.of("down R mods 0", "up R mods 0", "down R mods 0"), out.log);
        controls.buttonUp(reload, now);
        advance(100);
        assertTrue(out.keys.isEmpty());
    }

    @Test
    void toggle_button_holds_until_tapped_again() {
        String crouch = addButton(GameLayout.Behavior.TOGGLE, "LCtrl");
        controls.buttonDown(crouch, now);
        controls.buttonUp(crouch, now + 50);
        advance(1000);
        assertTrue(out.holds("LCtrl"));
        assertTrue(controls.isToggled(crouch));
        assertTrue(controls.isLit(crouch));

        controls.buttonDown(crouch, now);
        controls.buttonUp(crouch, now + 50);
        assertTrue(out.keys.isEmpty());
        assertFalse(controls.isLit(crouch));
    }

    @Test
    void a_toggle_the_input_gate_let_go_of_turns_off_instead_of_coming_back() {
        String crouch = addButton(GameLayout.Behavior.TOGGLE, "LCtrl");
        controls.buttonDown(crouch, now);
        controls.buttonUp(crouch, now);
        assertTrue(out.holds("LCtrl"));

        out.gateLetsGo(); // e.g. someone used the PC's own keyboard
        advance(100);
        assertFalse(controls.isToggled(crouch));
        assertTrue(out.keys.isEmpty());
    }

    @Test
    void a_toggle_does_not_switch_on_while_input_is_paused() {
        String crouch = addButton(GameLayout.Behavior.TOGGLE, "LCtrl");
        out.mayPress = false;
        controls.buttonDown(crouch, now);
        controls.buttonUp(crouch, now);
        out.mayPress = true;
        advance(100);
        assertFalse(controls.isToggled(crouch));
        assertTrue(out.keys.isEmpty());
    }

    @Test
    void repeat_button_presses_and_lets_go_at_its_rate() {
        String fire = addButton(GameLayout.Behavior.REPEAT, "MouseLeft");
        layout.controls.get(0).repeatPerSecond = 10;
        controls.setLayout(layout);
        controls.buttonDown(fire, now);
        advance(1000);
        controls.buttonUp(fire, now);
        long downs = out.log.stream().filter(l -> l.equals("mouse down 1")).count();
        long ups = out.log.stream().filter(l -> l.equals("mouse up 1")).count();
        assertTrue(downs >= 9 && downs <= 12, "about 10 clicks a second, got " + downs);
        assertEquals(downs, ups);
        assertTrue(out.buttons.isEmpty());
    }

    @Test
    void wheel_buttons_scroll_a_notch_per_tap_and_keep_scrolling_when_held() {
        String up = addButton(GameLayout.Behavior.TAP, "WheelUp");
        controls.buttonDown(up, now);
        controls.buttonUp(up, now);
        assertEquals(1, out.scrolled);

        GameLayout.Control down = GamePresets.button("d", "", 0.5f, 0.5f, 0.1f, GameLayout.Behavior.HOLD, "WheelDown");
        down.repeatPerSecond = 8;
        layout.add(down);
        controls.setLayout(layout);
        controls.buttonDown(down.id, now);
        advance(1000);
        controls.buttonUp(down.id, now);
        int notches = 1 - out.scrolled;
        assertTrue(notches >= 7 && notches <= 10, "about 8 notches down a second, got " + notches);
    }

    @Test
    void combo_presses_modifiers_first_and_lets_go_of_them_last() {
        String copy = addButton(GameLayout.Behavior.HOLD, "C", "LCtrl");
        controls.buttonDown(copy, now);
        controls.buttonUp(copy, now);
        assertEquals(List.of("down LCtrl mods 2", "down C mods 2", "up C mods 2", "up LCtrl mods 0"), out.log);
    }

    @Test
    void chat_button_opens_the_phone_keyboard_and_types_the_key() {
        GameLayout.Control chat = GamePresets.button("Chat", "", 0.1f, 0.2f, 0.1f, GameLayout.Behavior.TAP, "/");
        chat.phoneKeyboard = true;
        layout.add(chat);
        controls.setLayout(layout);
        controls.buttonDown(chat.id, now);
        assertEquals(1, out.keyboards);
        assertEquals("down / mods 0", out.log.get(0));
    }

    // ---- Everything together, and safety ----

    @Test
    void joystick_look_and_buttons_work_at_the_same_time() {
        GameLayout fps = GamePresets.get(GamePresets.FPS);
        controls.setLayout(fps);
        String stick = idOf(fps, GameLayout.Type.JOYSTICK, null);
        String look = idOf(fps, GameLayout.Type.LOOK, null);
        String fire = idOf(fps, GameLayout.Type.BUTTON, "MouseLeft");
        String jump = idOf(fps, GameLayout.Type.BUTTON, "Space");

        controls.stick(stick, 0f, -1f, now);    // finger 1: run forward (sprint ring)
        controls.lookDown(look, now);           // finger 2: turn
        controls.lookMove(look, 20f, 0f, now);
        controls.buttonDown(fire, now);         // finger 3: shoot
        controls.buttonDown(jump, now);         // finger 4: jump
        assertTrue(out.holds("W", "LShift", "Space"));
        assertTrue(out.buttons.contains(GameKeys.MOUSE_LEFT));
        assertEquals(40, out.moveX);

        controls.buttonUp(jump, now);
        assertTrue(out.holds("W", "LShift"));
        controls.stickUp(stick, now);
        controls.buttonUp(fire, now);
        controls.lookUp(look, now);
        assertFalse(controls.isHolding());
        assertTrue(out.keys.isEmpty() && out.buttons.isEmpty());
    }

    @Test
    void nothing_new_is_pressed_while_paused_and_a_held_finger_presses_again_after() {
        String jump = addButton(GameLayout.Behavior.HOLD, "Space");
        out.mayPress = false;
        controls.buttonDown(jump, now);
        advance(100);
        assertTrue(out.keys.isEmpty());

        out.mayPress = true; // input flows again and the finger is still there
        advance(20);
        assertTrue(out.holds("Space"));

        out.gateLetsGo(); // the gate let go (pause), finger still down
        out.mayPress = false;
        advance(100);
        assertTrue(out.keys.isEmpty());
        int logged = out.log.size();
        controls.buttonUp(jump, now); // lifted during the pause
        out.mayPress = true;
        advance(100);
        assertTrue(out.keys.isEmpty());
        assertEquals(logged, out.log.size()); // nothing sent: the gate already let go
    }

    @Test
    void release_all_lets_go_of_everything_and_a_stale_finger_does_nothing() {
        GameLayout roblox = GamePresets.get(GamePresets.ROBLOX);
        controls.setLayout(roblox);
        String stick = idOf(roblox, GameLayout.Type.JOYSTICK, null);
        String look = idOf(roblox, GameLayout.Type.LOOK, null);
        String jump = idOf(roblox, GameLayout.Type.BUTTON, "Space");
        controls.stick(stick, 0.8f, 0f, now);
        controls.lookDown(look, now);
        controls.lookMove(look, 30f, 0f, now);
        controls.buttonDown(jump, now);
        assertTrue(out.holds("D", "Space"));
        assertTrue(out.buttons.contains(GameKeys.MOUSE_RIGHT));

        controls.releaseAll();
        assertTrue(out.keys.isEmpty() && out.buttons.isEmpty());
        assertFalse(controls.isHolding());

        // The fingers that were down keep sending moves and lifts: nothing is pressed again.
        int moved = out.moveX;
        controls.lookMove(look, 30f, 0f, now);
        controls.buttonUp(jump, now);
        controls.lookUp(look, now);
        advance(100);
        assertTrue(out.keys.isEmpty() && out.buttons.isEmpty());
        assertEquals(moved, out.moveX);
    }

    @Test
    void switching_layouts_lets_go_of_the_old_one() {
        String jump = addButton(GameLayout.Behavior.TOGGLE, "Space");
        controls.buttonDown(jump, now);
        assertTrue(out.holds("Space"));
        controls.setLayout(GamePresets.get(GamePresets.MOUSE));
        assertTrue(out.keys.isEmpty());
    }

    private static String idOf(GameLayout l, GameLayout.Type type, String key) {
        for (GameLayout.Control c : l.controls) {
            if (c.type == type && (key == null || (!c.keys.isEmpty() && c.keys.get(0).name.equals(key)))) {
                return c.id;
            }
        }
        throw new AssertionError("no " + type + " " + key);
    }
}
