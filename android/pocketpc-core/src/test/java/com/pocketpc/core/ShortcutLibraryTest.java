package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.stream.Collectors;

import org.junit.jupiter.api.Test;

/** The shortcut buttons: ready-made, the person's own, per program, pinned, saved; and text sent from the phone. */
class ShortcutLibraryTest {
    private ShortcutLibrary library = new ShortcutLibrary();

    private void reload() {
        library = ShortcutLibrary.fromJson(library.toJson());
    }

    private static String keys(String id) {
        return new ShortcutLibrary().find(id).steps.get(0);
    }

    @Test
    void thePanelHasTheExpectedShortcuts() {
        assertEquals("ctrl+c", keys("copy"));
        assertEquals("ctrl+v", keys("paste"));
        assertEquals("ctrl+x", keys("cut"));
        assertEquals("ctrl+z", keys("undo"));
        assertEquals("ctrl+y", keys("redo"));
        assertEquals("ctrl+a", keys("select-all"));
        assertEquals("ctrl+s", keys("save"));
        assertEquals("ctrl+f", keys("find"));
        assertEquals("ctrl+t", keys("new-tab"));
        assertEquals("ctrl+w", keys("close-tab"));
        assertEquals("ctrl+shift+t", keys("reopen-tab"));
        assertEquals("alt+tab", keys("switch-window"));
        assertEquals("win+d", keys("desktop"));
        assertEquals("win+shift+s", keys("screenshot"));
        assertEquals("ctrl+shift+esc", keys("task-manager"));
        assertTrue(library.find("close-window").confirm, "Alt+F4 asks first");
        assertEquals("Ctrl+Shift+Esc", library.find("task-manager").keys());
    }

    @Test
    void everyReadyMadeShortcutIsOneThePcTakesAndIdsAreUnique() {
        Set<String> ids = new HashSet<>();
        for (String app : List.of("chrome", "obs64", "resolve", "discord", "explorer")) {
            for (Shortcut s : library.shortcuts(library.setFor(app))) {
                assertNull(Shortcut.problem(s.name, s.steps), s.id);
                assertTrue(ids.add(s.id), s.id);
            }
        }
        for (Shortcut s : ShortcutLibrary.COMMON) {
            assertNull(Shortcut.problem(s.name, s.steps), s.id);
            assertTrue(ids.add(s.id), s.id);
        }
    }

    @Test
    void theSetFollowsTheProgramInFront() {
        assertEquals("OBS Studio", library.setFor("OBS64").name);
        assertEquals("Browser", library.setFor("msedge").name);
        assertEquals("DaVinci Resolve", library.setFor("Resolve").name);
        assertNull(library.setFor("notepad"));
        assertNull(library.setFor(null));
    }

    @Test
    void ownShortcutsSaveReloadAndFollowTheirProgram() {
        Shortcut comment = library.add(" Comment ", List.of("CTRL+k", "ctrl+C"), false, null, null);
        Shortcut mute = library.add("Mute mic", List.of("f13"), false, "obs64", "OBS Studio");
        Shortcut bold = library.add("Bold", List.of("ctrl+b"), true, "winword", "Word");
        library.setPinned(mute.id, true);
        library.setPinned(comment.id, true);
        library.setPinned("copy", false);
        reload();

        assertEquals("Ctrl+K, Ctrl+C", library.find(comment.id).keys());
        assertEquals("Comment", library.mine().get(0).name);
        assertTrue(library.shortcuts(library.setFor("obs64")).stream().anyMatch(s -> s.name.equals("Mute mic")));
        assertEquals("Word", library.setFor("winword").name);
        assertTrue(library.find(bold.id).confirm);

        List<String> obs = library.toolbar("obs64").stream().map(s -> s.id).collect(Collectors.toList());
        assertEquals(mute.id, obs.get(0), "the program's own come first");
        assertTrue(obs.contains(comment.id));
        assertFalse(obs.contains("copy"));
        assertFalse(library.toolbar("chrome").stream().anyMatch(s -> s.id.equals(mute.id)), "only while OBS is in front");

        assertTrue(library.change(bold.id, "Bolder", List.of("ctrl+shift+b"), false));
        assertTrue(library.remove(mute.id));
        reload();
        assertEquals("Bolder", library.shortcuts(library.setFor("winword")).get(0).name);
        assertNull(library.find(mute.id));
        assertTrue(library.remove(bold.id));
        reload();
        assertNull(library.setFor("winword"), "an empty set of the person's own goes away");
        Shortcut next = library.add("Next", List.of("f1"), false, null, null);
        assertNotNull(next);
        assertFalse(Set.of(comment.id, mute.id, bold.id).contains(next.id), "ids aren't reused");
    }

