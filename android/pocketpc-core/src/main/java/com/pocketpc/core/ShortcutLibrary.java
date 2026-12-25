package com.pocketpc.core;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/**
 * Every shortcut button: the common ones, a set per program (chosen by the program in front on the PC), the person's
 * own, and which are pinned to the toolbar. Only what the person added or changed is saved ({@link #toJson}); the
 * ready-made ones come with the app, so an update can improve them.
 */
public final class ShortcutLibrary {

    /** The shortcuts of one program (or a family of them, like the browsers). */
    public static final class AppSet {
        public final String id;
        public final String name;
        /** Process names on the PC, lower case. */
        public final Set<String> apps;
        final List<Shortcut> readyMade;

        AppSet(String id, String name, Set<String> apps, List<Shortcut> readyMade) {
            this.id = id;
            this.name = name;
            this.apps = Collections.unmodifiableSet(new LinkedHashSet<>(apps));
            this.readyMade = readyMade;
        }
    }

    public static final int MAX_OWN = 200;
    private static final String FOR_EVERY_APP = "";

    /** Shown for every program, in this order. */
    public static final List<Shortcut> COMMON = Collections.unmodifiableList(Arrays.asList(
            Shortcut.of("copy", "Copy", "ctrl+c"),
            Shortcut.of("paste", "Paste", "ctrl+v"),
            Shortcut.of("cut", "Cut", "ctrl+x"),
            Shortcut.of("undo", "Undo", "ctrl+z"),
            Shortcut.of("redo", "Redo", "ctrl+y"),
            Shortcut.of("select-all", "Select all", "ctrl+a"),
            Shortcut.of("save", "Save", "ctrl+s"),
            Shortcut.of("find", "Find", "ctrl+f"),
            Shortcut.of("new-tab", "New tab", "ctrl+t"),
            Shortcut.of("close-tab", "Close tab", "ctrl+w"),
            Shortcut.of("reopen-tab", "Reopen tab", "ctrl+shift+t"),
            Shortcut.of("switch-window", "Alt+Tab", "alt+tab"),
            new Shortcut("close-window", "Alt+F4", Collections.singletonList("alt+f4"), true),
            Shortcut.of("desktop", "Desktop", "win+d"),
            Shortcut.of("screenshot", "Snip screen", "win+shift+s"),
            Shortcut.of("task-manager", "Task Manager", "ctrl+shift+esc"),
            Shortcut.of("start", "Start", "win"),
            Shortcut.of("esc", "Esc", "esc"),
            Shortcut.of("enter", "Enter", "enter"),
            Shortcut.of("tab", "Tab", "tab"),
            Shortcut.of("backspace", "⌫", "backspace"),
            Shortcut.of("delete", "Del", "delete"),
            Shortcut.of("left", "←", "left"),
            Shortcut.of("down", "↓", "down"),
            Shortcut.of("up", "↑", "up"),
            Shortcut.of("right", "→", "right")));

    /** On the toolbar until the person changes it: what the touchpad's shortcut row always had. */
    static final List<String> DEFAULT_PINS = Arrays.asList("esc", "enter", "tab", "switch-window", "start", "copy", "paste", "cut", "undo",
            "select-all", "backspace", "delete", "left", "right", "up", "down", "desktop", "close-window", "task-manager");

