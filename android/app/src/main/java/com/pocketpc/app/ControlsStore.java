package com.pocketpc.app;

import android.content.Context;
import android.content.SharedPreferences;
import android.preference.PreferenceManager;

import com.limelight.LimeLog;
import com.pocketpc.core.ControlsMemory;
import com.pocketpc.core.GameLayout;
import com.pocketpc.core.GamePresets;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.UUID;

/**
 * The game controls' layouts and which games had them on (see README, "Game controls").
 * <ul>
 * <li>The ready-made layouts can be edited in place; "Reset" brings the original back.</li>
 * <li>Layouts the person makes (a copy, a new one, an imported one) can be renamed and deleted.</li>
 * <li>The per-game memory: on or off, and which layout, for each game.</li>
 * </ul>
 * Everything is kept in the app's private storage. Main thread only.
 */
public final class ControlsStore {

    private static final String FILE = "pocketpc_controls";
    private static final String KEY_LAYOUTS = "layouts";
    private static final String KEY_CURRENT = "current";
    private static final String KEY_MEMORY = "memory";
    /** A new install starts with this one (a saved keys or mouse mode from before is carried over instead). */
    public static final String DEFAULT_LAYOUT = GamePresets.FPS;
    private static final String USER_PREFIX = "u-";

    private final Context context;
    private final SharedPreferences prefs;
    /** Saved layouts by id: edited ready-made ones (same id) and the person's own. */
    private final Map<String, GameLayout> saved = new LinkedHashMap<>();
    private ControlsMemory memory;

    public ControlsStore(Context context) {
        this.context = context.getApplicationContext();
        this.prefs = this.context.getSharedPreferences(FILE, Context.MODE_PRIVATE);
        load();
    }

    private void load() {
        saved.clear();
        String raw = prefs.getString(KEY_LAYOUTS, null);
        if (raw != null) {
            try {
                JSONArray list = new JSONArray(raw);
                for (int i = 0; i < list.length(); i++) {
                    JSONObject o = list.optJSONObject(i);
                    if (o == null) {
                        continue;
                    }
                    try {
                        GameLayout layout = GameLayout.fromJson(o);
                        if (layout.id != null && !layout.id.isEmpty()) {
                            if (layout.name == null || layout.name.isEmpty()) {
                                layout.name = defaultName(layout.id);
                            }
                            saved.put(layout.id, layout);
                        }
                    } catch (JSONException e) {
                        LimeLog.warning("PocketPC: a saved controls layout couldn't be read: " + e.getMessage());
                    }
                }
            } catch (JSONException e) {
                LimeLog.warning("PocketPC: saved controls layouts couldn't be read: " + e.getMessage());
            }
        }
        memory = ControlsMemory.fromJson(prefs.getString(KEY_MEMORY, null));
    }

    private void saveLayouts() {
        JSONArray list = new JSONArray();
        for (GameLayout layout : saved.values()) {
            try {
                list.put(layout.toJson());
            } catch (JSONException e) {
                LimeLog.warning("PocketPC: a controls layout couldn't be saved: " + e.getMessage());
            }
        }
        prefs.edit().putString(KEY_LAYOUTS, list.toString()).apply();
    }

    private void saveMemory() {
        prefs.edit().putString(KEY_MEMORY, memory.toJson()).apply();
    }

    // ---- Layouts ----

    /** The ready-made layouts first (as edited), then the person's own by name. */
    public List<GameLayout> all() {
        List<GameLayout> list = new ArrayList<>();
        for (String id : GamePresets.IDS) {
            list.add(get(id));
        }
        List<GameLayout> own = new ArrayList<>();
        for (GameLayout layout : saved.values()) {
            if (!GamePresets.isPreset(layout.id)) {
                own.add(layout.copy());
            }
        }
        Collections.sort(own, (a, b) -> a.name.compareToIgnoreCase(b.name));
        list.addAll(own);
        return list;
    }

    /** A copy of the layout with this id (an edited ready-made one as edited), or null. */
    public GameLayout get(String id) {
        if (id == null) {
            return null;
        }
        GameLayout layout = saved.get(id);
        if (layout != null) {
            return layout.copy();
        }
        return GamePresets.get(id);
    }