    @Test
    void badShortcutsAreRefusedAndBrokenDataFallsBack() {
        assertEquals("name", Shortcut.problem("  ", List.of("ctrl+c")));
        assertEquals("empty", Shortcut.problem("x", List.of()));
        assertEquals("keys", Shortcut.problem("x", List.of("ctrl+nope")));
        assertEquals("keys", Shortcut.problem("x", List.of("ctrl")));
        assertEquals("ctrl_alt_del", Shortcut.problem("x", List.of("alt+ctrl+delete")));
        assertEquals("too_long", Shortcut.problem("x", List.of("a", "b", "c", "d", "e", "f", "g", "h", "i")));
        assertNull(library.add("x", List.of("ctrl+nope"), false, null, null));
        assertEquals(ShortcutLibrary.DEFAULT_PINS.size(), ShortcutLibrary.fromJson("{broken").toolbar(null).size());
        assertTrue(ShortcutLibrary.fromJson("{\"own\":{\"*\":[{\"id\":\"my.1\",\"name\":\"x\",\"steps\":[\"rm -rf\"]}]}}").mine().isEmpty());
    }

    @Test
    void comboNamesAndLabels() {
        assertEquals("ctrl+shift+t", PcKeys.parse("Shift + Ctrl+T").name);
        assertEquals("Ctrl+Shift+T", PcKeys.parse("shift+ctrl+t").label);
        assertEquals("win", PcKeys.parse("win").name);
        assertEquals(0x7C, PcKeys.parse("f13").vk);
        assertNull(PcKeys.parse("ctrl+a+b"));
        assertNull(PcKeys.parse("ctrl+ctrl+a"));
        assertNull(PcKeys.parse(""));
        assertEquals('Z', PcKeys.vkForChar('z'));
        assertEquals(0, PcKeys.vkForChar('è'));
    }

    @Test
    void liveTextSendsOnlyWhatChangedAndAccentsAsSingleLetters() {
        assertEquals("perché è così", LiveText.clean("perche\u0301 e\u0300 cosi\u0300"));
        assertEquals("a\nb", LiveText.clean("a\r\nb"));
        LiveText.Change typed = LiveText.change("cia", "ciao");
        assertEquals(0, typed.backspaces);
        assertEquals("o", typed.insert);
        LiveText.Change fixed = LiveText.change("perche ", "perché ");
        assertEquals(2, fixed.backspaces);
        assertEquals("é ", fixed.insert);
        assertEquals(1, LiveText.change("ok 🙂", "ok ").backspaces, "an emoji is one backspace");
        LiveText.Change emoji = LiveText.change("🙂", "🙃");
        assertEquals(1, emoji.backspaces);
        assertEquals("🙃", emoji.insert);
        assertTrue(LiveText.change("x", "x").isEmpty());
    }

    @Test
    public void namesAWindowsKeyCode() {
        assertEquals("Z", PcKeys.labelOf(0x5A));
        assertEquals("Enter", PcKeys.labelOf(0x0D));
        assertEquals("", PcKeys.labelOf(0xE8));
    }

    @Test
    public void namesWhatGoesToThePcInTheUsualOrder() {
        StickyModifiers.Active shift = new StickyModifiers.Active(java.util.Arrays.asList(StickyModifiers.Modifier.SHIFT), false);
        assertEquals("Ctrl+Shift+C", Shortcut.of("copy", "Copy", "ctrl+c").keys(shift));
        assertEquals("Ctrl+Shift+K, Ctrl+C", Shortcut.of("x", "X", "ctrl+k", "ctrl+c").keys(shift), "only the first step");
        assertEquals("Ctrl+C", Shortcut.of("copy", "Copy", "ctrl+c").keys());
        assertEquals("Shift+Win", PcKeys.labelWith("win", shift));
        assertEquals("Shift+Enter", PcKeys.labelWith("enter", shift));
    }
}