    private static final List<AppSet> READY_MADE = Collections.unmodifiableList(Arrays.asList(
            new AppSet("browser", "Browser", names("chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen", "librewolf"),
                    Arrays.asList(
                            Shortcut.of("browser.back", "Back", "alt+left"),
                            Shortcut.of("browser.forward", "Forward", "alt+right"),
                            Shortcut.of("browser.reload", "Reload", "f5"),
                            Shortcut.of("browser.address", "Address bar", "ctrl+l"),
                            Shortcut.of("browser.next-tab", "Next tab", "ctrl+tab"),
                            Shortcut.of("browser.previous-tab", "Previous tab", "ctrl+shift+tab"),
                            Shortcut.of("browser.zoom-in", "Zoom in", "ctrl+plus"),
                            Shortcut.of("browser.zoom-out", "Zoom out", "ctrl+minus"),
                            Shortcut.of("browser.full-screen", "Full screen", "f11"))),
            // OBS has no ready-made hotkeys for recording or streaming; these are its menu shortcuts.
            new AppSet("obs", "OBS Studio", names("obs64", "obs32", "obs"),
                    Arrays.asList(
                            Shortcut.of("obs.fit", "Fit to screen", "ctrl+f"),
                            Shortcut.of("obs.stretch", "Stretch to screen", "ctrl+s"),
                            Shortcut.of("obs.centre", "Centre", "ctrl+d"),
                            Shortcut.of("obs.reset", "Reset transform", "ctrl+r"),
                            Shortcut.of("obs.edit", "Edit transform", "ctrl+e"),
                            Shortcut.of("obs.full-screen", "Full screen", "f11"))),
            new AppSet("resolve", "DaVinci Resolve", names("resolve"),
                    Arrays.asList(
                            Shortcut.of("resolve.play", "Play / stop", "space"),
                            Shortcut.of("resolve.back", "◀◀ J", "j"),
                            Shortcut.of("resolve.stop", "Stop K", "k"),
                            Shortcut.of("resolve.forward", "▶▶ L", "l"),
                            Shortcut.of("resolve.in", "In", "i"),
                            Shortcut.of("resolve.out", "Out", "o"),
                            Shortcut.of("resolve.split", "Split clip", "ctrl+b"),
                            Shortcut.of("resolve.blade", "Blade", "b"),
                            Shortcut.of("resolve.select", "Selection", "a"),
                            Shortcut.of("resolve.marker", "Marker", "m"),
                            Shortcut.of("resolve.fit", "Fit timeline", "shift+z"),
                            Shortcut.of("resolve.previous-frame", "◀ Frame", "left"),
                            Shortcut.of("resolve.next-frame", "Frame ▶", "right"))),
            new AppSet("discord", "Discord", names("discord", "discordptb", "discordcanary", "vesktop"),
                    Arrays.asList(
                            Shortcut.of("discord.mute", "Mute", "ctrl+shift+m"),
                            Shortcut.of("discord.deafen", "Deafen", "ctrl+shift+d"),
                            Shortcut.of("discord.find", "Go to", "ctrl+k"),
                            Shortcut.of("discord.previous", "Channel ↑", "alt+up"),
                            Shortcut.of("discord.next", "Channel ↓", "alt+down"),
                            Shortcut.of("discord.emoji", "Emoji", "ctrl+e"),
                            Shortcut.of("discord.read", "Mark as read", "esc"))),
            new AppSet("explorer", "File Explorer", names("explorer"),
                    Arrays.asList(
                            Shortcut.of("explorer.up", "Folder up", "alt+up"),
                            Shortcut.of("explorer.back", "Back", "alt+left"),
                            Shortcut.of("explorer.new-folder", "New folder", "ctrl+shift+n"),
                            Shortcut.of("explorer.rename", "Rename", "f2"),
                            Shortcut.of("explorer.reload", "Refresh", "f5"),
                            Shortcut.of("explorer.properties", "Properties", "alt+enter")))));

    /** The person's own: set id (or "" for every program) → shortcuts. */
    private final Map<String, List<Shortcut>> own = new LinkedHashMap<>();
    private final Map<String, AppSet> ownSets = new LinkedHashMap<>();
    private final LinkedHashSet<String> pins = new LinkedHashSet<>(DEFAULT_PINS);
    private int nextId = 1;

    private static Set<String> names(String... names) {
        return new LinkedHashSet<>(Arrays.asList(names));
    }

    /** The set for the program in front, or null when there is none. */
    public AppSet setFor(String app) {
        if (app == null || app.isEmpty()) {
            return null;
        }
        String name = app.toLowerCase(Locale.ROOT);
        for (AppSet set : ownSets.values()) {
            if (set.apps.contains(name)) {
                return set;
            }
        }
        for (AppSet set : READY_MADE) {
            if (set.apps.contains(name)) {
                return set;
            }
        }
        return null;
    }

