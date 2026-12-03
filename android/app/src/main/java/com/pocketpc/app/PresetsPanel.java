package com.pocketpc.app;

import android.app.AlertDialog;
import android.app.TimePickerDialog;
import android.content.Context;
import android.graphics.Typeface;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Switch;
import android.widget.TextView;

import com.limelight.R;
import com.pocketpc.core.PairedPc;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.text.DateFormat;
import java.text.DateFormatSymbols;
import java.text.ParseException;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Locale;

/**
 * Presets: Away, Night and Normal in one tap each, what each one changes (with Edit), "Save current as Normal",
 * the schedules that apply them on the PC, and auto-Away (this phone's setting).
 */
final class PresetsPanel implements RemotePanel {
    /** What the Remote screen knows about the connection, for auto-Away. */
    interface AutoAwayHost {
        /** The PC this screen controls; null when none is paired. */
        PairedPc pc();

        /** True while connected to the PC on the home network (not through Tailscale). */
        boolean atHome();
    }

    private static final String[] PRESETS = {"away", "night", "normal"};
    private static final int[] PRESET_TITLES = {
            R.string.pocketpc_presets_away,
            R.string.pocketpc_presets_night,
            R.string.pocketpc_presets_normal,
    };

    private final Context context;
    private final Commands commands;
    private final AutoAwayHost host;
    private final float density;
    private final List<View> controls = new ArrayList<>();

    private final Button[] presetButtons = new Button[PRESETS.length];
    private final TextView status;
    private final LinearLayout presetList;
    private final Button saveNormal;
    private final LinearLayout scheduleList;
    private final Button addSchedule;
    private final Switch autoAway;
    private final TextView autoAwayNote;

    private boolean enabled = true;
    private boolean applying;
    private boolean updatingSwitches;
    /** The last section drawn: identical updates (other sections changing) don't rebuild the lists. */
    private String drawn;
    private JSONObject section = new JSONObject();

    PresetsPanel(Context context, LinearLayout root, Commands commands, AutoAwayHost host) {
        this.context = context;
        this.commands = commands;
        this.host = host;
        this.density = context.getResources().getDisplayMetrics().density;

        LinearLayout buttons = new LinearLayout(context);
        buttons.setOrientation(LinearLayout.HORIZONTAL);
        for (int i = 0; i < PRESETS.length; i++) {
            final String preset = PRESETS[i];
            Button button = new Button(context);
            button.setText(PRESET_TITLES[i]);
            button.setOnClickListener(v -> send("presets.apply", args("preset", preset)));
            buttons.addView(button, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
            presetButtons[i] = button;
        }
        root.addView(buttons);

        status = new TextView(context);
        status.setPadding(0, dp(4), 0, dp(4));
        root.addView(status);

        presetList = new LinearLayout(context);
        presetList.setOrientation(LinearLayout.VERTICAL);
        root.addView(presetList);

        saveNormal = new Button(context);
        saveNormal.setText(R.string.pocketpc_presets_save_normal);
        saveNormal.setOnClickListener(v -> new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_presets_save_normal)
                .setMessage(context.getString(R.string.pocketpc_presets_save_normal_message))
                .setPositiveButton(R.string.pocketpc_presets_save, (d, which) -> send("presets.saveNormal", new JSONObject()))
                .setNegativeButton(R.string.pocketpc_presets_cancel, null)
                .show());
        root.addView(saveNormal);

        TextView schedulesTitle = new TextView(context);
        schedulesTitle.setText(R.string.pocketpc_presets_schedules);
        schedulesTitle.setTypeface(Typeface.DEFAULT_BOLD);
        schedulesTitle.setPadding(0, dp(12), 0, 0);
        root.addView(schedulesTitle);

        scheduleList = new LinearLayout(context);
        scheduleList.setOrientation(LinearLayout.VERTICAL);
        root.addView(scheduleList);

        addSchedule = new Button(context);
        addSchedule.setText(R.string.pocketpc_presets_add_schedule);
        addSchedule.setOnClickListener(v -> addSchedule());
        root.addView(addSchedule);

        TextView scheduleNote = small(context.getString(R.string.pocketpc_presets_schedule_note));
        root.addView(scheduleNote);

        autoAway = new Switch(context);
        autoAway.setText(R.string.pocketpc_presets_auto_away);
        autoAway.setPadding(0, dp(12), 0, 0);
        autoAway.setOnCheckedChangeListener((button, checked) -> {
            if (updatingSwitches) {
                return;
            }
            PairedPc pc = host.pc();
            if (pc != null) {
                AutoAway.set(context, pc, checked, host.atHome());
            }
            showAutoAway();
        });
        root.addView(autoAway);

        autoAwayNote = small("");
        root.addView(autoAwayNote);
        showAutoAway();
    }

