package com.pocketpc.app;

import android.app.AlertDialog;
import android.content.Context;
import android.graphics.Typeface;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.View;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.Switch;
import android.widget.TextView;

import com.limelight.R;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * Sound: what's playing (media keys), the main volume, which output you hear, the room's volume cap, Sonar's
 * channels, each app's volume and every output. Sliders send at most one command per {@link #SEND_INTERVAL_MS}
 * while dragged and the final value on release. While a slider is held, updates from the PC wait, so the list
 * can't be rebuilt under your finger.
 */
final class SoundPanel implements RemotePanel {
    private static final long SEND_INTERVAL_MS = 150;

    private final Context context;
    private final LinearLayout root;
    private final Commands commands;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final float density;

    private final List<View> controls = new ArrayList<>();
    /** Controls privacy mode is holding (unmuting the room): disabled while it's on. */
    private final Set<View> roomMutes = new HashSet<>();
    private final Map<String, Slider> sliders = new HashMap<>();
    private final Map<String, Toggle> toggles = new HashMap<>();
    private final Map<String, TextView> texts = new HashMap<>();
    private final Map<String, Button> buttons = new HashMap<>();

    private String structure;
    private JSONObject last;
    private JSONObject deferred;
    private int touching;
    private boolean enabled = true;
    private boolean held;

    SoundPanel(Context context, LinearLayout root, Commands commands) {
        this.context = context;
        this.root = root;
        this.commands = commands;
        this.density = context.getResources().getDisplayMetrics().density;
    }

    @Override
    public void render(JSONObject section) {
        if (touching > 0) {
            deferred = section;
            return;
        }
        deferred = null;
        last = section;
        String newStructure = structureOf(section);
        if (!newStructure.equals(structure)) {
            build(section);
            structure = newStructure;
        }
        update(section);
        refreshEnabled();
    }

    @Override
    public void setEnabled(boolean enabled) {
        this.enabled = enabled;
        refreshEnabled();
    }

    private void refreshEnabled() {
        for (View v : controls) {
            v.setEnabled(enabled && !(held && roomMutes.contains(v)));
        }
    }

    // ---- Layout ----

    /** What decides the layout: which outputs, apps, Sonar channels exist. Values don't. */
    private static String structureOf(JSONObject s) {
        StringBuilder key = new StringBuilder();
        key.append(s.optString("main")).append('|').append(has(s, "media")).append('|');
        JSONObject sonar = s.optJSONObject("sonar");
        if (sonar != null) {
            key.append(sonar.optString("mode"));
            JSONArray channels = sonar.optJSONArray("channels");
            for (int i = 0; channels != null && i < channels.length(); i++) {
                JSONObject c = channels.optJSONObject(i);
                if (c != null) {
                    key.append(c.optString("id")).append(has(c, "streamVolume")).append(',');
                }
            }
        }
        key.append('|').append(s.optString("sonarProblem")).append('|');
        appendIds(key, s.optJSONArray("apps"));
        key.append('|');
        appendIds(key, s.optJSONArray("outputs"));
        return key.toString();
    }

    private static void appendIds(StringBuilder key, JSONArray items) {
        for (int i = 0; items != null && i < items.length(); i++) {
            JSONObject o = items.optJSONObject(i);
            if (o != null) {
                key.append(o.optString("id")).append('=').append(o.optString("name")).append(';');
            }
        }
    }