    /** A set's shortcuts: the ready-made ones, then the person's own for it. */
    public List<Shortcut> shortcuts(AppSet set) {
        List<Shortcut> all = new ArrayList<>(set.readyMade);
        all.addAll(ownFor(set.id));
        return all;
    }

    /** The person's own shortcuts for every program. */
    public List<Shortcut> mine() {
        return ownFor(FOR_EVERY_APP);
    }

    private List<Shortcut> ownFor(String set) {
        List<Shortcut> list = own.get(set);
        return list == null ? Collections.emptyList() : Collections.unmodifiableList(list);
    }

    public boolean isOwn(String id) {
        return id.startsWith("my.");
    }

    public Shortcut find(String id) {
        for (Shortcut s : everything()) {
            if (s.id.equals(id)) {
                return s;
            }
        }
        return null;
    }

    private List<Shortcut> everything() {
        List<Shortcut> all = new ArrayList<>(COMMON);
        for (AppSet set : READY_MADE) {
            all.addAll(set.readyMade);
        }
        for (List<Shortcut> list : own.values()) {
            all.addAll(list);
        }
        return all;
    }

    /**
     * Adds a shortcut of the person's own.
     *
     * @param app     the program it is for (its process name on the PC), or null for every program
     * @param appName the program's own name, for a new set
     * @return the new shortcut, or null when it isn't valid ({@link Shortcut#problem}) or there are too many
     */
    public Shortcut add(String name, List<String> steps, boolean confirm, String app, String appName) {
        int count = 0;
        for (List<Shortcut> list : own.values()) {
            count += list.size();
        }
        if (Shortcut.problem(name, steps) != null || count >= MAX_OWN) {
            return null;
        }
        String set = FOR_EVERY_APP;
        if (app != null && !app.isEmpty()) {
            AppSet existing = setFor(app);
            if (existing == null) {
                String process = app.toLowerCase(Locale.ROOT);
                existing = new AppSet("app." + process, appName == null || appName.isEmpty() ? app : appName, names(process), Collections.emptyList());
                ownSets.put(existing.id, existing);
            }
            set = existing.id;
        }
        Shortcut shortcut = new Shortcut("my." + nextId++, name.trim(), normal(steps), confirm);
        own.computeIfAbsent(set, k -> new ArrayList<>()).add(shortcut);
        return shortcut;
    }

    /** Changes one of the person's own; its place, program and pin stay. */
    public boolean change(String id, String name, List<String> steps, boolean confirm) {
        if (Shortcut.problem(name, steps) != null) {
            return false;
        }
        for (List<Shortcut> list : own.values()) {
            for (int i = 0; i < list.size(); i++) {
                if (list.get(i).id.equals(id)) {
                    list.set(i, new Shortcut(id, name.trim(), normal(steps), confirm));
                    return true;
                }
            }
        }
        return false;
    }

    public boolean remove(String id) {
        for (Map.Entry<String, List<Shortcut>> entry : own.entrySet()) {
            if (entry.getValue().removeIf(s -> s.id.equals(id))) {
                pins.remove(id);
                if (entry.getValue().isEmpty()) {
                    ownSets.remove(entry.getKey());
                }
                own.values().removeIf(List::isEmpty);
                return true;
            }
        }
        return false;
    }

    // ---- Pinned to the toolbar ----

    public boolean isPinned(String id) {
        return pins.contains(id);
    }

    public void setPinned(String id, boolean pinned) {
        if (pinned) {
            pins.add(id);
        } else {
            pins.remove(id);
        }
    }