    /** The layout with this id, or the default one when it no longer exists. */
    public GameLayout getOrDefault(String id) {
        GameLayout layout = get(id);
        return layout != null ? layout : get(DEFAULT_LAYOUT);
    }

    public boolean exists(String id) {
        return id != null && (saved.containsKey(id) || GamePresets.isPreset(id));
    }

    /** Whether it is one of the person's own (renamable, deletable). */
    public static boolean isOwn(String id) {
        return id != null && !GamePresets.isPreset(id);
    }

    /** Whether a ready-made layout was changed (or an own layout started from one): "Reset" applies. */
    public boolean canReset(String id) {
        if (GamePresets.isPreset(id)) {
            return saved.containsKey(id);
        }
        GameLayout layout = saved.get(id);
        return layout != null && GamePresets.isPreset(layout.basedOn);
    }

    /** Keeps a layout (an edit of a ready-made one is kept under its id). */
    public void save(GameLayout layout) {
        if (layout.id == null || layout.id.isEmpty()) {
            layout.id = newId();
        }
        if (layout.name == null || layout.name.trim().isEmpty()) {
            layout.name = defaultName(layout.id);
        }
        saved.put(layout.id, layout.copy());
        saveLayouts();
    }

    /** A copy under a new name; returns its id. */
    public String duplicate(String id, String name) {
        GameLayout source = getOrDefault(id);
        GameLayout copy = source.copy();
        copy.id = newId();
        copy.name = uniqueName(name == null || name.trim().isEmpty()
                ? context.getString(com.limelight.R.string.pocketpc_controls_copy_name, source.name) : name.trim());
        copy.basedOn = GamePresets.isPreset(source.id) ? source.id : source.basedOn;
        save(copy);
        return copy.id;
    }

    /** A new layout with nothing on it; returns its id. */
    public String create(String name) {
        GameLayout layout = new GameLayout();
        layout.id = newId();
        layout.name = uniqueName(name == null || name.trim().isEmpty()
                ? context.getString(com.limelight.R.string.pocketpc_controls_new_name) : name.trim());
        save(layout);
        return layout.id;
    }

    public void rename(String id, String name) {
        GameLayout layout = saved.get(id);
        if (layout == null || !isOwn(id) || name == null || name.trim().isEmpty()) {
            return;
        }
        layout.name = name.trim().length() > 40 ? name.trim().substring(0, 40) : name.trim();
        saveLayouts();
    }

    /** Deletes one of the person's own layouts; games that used it go back to the default layout. */
    public void delete(String id) {
        if (!isOwn(id) || saved.remove(id) == null) {
            return;
        }
        saveLayouts();
        memory.forgetLayout(id);
        saveMemory();
        if (id.equals(currentId())) {
            setCurrent(DEFAULT_LAYOUT);
        }
    }

    /** A ready-made layout back to the original; an own layout back to the ready-made one it started from. */
    public void reset(String id) {
        if (GamePresets.isPreset(id)) {
            if (saved.remove(id) != null) {
                saveLayouts();
            }
            return;
        }
        GameLayout layout = saved.get(id);
        if (layout == null || !GamePresets.isPreset(layout.basedOn)) {
            return;
        }
        GameLayout fresh = GamePresets.get(layout.basedOn);
        fresh.id = layout.id;
        fresh.name = layout.name;
        fresh.basedOn = layout.basedOn;
        saved.put(id, fresh);
        saveLayouts();
    }

    /** The layout as a JSON text to share (another phone can import it). */
    public String export(String id) {
        GameLayout layout = getOrDefault(id);
        try {
            return layout.toJson().toString(2);
        } catch (JSONException e) {
            return "";
        }
    }