    @Override
    public void render(JSONObject section) {
        this.section = section;
        String applyingId = section.isNull("applying") ? null : section.optString("applying", null);
        applying = applyingId != null;
        showStatus(applyingId);
        showAutoAway();

        String text = section.toString();
        if (!text.equals(drawn)) {
            drawn = text;
            drawPresets();
            drawSchedules();
        }
        refreshEnabled();
    }

    @Override
    public void setEnabled(boolean enabled) {
        this.enabled = enabled;
        refreshEnabled();
    }

    private void refreshEnabled() {
        for (Button b : presetButtons) {
            b.setEnabled(enabled && !applying);
        }
        saveNormal.setEnabled(enabled);
        addSchedule.setEnabled(enabled && section.optJSONArray("schedules") != null
                && section.optJSONArray("schedules").length() < section.optInt("maxSchedules", 20));
        for (View v : controls) {
            v.setEnabled(enabled);
        }
        // Auto-Away is this phone's own setting: it can change while offline too.
    }

    // ---- Status ----

    private void showStatus(String applyingId) {
        if (applyingId != null) {
            status.setText(context.getString(R.string.pocketpc_presets_applying, title(applyingId)));
            return;
        }
        JSONObject last = section.optJSONObject("last");
        if (last == null) {
            status.setText("");
            return;
        }
        StringBuilder text = new StringBuilder(context.getString(R.string.pocketpc_presets_last,
                title(last.optString("preset")), time(last.optString("at")), last.optString("by")));
        JSONArray skipped = last.optJSONArray("skipped");
        if (skipped != null && skipped.length() > 0) {
            List<String> items = new ArrayList<>();
            for (int i = 0; i < skipped.length(); i++) {
                items.add(skippedText(skipped.optString(i)));
            }
            text.append('\n').append(context.getString(R.string.pocketpc_presets_skipped, join(items)));
        }
        status.setText(text.toString());
    }

    /** "brightness: privacy_on" → "brightness (privacy mode is on)". */
    private String skippedText(String item) {
        int colon = item.indexOf(": ");
        String what = colon < 0 ? item : item.substring(0, colon);
        String error = colon < 0 ? "" : item.substring(colon + 2);
        int whatText;
        if (what.startsWith("brightness ")) {
            whatText = R.string.pocketpc_presets_w_screen;
        } else {
            switch (what) {
                case "privacy":
                    whatText = R.string.pocketpc_presets_w_privacy;
                    break;
                case "cap":
                    whatText = R.string.pocketpc_presets_w_cap;
                    break;
                case "volume":
                    whatText = R.string.pocketpc_presets_w_volume;
                    break;
                case "keepAwake":
                    whatText = R.string.pocketpc_presets_w_awake;
                    break;
                case "nightLight":
                    whatText = R.string.pocketpc_presets_w_night;
                    break;
                case "doNotDisturb":
                    whatText = R.string.pocketpc_presets_w_dnd;
                    break;
                default:
                    whatText = R.string.pocketpc_presets_w_brightness;
                    break;
            }
        }
        String why;
        switch (error) {
            case "privacy_on":
                why = context.getString(R.string.pocketpc_presets_r_privacy_on);
                break;
            case "no_ddc":
                why = context.getString(R.string.pocketpc_presets_r_no_ddc);
                break;
            case "unknown_action":
            case "not_supported":
                why = context.getString(R.string.pocketpc_presets_r_unavailable);
                break;
            case "not_applied":
                why = context.getString(R.string.pocketpc_presets_r_not_applied);
                break;
            case "unknown_monitor":
                why = context.getString(R.string.pocketpc_presets_r_gone);
                break;
            default:
                why = error;
                break;
        }
        return context.getString(R.string.pocketpc_presets_skip_item, context.getString(whatText), why);
    }