    /**
     * The toolbar's buttons for the program in front: the pinned ones of its set first, then the other pinned ones. A
     * pinned shortcut of another program's set waits until that program is in front.
     */
    public List<Shortcut> toolbar(String app) {
        List<Shortcut> buttons = new ArrayList<>();
        AppSet set = setFor(app);
        if (set != null) {
            for (Shortcut s : shortcuts(set)) {
                if (pins.contains(s.id)) {
                    buttons.add(s);
                }
            }
        }
        Map<String, Shortcut> general = new LinkedHashMap<>();
        for (Shortcut s : COMMON) {
            general.put(s.id, s);
        }
        for (Shortcut s : mine()) {
            general.put(s.id, s);
        }
        for (String id : pins) {
            Shortcut s = general.get(id);
            if (s != null) {
                buttons.add(s);
            }
        }
        return buttons;
    }

    // ---- Saving ----

    public String toJson() {
        try {
            JSONObject json = new JSONObject().put("version", 1).put("nextId", nextId).put("pins", new JSONArray(pins));
            JSONObject shortcuts = new JSONObject();
            for (Map.Entry<String, List<Shortcut>> entry : own.entrySet()) {
                JSONArray list = new JSONArray();
                for (Shortcut s : entry.getValue()) {
                    list.put(s.toJson());
                }
                shortcuts.put(entry.getKey().isEmpty() ? "*" : entry.getKey(), list);
            }
            json.put("own", shortcuts);
            JSONArray sets = new JSONArray();
            for (AppSet set : ownSets.values()) {
                sets.put(new JSONObject().put("id", set.id).put("name", set.name).put("apps", new JSONArray(set.apps)));
            }
            return json.put("sets", sets).toString();
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    /** What was saved; anything unreadable is left out, and nothing saved gives the ready-made library. */
    public static ShortcutLibrary fromJson(String text) {
        ShortcutLibrary library = new ShortcutLibrary();
        if (text == null || text.isEmpty()) {
            return library;
        }
        try {
            JSONObject json = new JSONObject(text);
            JSONArray sets = json.optJSONArray("sets");
            for (int i = 0; sets != null && i < sets.length(); i++) {
                JSONObject s = sets.optJSONObject(i);
                JSONArray apps = s == null ? null : s.optJSONArray("apps");
                if (apps == null || s.optString("id").isEmpty()) {
                    continue;
                }
                Set<String> names = new LinkedHashSet<>();
                for (int a = 0; a < apps.length(); a++) {
                    names.add(apps.optString(a).toLowerCase(Locale.ROOT));
                }
                String id = s.optString("id");
                library.ownSets.put(id, new AppSet(id, s.optString("name", id), names, Collections.emptyList()));
            }
            JSONObject shortcuts = json.optJSONObject("own");
            int highest = 0;
            if (shortcuts != null) {
                for (String key : shortcuts.keySet()) {
                    JSONArray list = shortcuts.optJSONArray(key);
                    List<Shortcut> read = new ArrayList<>();
                    for (int i = 0; list != null && i < list.length(); i++) {
                        Shortcut s = Shortcut.fromJson(list.optJSONObject(i));
                        if (s != null && library.isOwn(s.id)) {
                            read.add(s);
                            highest = Math.max(highest, number(s.id));
                        }
                    }
                    if (!read.isEmpty()) {
                        library.own.put("*".equals(key) ? FOR_EVERY_APP : key, read);
                    }
                }
            }
            library.nextId = Math.max(json.optInt("nextId", 1), highest + 1);
            JSONArray pins = json.optJSONArray("pins");
            if (pins != null) {
                library.pins.clear();
                for (int i = 0; i < pins.length(); i++) {
                    if (library.find(pins.optString(i)) != null) {
                        library.pins.add(pins.optString(i));
                    }
                }
            }
            return library;
        } catch (JSONException e) {
            return new ShortcutLibrary();
        }
    }

    private static int number(String id) {
        try {
            return Integer.parseInt(id.substring("my.".length()));
        } catch (NumberFormatException e) {
            return 0;
        }
    }

    private static List<String> normal(List<String> steps) {
        List<String> names = new ArrayList<>();
        for (String step : steps) {
            names.add(PcKeys.parse(step).name);
        }
        return names;
    }
}