    /**
     * Imports a shared layout as a new own layout; returns its id.
     *
     * @throws JSONException when the text isn't a layout
     */
    public String importLayout(String text) throws JSONException {
        if (text == null) {
            throw new JSONException("empty");
        }
        String trimmed = text.trim();
        int start = trimmed.indexOf('{');
        int end = trimmed.lastIndexOf('}');
        if (start < 0 || end <= start) {
            throw new JSONException("no layout in the text");
        }
        GameLayout layout = GameLayout.fromJson(trimmed.substring(start, end + 1));
        if (layout.controls.isEmpty() && !layout.gamepad) {
            throw new JSONException("the layout has no controls");
        }
        String sourceId = layout.id;
        layout.id = newId();
        if (layout.basedOn == null && GamePresets.isPreset(sourceId)) {
            layout.basedOn = sourceId;
        }
        layout.name = uniqueName(layout.name == null || layout.name.isEmpty()
                ? context.getString(com.limelight.R.string.pocketpc_controls_imported_name) : layout.name);
        save(layout);
        return layout.id;
    }

    /** The layout shown last (for games with nothing remembered). */
    public String currentId() {
        String id = prefs.getString(KEY_CURRENT, null);
        if (id == null) {
            id = migratedLayout();
        }
        return exists(id) ? id : DEFAULT_LAYOUT;
    }

    public void setCurrent(String id) {
        if (exists(id)) {
            prefs.edit().putString(KEY_CURRENT, id).apply();
        }
    }

    /**
     * The earlier on-screen controller had three modes (gamepad, keys, mouse); a mode chosen then becomes the layout
     * that does the same thing: keys → Roblox, mouse → Mouse only, gamepad → Gamepad.
     */
    private String migratedLayout() {
        SharedPreferences defaults = PreferenceManager.getDefaultSharedPreferences(context);
        if (!defaults.contains(StreamSafety.PREF_OVERLAY_MODE)) {
            return DEFAULT_LAYOUT;
        }
        int mode = defaults.getInt(StreamSafety.PREF_OVERLAY_MODE, 0);
        String id = mode == 2 ? GamePresets.ROBLOX : mode == 1 ? GamePresets.MOUSE : GamePresets.GAMEPAD;
        prefs.edit().putString(KEY_CURRENT, id).apply();
        defaults.edit().remove(StreamSafety.PREF_OVERLAY_MODE).apply();
        LimeLog.info("PocketPC: the on-screen controller's old mode " + mode + " became the " + id + " layout");
        return id;
    }

    private String newId() {
        return USER_PREFIX + UUID.randomUUID().toString().substring(0, 8);
    }

    private String defaultName(String id) {
        GameLayout preset = GamePresets.get(id);
        return preset != null ? preset.name : context.getString(com.limelight.R.string.pocketpc_controls_new_name);
    }

    /** "Name", or "Name 2", "Name 3"... when that name is taken. */
    private String uniqueName(String name) {
        String base = name.length() > 36 ? name.substring(0, 36) : name;
        String candidate = base;
        int n = 2;
        while (nameTaken(candidate)) {
            candidate = base + " " + n++;
        }
        return candidate;
    }

    private boolean nameTaken(String name) {
        for (GameLayout layout : all()) {
            if (layout.name.toLowerCase(Locale.ROOT).equals(name.toLowerCase(Locale.ROOT))) {
                return true;
            }
        }
        return false;
    }

    // ---- Which games had the controls on ----

    /** What was chosen for this game (a stream app or the program in front on the PC), or null. */
    public ControlsMemory.Choice remembered(String key) {
        return memory.get(key);
    }

    public void remember(String key, boolean on, String layoutId) {
        if (key == null) {
            return;
        }
        memory.remember(key, on, layoutId);
        saveMemory();
    }

    /** Every game forgotten (the Settings checkbox now applies to all of them). */
    public void forgetGames() {
        memory = ControlsMemory.fromJson(null);
        saveMemory();
    }

    /** After a stream with the controls on didn't end normally: nothing comes back on by itself. */
    public void turnAllOff() {
        memory.turnAllOff();
        saveMemory();
    }

    /**
     * "Reset settings": every game forgotten, the ready-made layouts back to the originals, the default layout chosen.
     * The person's own layouts are kept.
     */
    public static void resetAll(Context context) {
        SharedPreferences prefs = context.getApplicationContext().getSharedPreferences(FILE, Context.MODE_PRIVATE);
        ControlsStore store = new ControlsStore(context);
        for (String id : GamePresets.IDS) {
            store.saved.remove(id);
        }
        store.saveLayouts();
        prefs.edit().remove(KEY_MEMORY).remove(KEY_CURRENT).commit();
    }
}