    // ---- Presets ----

    private void drawPresets() {
        presetList.removeAllViews();
        controls.clear();
        JSONArray presets = section.optJSONArray("presets");
        if (presets == null) {
            return;
        }
        for (int i = 0; i < presets.length(); i++) {
            JSONObject preset = presets.optJSONObject(i);
            if (preset == null) {
                continue;
            }
            final String id = preset.optString("id");
            final JSONObject settings = preset.optJSONObject("settings") == null ? new JSONObject() : preset.optJSONObject("settings");

            LinearLayout row = new LinearLayout(context);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(android.view.Gravity.CENTER_VERTICAL);
            TextView summary = new TextView(context);
            summary.setText(context.getString(R.string.pocketpc_presets_summary, title(id), summary(settings)));
            row.addView(summary, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
            Button edit = new Button(context);
            edit.setText(R.string.pocketpc_presets_edit);
            edit.setOnClickListener(v -> editPreset(id, settings));
            row.addView(edit);
            controls.add(edit);
            presetList.addView(row);
        }
    }

    /** "privacy on · cap 20% · keep awake". */
    private String summary(JSONObject s) {
        List<String> parts = new ArrayList<>();
        if (s.has("privacy")) {
            parts.add(context.getString(s.optBoolean("privacy") ? R.string.pocketpc_presets_s_privacy_on : R.string.pocketpc_presets_s_privacy_off));
        }
        if (s.has("brightness")) {
            parts.add(context.getString(R.string.pocketpc_presets_s_brightness, s.optInt("brightness")));
        }
        if (s.has("monitors")) {
            parts.add(context.getString(R.string.pocketpc_presets_s_monitors));
        }
        if (s.has("volume")) {
            parts.add(context.getString(R.string.pocketpc_presets_s_volume, s.optInt("volume")));
        }
        if (s.has("cap")) {
            if (!s.optBoolean("cap")) {
                parts.add(context.getString(R.string.pocketpc_presets_s_cap_off));
            } else if (s.has("capMax")) {
                parts.add(context.getString(R.string.pocketpc_presets_s_cap, s.optInt("capMax")));
            } else {
                parts.add(context.getString(R.string.pocketpc_presets_s_cap_on));
            }
        }
        if (s.has("keepAwake")) {
            parts.add(context.getString(s.optBoolean("keepAwake") ? R.string.pocketpc_presets_s_awake_on : R.string.pocketpc_presets_s_awake_off));
        }
        if (s.has("nightLight")) {
            parts.add(context.getString(s.optBoolean("nightLight") ? R.string.pocketpc_presets_s_night_on : R.string.pocketpc_presets_s_night_off));
        }
        if (s.has("doNotDisturb")) {
            parts.add(context.getString(s.optBoolean("doNotDisturb") ? R.string.pocketpc_presets_s_dnd_on : R.string.pocketpc_presets_s_dnd_off));
        }
        if (parts.isEmpty()) {
            return context.getString(R.string.pocketpc_presets_nothing);
        }
        StringBuilder out = new StringBuilder();
        for (String part : parts) {
            if (out.length() > 0) {
                out.append(" · ");
            }
            out.append(part);
        }
        return out.toString();
    }

    /** One button per setting; each opens a short list of choices. Saved as a whole with Save. */
    private void editPreset(final String id, JSONObject current) {
        final JSONObject working;
        try {
            working = new JSONObject(current.toString());
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }

        LinearLayout list = new LinearLayout(context);
        list.setOrientation(LinearLayout.VERTICAL);
        list.setPadding(dp(16), dp(8), dp(16), 0);
        addOnOff(list, working, "privacy", R.string.pocketpc_presets_f_privacy);
        addPercent(list, working, "brightness", R.string.pocketpc_presets_f_brightness, 0);
        if (working.has("monitors")) {
            addMonitors(list, working);
        }
        addPercent(list, working, "volume", R.string.pocketpc_presets_f_volume, 0);
        addCap(list, working);
        addOnOff(list, working, "keepAwake", R.string.pocketpc_presets_f_awake);
        addOnOff(list, working, "nightLight", R.string.pocketpc_presets_f_night);
        addOnOff(list, working, "doNotDisturb", R.string.pocketpc_presets_f_dnd);
        ScrollView scroll = new ScrollView(context);
        scroll.addView(list);

        new AlertDialog.Builder(context)
                .setTitle(context.getString(R.string.pocketpc_presets_edit_title, title(id)))
                .setView(scroll)
                .setPositiveButton(R.string.pocketpc_presets_save, (d, which) -> {
                    try {
                        send("presets.update", new JSONObject().put("preset", id).put("settings", working));
                    } catch (JSONException e) {
                        throw new IllegalStateException(e);
                    }
                })
                .setNeutralButton(R.string.pocketpc_presets_reset, (d, which) -> send("presets.reset", args("preset", id)))
                .setNegativeButton(R.string.pocketpc_presets_cancel, null)
                .show();
    }

    private interface Choices {
        String[] labels();

        /** Applies choice {@code which} to the working settings. */
        void choose(int which) throws JSONException;

        /** The current value, as shown on the button. */
        String current();
    }

    private void addChoice(LinearLayout list, final int label, final Choices choices) {
        final Button button = new Button(context);
        button.setText(context.getString(R.string.pocketpc_presets_row, context.getString(label), choices.current()));
        button.setOnClickListener(v -> new AlertDialog.Builder(context)
                .setTitle(label)
                .setItems(choices.labels(), (d, which) -> {
                    try {
                        choices.choose(which);
                    } catch (JSONException e) {
                        throw new IllegalStateException(e);
                    }
                    button.setText(context.getString(R.string.pocketpc_presets_row, context.getString(label), choices.current()));
                })
                .show());
        list.addView(button);
    }

    private void addOnOff(LinearLayout list, final JSONObject s, final String key, int label) {
        addChoice(list, label, new Choices() {
            @Override
            public String[] labels() {
                return new String[]{leave(), context.getString(R.string.pocketpc_presets_v_on), context.getString(R.string.pocketpc_presets_v_off)};
            }

            @Override
            public void choose(int which) throws JSONException {
                if (which == 0) {
                    s.remove(key);
                } else {
                    s.put(key, which == 1);
                }
            }

            @Override
            public String current() {
                if (!s.has(key)) {
                    return leave();
                }
                return context.getString(s.optBoolean(key) ? R.string.pocketpc_presets_v_on : R.string.pocketpc_presets_v_off);
            }
        });
    }

    /** Leave, then 0–100 % in steps of 10 (from {@code min}). */
    private void addPercent(LinearLayout list, final JSONObject s, final String key, int label, final int min) {
        addChoice(list, label, new Choices() {
            @Override
            public String[] labels() {
                List<String> labels = new ArrayList<>();
                labels.add(leave());
                for (int v = min; v <= 100; v += 10) {
                    labels.add(context.getString(R.string.pocketpc_presets_v_percent, v));
                }
                return labels.toArray(new String[0]);
            }

            @Override
            public void choose(int which) throws JSONException {
                if (which == 0) {
                    s.remove(key);
                } else {
                    s.put(key, min + (which - 1) * 10);
                }
            }

            @Override
            public String current() {
                return s.has(key) ? context.getString(R.string.pocketpc_presets_v_percent, s.optInt(key)) : leave();
            }
        });
    }

    /** Leave, Off, or On at 10–80 %. */
    private void addCap(LinearLayout list, final JSONObject s) {
        addChoice(list, R.string.pocketpc_presets_f_cap, new Choices() {
            @Override
            public String[] labels() {
                List<String> labels = new ArrayList<>();
                labels.add(leave());
                labels.add(context.getString(R.string.pocketpc_presets_v_off));
                for (int v = 10; v <= 80; v += 10) {
                    labels.add(context.getString(R.string.pocketpc_presets_v_cap, v));
                }
                return labels.toArray(new String[0]);
            }

            @Override
            public void choose(int which) throws JSONException {
                if (which == 0) {
                    s.remove("cap");
                    s.remove("capMax");
                } else if (which == 1) {
                    s.put("cap", false);
                    s.remove("capMax");
                } else {
                    s.put("cap", true);
                    s.put("capMax", (which - 1) * 10);
                }
            }

            @Override
            public String current() {
                if (!s.has("cap")) {
                    return leave();
                }
                if (!s.optBoolean("cap")) {
                    return context.getString(R.string.pocketpc_presets_v_off);
                }
                return s.has("capMax")
                        ? context.getString(R.string.pocketpc_presets_v_cap, s.optInt("capMax"))
                        : context.getString(R.string.pocketpc_presets_v_on);
            }
        });
    }

    /** Brightness saved per screen by "Save current as Normal": keep or remove (it can't be edited by hand). */
    private void addMonitors(LinearLayout list, final JSONObject s) {
        final Object saved = s.opt("monitors");
        addChoice(list, R.string.pocketpc_presets_f_monitors, new Choices() {
            @Override
            public String[] labels() {
                return new String[]{context.getString(R.string.pocketpc_presets_v_keep), context.getString(R.string.pocketpc_presets_v_remove)};
            }

            @Override
            public void choose(int which) throws JSONException {
                if (which == 0) {
                    s.put("monitors", saved);
                } else {
                    s.remove("monitors");
                }
            }

            @Override
            public String current() {
                return context.getString(s.has("monitors") ? R.string.pocketpc_presets_v_keep : R.string.pocketpc_presets_v_remove);
            }
        });
    }

    // ---- Schedules ----

    private void drawSchedules() {
        scheduleList.removeAllViews();
        JSONArray schedules = section.optJSONArray("schedules");
        if (schedules == null) {
            return;
        }
        for (int i = 0; i < schedules.length(); i++) {
            final JSONObject schedule = schedules.optJSONObject(i);
            if (schedule == null) {
                continue;
            }

            LinearLayout row = new LinearLayout(context);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(android.view.Gravity.CENTER_VERTICAL);
            Switch on = new Switch(context);
            String text = context.getString(R.string.pocketpc_presets_schedule_row,
                    title(schedule.optString("preset")), schedule.optString("time"), daysText(schedule.optJSONArray("days")));
            String next = schedule.isNull("next") ? null : schedule.optString("next", null);
            if (next != null && schedule.optBoolean("enabled")) {
                text += " · " + context.getString(R.string.pocketpc_presets_next, dayAndTime(next));
            }
            on.setText(text);
            on.setChecked(schedule.optBoolean("enabled"));
            on.setOnCheckedChangeListener((button, checked) -> sendSchedule(schedule, "enabled", checked));
            row.addView(on, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
            controls.add(on);

            Button edit = new Button(context);
            edit.setText(R.string.pocketpc_presets_edit);
            edit.setOnClickListener(v -> editSchedule(schedule));
            row.addView(edit);
            controls.add(edit);
            scheduleList.addView(row);
        }
    }

    /** Each choice is sent at once (settings save themselves on the PC). */
    private void editSchedule(final JSONObject schedule) {
        String[] items = {
                context.getString(R.string.pocketpc_presets_schedule_preset, title(schedule.optString("preset"))),
                context.getString(R.string.pocketpc_presets_schedule_time, schedule.optString("time")),
                context.getString(R.string.pocketpc_presets_schedule_days, daysText(schedule.optJSONArray("days"))),
                context.getString(R.string.pocketpc_presets_schedule_delete),
        };
        new AlertDialog.Builder(context)
                .setItems(items, (d, which) -> {
                    switch (which) {
                        case 0:
                            choosePreset(preset -> sendSchedule(schedule, "preset", preset));
                            break;
                        case 1:
                            chooseTime(schedule.optString("time", "23:00"), time -> sendSchedule(schedule, "time", time));
                            break;
                        case 2:
                            chooseDays(schedule.optJSONArray("days"), days -> sendSchedule(schedule, "days", days));
                            break;
                        default:
                            send("presets.deleteSchedule", args("id", schedule.optString("id")));
                            break;
                    }
                })
                .show();
    }

    /** A new schedule: which preset, what time; every day, switched on. Days can be changed afterwards. */
    private void addSchedule() {
        choosePreset(preset -> chooseTime("23:00", time -> {
            try {
                JSONArray days = new JSONArray();
                for (int d = 0; d < 7; d++) {
                    days.put(d);
                }
                send("presets.setSchedule", new JSONObject().put("preset", preset).put("time", time)
                        .put("days", days).put("enabled", true));
            } catch (JSONException e) {
                throw new IllegalStateException(e);
            }
        }));
    }

    private void sendSchedule(JSONObject schedule, String key, Object value) {
        try {
            JSONObject args = new JSONObject()
                    .put("id", schedule.optString("id"))
                    .put("preset", schedule.optString("preset"))
                    .put("time", schedule.optString("time"))
                    .put("days", schedule.optJSONArray("days") == null ? new JSONArray() : schedule.optJSONArray("days"))
                    .put("enabled", schedule.optBoolean("enabled"));
            args.put(key, value);
            send("presets.setSchedule", args);
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    private interface Chosen<T> {
        void chosen(T value);
    }

    private void choosePreset(final Chosen<String> then) {
        String[] labels = new String[PRESETS.length];
        for (int i = 0; i < PRESETS.length; i++) {
            labels[i] = context.getString(PRESET_TITLES[i]);
        }
        new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_presets_choose_preset)
                .setItems(labels, (d, which) -> then.chosen(PRESETS[which]))
                .show();
    }

    private void chooseTime(String current, final Chosen<String> then) {
        int hour = 23;
        int minute = 0;
        try {
            hour = Integer.parseInt(current.substring(0, 2));
            minute = Integer.parseInt(current.substring(3, 5));
        } catch (RuntimeException e) {
            // keep 23:00
        }
        new TimePickerDialog(context, (picker, h, m) -> then.chosen(String.format(Locale.US, "%02d:%02d", h, m)),
                hour, minute, android.text.format.DateFormat.is24HourFormat(context)).show();
    }

    private void chooseDays(JSONArray current, final Chosen<JSONArray> then) {
        final String[] names = new String[7];
        final boolean[] checked = new boolean[7];
        String[] symbols = new DateFormatSymbols().getWeekdays(); // index 1 = Sunday
        for (int d = 0; d < 7; d++) {
            names[d] = symbols[d + 1];
            checked[d] = contains(current, d);
        }
        new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_presets_choose_days)
                .setMultiChoiceItems(names, checked, (d, which, isChecked) -> checked[which] = isChecked)
                .setPositiveButton(R.string.pocketpc_presets_ok, (d, which) -> {
                    JSONArray days = new JSONArray();
                    for (int i = 0; i < 7; i++) {
                        if (checked[i]) {
                            days.put(i);
                        }
                    }
                    then.chosen(days);
                })
                .setNegativeButton(R.string.pocketpc_presets_cancel, null)
                .show();
    }

    /** "every day", "weekdays", "weekends" or "Mon, Wed". 0 = Sunday. */
    private String daysText(JSONArray days) {
        boolean[] on = new boolean[7];
        int count = 0;
        for (int d = 0; d < 7; d++) {
            on[d] = contains(days, d);
            count += on[d] ? 1 : 0;
        }
        if (count == 7) {
            return context.getString(R.string.pocketpc_presets_every_day);
        }
        if (count == 0) {
            return context.getString(R.string.pocketpc_presets_no_days);
        }
        if (count == 5 && !on[0] && !on[6]) {
            return context.getString(R.string.pocketpc_presets_weekdays);
        }
        if (count == 2 && on[0] && on[6]) {
            return context.getString(R.string.pocketpc_presets_weekends);
        }
        String[] symbols = new DateFormatSymbols().getShortWeekdays();
        List<String> names = new ArrayList<>();
        for (int d = 1; d <= 7; d++) {
            int day = d % 7; // Monday first, Sunday last
            if (on[day]) {
                names.add(symbols[day + 1]);
            }
        }
        return join(names);
    }

    private static boolean contains(JSONArray days, int day) {
        if (days == null) {
            return false;
        }
        for (int i = 0; i < days.length(); i++) {
            if (days.optInt(i, -1) == day) {
                return true;
            }
        }
        return false;
    }

    // ---- Auto-Away ----

    private void showAutoAway() {
        PairedPc pc = host.pc();
        String onFor = AutoAway.pcId(context);
        updatingSwitches = true;
        autoAway.setChecked(pc != null && pc.pcId.equals(onFor));
        updatingSwitches = false;
        if (pc == null) {
            autoAway.setEnabled(false);
            autoAwayNote.setText("");
            return;
        }
        boolean tailscale = AutoAway.hasTailscale(pc);
        autoAway.setEnabled(tailscale || pc.pcId.equals(onFor));
        if (!tailscale) {
            autoAwayNote.setText(R.string.pocketpc_presets_auto_away_no_tailscale);
        } else if (onFor != null && !onFor.equals(pc.pcId)) {
            PairedPc other = PairedPcStore.findById(context, onFor);
            autoAwayNote.setText(context.getString(R.string.pocketpc_presets_auto_away_other_pc, other == null ? "?" : other.name));
        } else {
            autoAwayNote.setText(context.getString(R.string.pocketpc_presets_auto_away_note, pc.name));
        }
    }

    // ---- Helpers ----

    private String title(String preset) {
        for (int i = 0; i < PRESETS.length; i++) {
            if (PRESETS[i].equals(preset)) {
                return context.getString(PRESET_TITLES[i]);
            }
        }
        return preset;
    }

    private String leave() {
        return context.getString(R.string.pocketpc_presets_v_leave);
    }

    private void send(String action, JSONObject args) {
        commands.send(action, args);
    }

    private static JSONObject args(String key, String value) {
        try {
            return new JSONObject().put(key, value);
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    private static Date parse(String iso) throws ParseException {
        String trimmed = iso.replaceFirst("(\\d{2}:\\d{2}:\\d{2})(\\.\\d+)?", "$1");
        return new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ssXXX", Locale.US).parse(trimmed);
    }

    /** "23:00" from the PC's ISO-8601 time; the raw text if it can't be read. */
    private static String time(String iso) {
        try {
            return DateFormat.getTimeInstance(DateFormat.SHORT).format(parse(iso));
        } catch (ParseException | IllegalArgumentException e) {
            return iso;
        }
    }

    /** "Mon 23:00". */
    private static String dayAndTime(String iso) {
        try {
            Date date = parse(iso);
            return new SimpleDateFormat("EEE", Locale.getDefault()).format(date) + " "
                    + DateFormat.getTimeInstance(DateFormat.SHORT).format(date);
        } catch (ParseException | IllegalArgumentException e) {
            return iso;
        }
    }

    private static String join(List<String> items) {
        StringBuilder out = new StringBuilder();
        for (String item : items) {
            if (out.length() > 0) {
                out.append(", ");
            }
            out.append(item);
        }
        return out.toString();
    }

    private TextView small(String text) {
        TextView view = new TextView(context);
        view.setTextAppearance(android.R.style.TextAppearance_Small);
        view.setText(text);
        return view;
    }

    private int dp(int value) {
        return Math.round(value * density);
    }
}