    private void build(JSONObject s) {
        root.removeAllViews();
        controls.clear();
        roomMutes.clear();
        sliders.clear();
        toggles.clear();
        texts.clear();
        buttons.clear();

        JSONObject outputMain = output(s, s.optString("main"));

        // What's playing
        if (has(s, "media")) {
            texts.put("media", addText(""));
            LinearLayout row = new LinearLayout(context);
            row.setOrientation(LinearLayout.HORIZONTAL);
            addMediaButton(row, "previous", "⏮", R.string.pocketpc_sound_previous);
            addMediaButton(row, "playPause", "⏯", R.string.pocketpc_sound_play_pause);
            addMediaButton(row, "next", "⏭", R.string.pocketpc_sound_next);
            root.addView(row);
        }

        // Main volume
        if (outputMain == null) {
            addText(context.getString(R.string.pocketpc_sound_no_output));
        } else {
            final String mainId = s.optString("main");
            sliders.put("main", new Slider(value -> send("sound.setVolume", "output", mainId, "value", value)));
            toggles.put("mainMute", new Toggle(R.string.pocketpc_sound_mute,
                    on -> send("sound.setMute", "output", mainId, "muted", on)));
            if (outputMain.optBoolean("room")) {
                roomMutes.add(toggles.get("mainMute").view);
            }
        }
        TextView heldNote = addText(context.getString(R.string.pocketpc_sound_held));
        texts.put("held", heldNote);

        // Output switch
        Button playOn = new Button(context);
        playOn.setOnClickListener(v -> chooseOutput(false));
        root.addView(playOn);
        controls.add(playOn);
        buttons.put("playOn", playOn);

        // Volume cap
        addTitle(context.getString(R.string.pocketpc_sound_cap));
        toggles.put("capOn", new Toggle(R.string.pocketpc_sound_cap_on, on -> sendCap(on, -1)));
        Slider capLevel = new Slider(value -> sendCap(true, value));
        capLevel.format = value -> context.getString(R.string.pocketpc_sound_cap_level, Math.max(5, value));
        sliders.put("cap", capLevel);
        addSmall(context.getString(R.string.pocketpc_sound_cap_note));

        // Sonar
        JSONObject sonar = s.optJSONObject("sonar");
        if (sonar != null) {
            boolean streamer = "streamer".equals(sonar.optString("mode"));
            addTitle(context.getString(R.string.pocketpc_sound_sonar, context.getString(
                    streamer ? R.string.pocketpc_sound_sonar_streamer : R.string.pocketpc_sound_sonar_classic)));
            JSONArray channels = sonar.optJSONArray("channels");
            for (int i = 0; channels != null && i < channels.length(); i++) {
                JSONObject c = channels.optJSONObject(i);
                if (c == null) {
                    continue;
                }
                final String id = c.optString("id");
                sliders.put("sonar:" + id, new Slider(value -> sendSonar("sound.sonar.setVolume", id, null, "value", value)));
                toggles.put("sonarMute:" + id, new Toggle(R.string.pocketpc_sound_mute,
                        on -> sendSonar("sound.sonar.setMute", id, null, "muted", on)));
                if (streamer && has(c, "streamVolume")) {
                    sliders.put("sonarStream:" + id, new Slider(value -> sendSonar("sound.sonar.setVolume", id, "streaming", "value", value)));
                }
            }
        }
        if ("needs_update".equals(s.optString("sonarProblem"))) {
            addText(context.getString(R.string.pocketpc_sound_sonar_needs_update));
        }

        // Apps
        addTitle(context.getString(R.string.pocketpc_sound_apps));
        JSONArray apps = s.optJSONArray("apps");
        if (apps == null || apps.length() == 0) {
            addText(context.getString(R.string.pocketpc_sound_no_apps));
        }
        for (int i = 0; apps != null && i < apps.length(); i++) {
            JSONObject a = apps.optJSONObject(i);
            if (a == null) {
                continue;
            }
            final String id = a.optString("id");
            sliders.put("app:" + id, new Slider(value -> send("sound.setAppVolume", "app", id, "value", value)));
            toggles.put("appMute:" + id, new Toggle(R.string.pocketpc_sound_mute, on -> send("sound.setAppMute", "app", id, "muted", on)));
        }

        // Every output
        addTitle(context.getString(R.string.pocketpc_sound_outputs));
        JSONArray outputs = s.optJSONArray("outputs");
        for (int i = 0; outputs != null && i < outputs.length(); i++) {
            JSONObject o = outputs.optJSONObject(i);
            if (o == null) {
                continue;
            }
            final String id = o.optString("id");
            sliders.put("out:" + id, new Slider(value -> send("sound.setVolume", "output", id, "value", value)));
            Toggle mute = new Toggle(R.string.pocketpc_sound_mute, on -> send("sound.setMute", "output", id, "muted", on));
            toggles.put("outMute:" + id, mute);
            if (o.optBoolean("room")) {
                roomMutes.add(mute.view);
            }
            toggles.put("room:" + id, new Toggle(new CheckBox(context), R.string.pocketpc_sound_room,
                    on -> send("sound.setRoom", "output", id, "room", on)));
        }
    }

    private void update(JSONObject s) {
        held = s.optBoolean("held");
        texts.get("held").setVisibility(held ? View.VISIBLE : View.GONE);

        JSONObject media = s.optJSONObject("media");
        if (media != null && texts.containsKey("media")) {
            String title = media.isNull("title") ? "" : media.optString("title", "");
            String artist = media.isNull("artist") ? "" : media.optString("artist", "");
            String now = media.optString("app") + (title.isEmpty() ? "" : ": " + title) + (artist.isEmpty() ? "" : " · " + artist);
            texts.get("media").setText(media.optBoolean("playing") ? now : context.getString(R.string.pocketpc_sound_media_paused, now));
            buttons.get("previous").setVisibility(media.optBoolean("canPrevious", true) ? View.VISIBLE : View.INVISIBLE);
            buttons.get("next").setVisibility(media.optBoolean("canNext", true) ? View.VISIBLE : View.INVISIBLE);
        }

        JSONObject main = output(s, s.optString("main"));
        if (main != null && sliders.containsKey("main")) {
            sliders.get("main").show(context.getString(R.string.pocketpc_sound_volume, main.optString("name")), main.optInt("volume"));
            toggles.get("mainMute").show(main.optBoolean("muted"));
        }

        JSONObject playOn = s.optJSONObject("playOn");
        boolean viaSonar = playOn != null && "sonar".equals(playOn.optString("via"));
        JSONObject current = playOn == null ? null : output(s, playOn.optString("output"));
        String currentName = current == null ? context.getString(R.string.pocketpc_sound_play_on_none) : current.optString("name");
        buttons.get("playOn").setText(context.getString(
                viaSonar ? R.string.pocketpc_sound_play_on_sonar : R.string.pocketpc_sound_play_on_windows, currentName));

        JSONObject cap = s.optJSONObject("cap");
        if (cap != null) {
            toggles.get("capOn").show(cap.optBoolean("enabled"));
            sliders.get("cap").show("", cap.optInt("max"));
        }

        JSONObject sonar = s.optJSONObject("sonar");
        JSONArray channels = sonar == null ? null : sonar.optJSONArray("channels");
        for (int i = 0; channels != null && i < channels.length(); i++) {
            JSONObject c = channels.optJSONObject(i);
            if (c == null) {
                continue;
            }
            String id = c.optString("id");
            String name = channelName(id);
            show("sonar:" + id, context.getString(R.string.pocketpc_sound_sonar_you, name), c.optInt("volume"));
            show("sonarStream:" + id, context.getString(R.string.pocketpc_sound_sonar_stream, name), c.optInt("streamVolume"));
            Toggle mute = toggles.get("sonarMute:" + id);
            if (mute != null) {
                mute.show(c.optBoolean("muted"));
            }
        }

        JSONArray apps = s.optJSONArray("apps");
        for (int i = 0; apps != null && i < apps.length(); i++) {
            JSONObject a = apps.optJSONObject(i);
            if (a == null) {
                continue;
            }
            String id = a.optString("id");
            String name = a.optBoolean("playing") ? context.getString(R.string.pocketpc_sound_playing, a.optString("name")) : a.optString("name");
            // Where it plays (speakers, a Sonar channel, VB-Cable…): one slider moves it on all of them.
            JSONArray on = a.optJSONArray("outputNames");
            if (on != null && on.length() > 0) {
                StringBuilder where = new StringBuilder();
                for (int j = 0; j < on.length(); j++) {
                    if (j > 0) {
                        where.append(", ");
                    }
                    where.append(on.optString(j));
                }
                name = context.getString(R.string.pocketpc_sound_app_on, name, where.toString());
            }
            show("app:" + id, name, a.optInt("volume"));
            Toggle mute = toggles.get("appMute:" + id);
            if (mute != null) {
                mute.show(a.optBoolean("muted"));
            }
        }

        JSONArray outputs = s.optJSONArray("outputs");
        for (int i = 0; outputs != null && i < outputs.length(); i++) {
            JSONObject o = outputs.optJSONObject(i);
            if (o == null) {
                continue;
            }
            String id = o.optString("id");
            String kind = o.optString("kind");
            String name = o.optString("name")
                    + ("sonar".equals(kind) ? " · " + context.getString(R.string.pocketpc_sound_kind_sonar)
                    : "virtual".equals(kind) ? " · " + context.getString(R.string.pocketpc_sound_kind_virtual) : "");
            show("out:" + id, name, o.optInt("volume"));
            Toggle mute = toggles.get("outMute:" + id);
            if (mute != null) {
                mute.show(o.optBoolean("muted"));
                if (o.optBoolean("room")) {
                    roomMutes.add(mute.view);
                } else {
                    roomMutes.remove(mute.view);
                }
            }
            Toggle room = toggles.get("room:" + id);
            if (room != null) {
                room.show(o.optBoolean("room"));
                ((CheckBox) room.view).setText(o.optBoolean("roomAuto") ? R.string.pocketpc_sound_room_auto : R.string.pocketpc_sound_room);
            }
        }
    }

    private void show(String key, String name, int value) {
        Slider slider = sliders.get(key);
        if (slider != null) {
            slider.show(name, value);
        }
    }

    // ---- Output switch ----

    /** Lists the outputs to hear the sound on. With Sonar, Sonar's own devices aren't choices (it would loop). */
    private void chooseOutput(boolean windowsDefault) {
        if (last == null) {
            return;
        }
        JSONObject playOn = last.optJSONObject("playOn");
        final boolean viaSonar = !windowsDefault && playOn != null && "sonar".equals(playOn.optString("via"));
        JSONArray outputs = last.optJSONArray("outputs");
        final List<String> ids = new ArrayList<>();
        List<String> labels = new ArrayList<>();
        for (int i = 0; outputs != null && i < outputs.length(); i++) {
            JSONObject o = outputs.optJSONObject(i);
            if (o == null || (viaSonar && "sonar".equals(o.optString("kind")))) {
                continue;
            }
            ids.add(o.optString("id"));
            labels.add(o.optString("name"));
        }
        if (viaSonar) {
            labels.add(context.getString(R.string.pocketpc_sound_windows_default_instead));
        }
        new AlertDialog.Builder(context)
                .setTitle(context.getString(R.string.pocketpc_sound_choose_output))
                .setItems(labels.toArray(new String[0]), (d, which) -> {
                    if (which >= ids.size()) {
                        chooseOutput(true);
                        return;
                    }
                    try {
                        JSONObject args = new JSONObject().put("output", ids.get(which));
                        if (windowsDefault) {
                            args.put("via", "windows");
                        }
                        commands.send("sound.setOutput", args);
                    } catch (JSONException e) {
                        throw new IllegalStateException(e);
                    }
                })
                .show();
    }

    // ---- Sending ----

    private void send(String action, String idKey, String id, String valueKey, Object value) {
        try {
            commands.send(action, new JSONObject().put(idKey, id).put(valueKey, value));
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    private void sendSonar(String action, String channel, String mix, String valueKey, Object value) {
        try {
            JSONObject args = new JSONObject().put("channel", channel).put(valueKey, value);
            if (mix != null) {
                args.put("mix", mix);
            }
            commands.send(action, args);
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    /** {@code max} -1 keeps the current cap level. */
    private void sendCap(boolean on, int max) {
        try {
            JSONObject args = new JSONObject().put("enabled", on);
            if (max >= 0) {
                args.put("max", Math.max(5, max));
            }
            commands.send("sound.setCap", args);
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    private void addMediaButton(LinearLayout row, final String action, String symbol, int description) {
        Button button = new Button(context);
        button.setText(symbol);
        button.setContentDescription(context.getString(description));
        button.setOnClickListener(v -> {
            try {
                commands.send("sound.media", new JSONObject().put("action", action));
            } catch (JSONException e) {
                throw new IllegalStateException(e);
            }
        });
        row.addView(button, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        controls.add(button);
        buttons.put(action, button);
    }

    private String channelName(String id) {
        switch (id) {
            case "master":
                return context.getString(R.string.pocketpc_sound_ch_master);
            case "game":
                return context.getString(R.string.pocketpc_sound_ch_game);
            case "chatRender":
                return context.getString(R.string.pocketpc_sound_ch_chat);
            case "media":
                return context.getString(R.string.pocketpc_sound_ch_media);
            case "aux":
                return context.getString(R.string.pocketpc_sound_ch_aux);
            case "chatCapture":
                return context.getString(R.string.pocketpc_sound_ch_mic);
            default:
                return id;
        }
    }

    // ---- Controls ----

    private interface IntSender {
        void send(int value);
    }

    private interface BoolSender {
        void send(boolean on);
    }

    private interface Format {
        String label(int value);
    }

    /** A 0–100 slider with its label above. */
    private final class Slider implements SeekBar.OnSeekBarChangeListener {
        private final IntSender sender;
        private final SeekBar bar;
        private final TextView label;
        private String name = "";
        /** Null: "name: value %". */
        Format format;
        private boolean touched;
        private long lastSentAt;
        private int lastSent = -1;
        private final Runnable sendLatest = this::sendNow;

        Slider(IntSender sender) {
            this.sender = sender;
            label = new TextView(context);
            root.addView(label);
            bar = new SeekBar(context);
            bar.setMax(100);
            bar.setOnSeekBarChangeListener(this);
            bar.setPadding(dp(16), dp(4), dp(16), dp(8));
            root.addView(bar);
            controls.add(bar);
        }

        /** A value from the PC, with the name shown before it. */
        void show(String name, int percent) {
            this.name = name;
            bar.setProgress(percent);
            lastSent = percent;
            label.setText(labelFor(percent));
        }

        private String labelFor(int value) {
            return format != null ? format.label(value) : context.getString(R.string.pocketpc_sound_level, name, value);
        }

        @Override
        public void onProgressChanged(SeekBar seekBar, int progress, boolean fromUser) {
            if (!fromUser) {
                return;
            }
            label.setText(labelFor(progress));
            long wait = SEND_INTERVAL_MS - (SystemClock.uptimeMillis() - lastSentAt);
            ui.removeCallbacks(sendLatest);
            if (wait <= 0) {
                sendNow();
            } else {
                ui.postDelayed(sendLatest, wait);
            }
        }

        @Override
        public void onStartTrackingTouch(SeekBar seekBar) {
            if (!touched) {
                touched = true;
                touching++;
            }
        }

        @Override
        public void onStopTrackingTouch(SeekBar seekBar) {
            ui.removeCallbacks(sendLatest);
            sendNow();
            if (touched) {
                touched = false;
                touching--;
            }
            if (touching == 0 && deferred != null) {
                render(deferred);
            }
        }

        private void sendNow() {
            int value = bar.getProgress();
            if (value == lastSent) {
                return;
            }
            lastSent = value;
            lastSentAt = SystemClock.uptimeMillis();
            sender.send(value);
        }
    }

    /** A switch or check box that sends when the user flips it, never when the PC updates it. */
    private final class Toggle {
        final android.widget.CompoundButton view;
        private boolean updating;

        Toggle(int text, BoolSender sender) {
            this(new Switch(context), text, sender);
        }

        Toggle(android.widget.CompoundButton view, int text, final BoolSender sender) {
            this.view = view;
            view.setText(text);
            view.setOnCheckedChangeListener((button, checked) -> {
                if (!updating) {
                    sender.send(checked);
                }
            });
            root.addView(view);
            controls.add(view);
        }

        void show(boolean checked) {
            updating = true;
            view.setChecked(checked);
            updating = false;
        }
    }

    // ---- Helpers ----

    private void addTitle(String value) {
        TextView title = addText(value);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        title.setPadding(0, dp(12), 0, dp(2));
    }

    private TextView addText(String value) {
        TextView view = new TextView(context);
        view.setText(value);
        root.addView(view);
        return view;
    }

    private void addSmall(String value) {
        addText(value).setTextAppearance(android.R.style.TextAppearance_Small);
    }

    private static JSONObject output(JSONObject section, String id) {
        JSONArray outputs = section.optJSONArray("outputs");
        for (int i = 0; outputs != null && i < outputs.length(); i++) {
            JSONObject o = outputs.optJSONObject(i);
            if (o != null && o.optString("id").equals(id)) {
                return o;
            }
        }
        return null;
    }

    private static boolean has(JSONObject o, String key) {
        return o.has(key) && !o.isNull(key);
    }

    private int dp(int value) {
        return Math.round(value * density);
    }
}
