package com.pocketpc.app;

import android.app.AlertDialog;
import android.content.Context;
import android.graphics.Color;
import android.graphics.Typeface;
import android.os.Handler;
import android.os.Looper;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.Switch;
import android.widget.TextView;

import com.limelight.R;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.text.DateFormat;
import java.text.ParseException;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Locale;

/**
 * Privacy mode: one big button to hide the screens and mute the room (and one tap to bring everything back exactly
 * as it was), the method used for each screen with a way to change it, whether the sound is muted, whether the RGB
 * lighting goes off too, and anything that went wrong.
 */
final class PrivacyPanel implements RemotePanel {
    /** How long the big button stays disabled waiting for the PC to confirm the change. */
    private static final long PENDING_TIMEOUT_MS = 15000;

    private final Context context;
    private final LinearLayout root;
    private final Commands commands;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final List<View> controls = new ArrayList<>();

    private final Button toggle;
    private final TextView status;
    private final TextView captureNote;
    private final LinearLayout monitorList;
    private final TextView notRestored;
    private final TextView hotkey;
    private final Switch muteSound;
    private final TextView soundNote;
    private final Switch lightsOff;
    private final TextView lightsNote;
    private boolean updatingSwitch;

    private boolean enabled = true;
    private boolean on;
    private boolean pending;
    private final Runnable pendingTimeout = () -> {
        pending = false;
        refreshEnabled();
    };

    PrivacyPanel(Context context, LinearLayout root, Commands commands) {
        this.context = context;
        this.root = root;
        this.commands = commands;
        float density = context.getResources().getDisplayMetrics().density;

        toggle = new Button(context);
        toggle.setOnClickListener(v -> {
            pending = true;
            refreshEnabled();
            ui.removeCallbacks(pendingTimeout);
            ui.postDelayed(pendingTimeout, PENDING_TIMEOUT_MS);
            try {
                commands.send("privacy.set", new JSONObject().put("on", !on));
            } catch (JSONException e) {
                throw new IllegalStateException(e);
            }
        });
        root.addView(toggle, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, Math.round(64 * density)));
        controls.add(toggle);

        status = new TextView(context);
        status.setPadding(0, Math.round(4 * density), 0, Math.round(4 * density));
        root.addView(status);

        captureNote = new TextView(context);
        captureNote.setTypeface(Typeface.DEFAULT_BOLD);
        captureNote.setTextColor(Color.rgb(210, 150, 0));
        captureNote.setPadding(0, 0, 0, Math.round(4 * density));
        captureNote.setVisibility(View.GONE);
        root.addView(captureNote);

        notRestored = new TextView(context);
        notRestored.setVisibility(View.GONE);
        root.addView(notRestored);

        monitorList = new LinearLayout(context);
        monitorList.setOrientation(LinearLayout.VERTICAL);
        root.addView(monitorList);

        hotkey = new TextView(context);
        hotkey.setTextAppearance(android.R.style.TextAppearance_Small);
        hotkey.setPadding(0, Math.round(8 * density), 0, 0);
        root.addView(hotkey);

        muteSound = new Switch(context);
        muteSound.setText(R.string.pocketpc_privacy_mute_sound);
        muteSound.setPadding(0, Math.round(8 * density), 0, 0);
        muteSound.setOnCheckedChangeListener((button, checked) -> {
            if (updatingSwitch) {
                return;
            }
            try {
                commands.send("privacy.setOptions", new JSONObject().put("muteSound", checked));
            } catch (JSONException e) {
                throw new IllegalStateException(e);
            }
        });
        root.addView(muteSound);

        soundNote = new TextView(context);
        soundNote.setTextAppearance(android.R.style.TextAppearance_Small);
        root.addView(soundNote);

        lightsOff = new Switch(context);
        lightsOff.setText(R.string.pocketpc_privacy_lights_off);
        lightsOff.setPadding(0, Math.round(8 * density), 0, 0);
        lightsOff.setVisibility(View.GONE);
        lightsOff.setOnCheckedChangeListener((button, checked) -> {
            if (updatingSwitch) {
                return;
            }
            try {
                commands.send("privacy.setOptions", new JSONObject().put("lightsOff", checked));
            } catch (JSONException e) {
                throw new IllegalStateException(e);
            }
        });
        root.addView(lightsOff);

        lightsNote = new TextView(context);
        lightsNote.setTextAppearance(android.R.style.TextAppearance_Small);
        lightsNote.setVisibility(View.GONE);
        root.addView(lightsNote);
    }

    @Override
    public void render(JSONObject section) {
        boolean wasOn = on;
        on = section.optBoolean("on");
        if (on != wasOn) {
            pending = false;
            ui.removeCallbacks(pendingTimeout);
        }

        toggle.setText(on ? R.string.pocketpc_privacy_turn_off : R.string.pocketpc_privacy_turn_on);
        status.setText(on ? onSince(section) : context.getString(R.string.pocketpc_privacy_off_status));
        hotkey.setText(context.getString(R.string.pocketpc_privacy_hotkey, section.optString("exitHotkey", "Ctrl+Alt+Shift+P")));

        // Sound (PocketPC on the PC from the Sound update on).
        boolean soundAvailable = section.optBoolean("soundAvailable");
        muteSound.setVisibility(soundAvailable ? View.VISIBLE : View.GONE);
        updatingSwitch = true;
        muteSound.setChecked(section.optBoolean("muteSound"));
        updatingSwitch = false;
        String soundProblem = section.isNull("soundProblem") ? null : section.optString("soundProblem", null);
        if (!soundAvailable) {
            soundNote.setText(section.has("soundAvailable") ? R.string.pocketpc_privacy_no_sound : R.string.pocketpc_privacy_sound_needs_newer_pc);
        } else if (soundProblem != null) {
            soundNote.setText(R.string.pocketpc_privacy_sound_failed);
        } else {
            soundNote.setText(on && section.optBoolean("soundHeld")
                    ? R.string.pocketpc_privacy_sound_held
                    : R.string.pocketpc_privacy_mute_sound_note);
        }

        renderLights(section);

        JSONArray missing = section.optJSONArray("notRestored");
        if (!on && missing != null && missing.length() > 0) {
            notRestored.setText(context.getString(R.string.pocketpc_privacy_not_restored, join(missing)));
            notRestored.setVisibility(View.VISIBLE);
        } else {
            notRestored.setVisibility(View.GONE);
        }

        monitorList.removeAllViews();
        controls.clear();
        controls.add(toggle);
        controls.add(muteSound);
        controls.add(lightsOff);
        JSONArray monitors = section.optJSONArray("monitors");
        if (monitors == null || monitors.length() == 0) {
            monitorList.addView(text(context.getString(R.string.pocketpc_remote_no_monitors)));
        } else {
            for (int i = 0; i < monitors.length(); i++) {
                JSONObject m = monitors.optJSONObject(i);
                if (m != null) {
                    addMonitor(m);
                }
            }
        }
        refreshEnabled();
    }

    /**
     * RGB off (PocketPC on the PC from the Polish update on): shown when the PC has SteelSeries GG or Logitech G HUB, or
     * while the option is on (so it can always be switched back off).
     */
    private void renderLights(JSONObject section) {
        JSONArray apps = section.optJSONArray("lightsApps");
        boolean hasApps = apps != null && apps.length() > 0;
        boolean option = section.optBoolean("lightsOff");
        boolean shown = hasApps || option;
        lightsOff.setVisibility(shown ? View.VISIBLE : View.GONE);
        lightsNote.setVisibility(shown ? View.VISIBLE : View.GONE);
        if (!shown) {
            return;
        }

        updatingSwitch = true;
        lightsOff.setChecked(option);
        updatingSwitch = false;

        String appNames = hasApps ? join(apps) : context.getString(R.string.pocketpc_privacy_lights_no_app);
        JSONArray failed = section.optJSONArray("lightsFailed");
        String summary;
        if (on && section.optBoolean("lightsHeld") && failed != null && failed.length() > 0) {
            summary = context.getString(R.string.pocketpc_privacy_lights_failed, join(failed));
        } else if (on && section.optBoolean("lightsHeld")) {
            summary = context.getString(R.string.pocketpc_privacy_lights_held, appNames);
        } else {
            summary = context.getString(R.string.pocketpc_privacy_lights_note, appNames);
        }

        // Each lighting app's own state, reason and fix (PocketPC on the PC from the hardware-test fixes on).
        StringBuilder text = new StringBuilder(summary);
        JSONArray status = section.optJSONArray("lightsStatus");
        for (int i = 0; status != null && i < status.length(); i++) {
            JSONObject app = status.optJSONObject(i);
            if (app == null) {
                continue;
            }
            text.append('\n').append(context.getString(R.string.pocketpc_privacy_light_line,
                    app.optString("app"), lightState(app.optString("state"))));
            String reason = app.isNull("reason") ? null : app.optString("reason", null);
            String fix = app.isNull("fix") ? null : app.optString("fix", null);
            if (reason != null && !reason.isEmpty()) {
                text.append(". ").append(reason);
            }
            if (fix != null && !fix.isEmpty()) {
                text.append(' ').append(context.getString(R.string.pocketpc_privacy_fix, fix));
            }
        }
        lightsNote.setText(text.toString());
    }

    private String lightState(String state) {
        switch (state) {
            case "ready":
                return context.getString(R.string.pocketpc_privacy_light_ready);
            case "confirmed":
                return context.getString(R.string.pocketpc_privacy_light_confirmed);
            case "sent_not_confirmed":
                return context.getString(R.string.pocketpc_privacy_light_sent);
            case "needs_setup":
                return context.getString(R.string.pocketpc_privacy_light_needs_setup);
            case "unavailable":
                return context.getString(R.string.pocketpc_privacy_light_unavailable);
            default:
                return context.getString(R.string.pocketpc_privacy_light_failed);
        }
    }

    /**
     * Warns while OBS streams or records: privacy mode hides the screens from the room only, and capture keeps
     * seeing the real desktop on purpose, so the stream or recording still shows it.
     */
    void setCaptureLive(boolean streaming, boolean recording) {
        if (streaming) {
            captureNote.setText(R.string.pocketpc_privacy_obs_live);
            captureNote.setVisibility(View.VISIBLE);
        } else if (recording) {
            captureNote.setText(R.string.pocketpc_privacy_obs_recording);
            captureNote.setVisibility(View.VISIBLE);
        } else {
            captureNote.setVisibility(View.GONE);
        }
    }

    @Override
    public void setEnabled(boolean enabled) {
        this.enabled = enabled;
        refreshEnabled();
    }

    private void refreshEnabled() {
        for (View v : controls) {
            v.setEnabled(enabled && !(v == toggle && pending));
        }
    }

    private void addMonitor(JSONObject m) {
        final String id = m.optString("id");
        final String name = m.optString("name");
        String method = m.optString("method");
        String choice = m.optString("choice", "auto");

        LinearLayout row = new LinearLayout(context);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(android.view.Gravity.CENTER_VERTICAL);

        TextView label = text(name + ": " + methodLabel(method)
                + ("auto".equals(choice) ? " (" + context.getString(R.string.pocketpc_privacy_auto_short) + ")" : ""));
        label.setTypeface(Typeface.DEFAULT_BOLD);
        row.addView(label, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));

        final JSONArray available = m.optJSONArray("available");
        if (available != null && available.length() > 1) {
            Button change = new Button(context);
            change.setText(R.string.pocketpc_privacy_change_method);
            change.setOnClickListener(v -> chooseMethod(id, name, available));
            row.addView(change);
            controls.add(change);
        }
        monitorList.addView(row);

        String problem = m.isNull("problem") ? null : m.optString("problem", null);
        if (problem != null) {
            monitorList.addView(text(problemText(problem)));
        } else if (m.optBoolean("dropsWhenOff") && "auto".equals(choice)) {
            monitorList.addView(text(context.getString(R.string.pocketpc_privacy_drops_note)));
        }

        // While on: what the PC checked for this screen ("verify, never assume").
        String state = m.isNull("state") ? null : m.optString("state", null);
        String detail = m.isNull("stateDetail") ? "" : m.optString("stateDetail", "");
        if (state != null) {
            String line;
            switch (state) {
                case "confirmed":
                    line = context.getString(R.string.pocketpc_privacy_state_confirmed);
                    break;
                case "failed":
                    line = context.getString(R.string.pocketpc_privacy_state_failed, detail);
                    break;
                default:
                    line = context.getString(R.string.pocketpc_privacy_state_sent, detail);
                    break;
            }
            if (m.has("gammaLevel") && !m.isNull("gammaLevel")) {
                line += " " + context.getString(R.string.pocketpc_privacy_gamma_level, m.optInt("gammaLevel"));
            }
            TextView view = text(line);
            view.setTextAppearance(android.R.style.TextAppearance_Small);
            monitorList.addView(view);
        }
    }

    private void chooseMethod(final String monitorId, String name, JSONArray available) {
        final String[] keys = new String[available.length()];
        String[] labels = new String[available.length()];
        for (int i = 0; i < available.length(); i++) {
            keys[i] = available.optString(i);
            labels[i] = "auto".equals(keys[i])
                    ? context.getString(R.string.pocketpc_privacy_method_auto)
                    : methodLabel(keys[i]);
        }
        new AlertDialog.Builder(context)
                .setTitle(context.getString(R.string.pocketpc_privacy_method_title, name))
                .setItems(labels, (d, which) -> {
                    try {
                        commands.send("privacy.setMethod", new JSONObject().put("monitor", monitorId).put("method", keys[which]));
                    } catch (JSONException e) {
                        throw new IllegalStateException(e);
                    }
                })
                .show();
    }

    private String methodLabel(String method) {
        switch (method) {
            case "off":
                return context.getString(R.string.pocketpc_privacy_method_off);
            case "dim":
                return context.getString(R.string.pocketpc_privacy_method_dim);
            case "gamma":
                return context.getString(R.string.pocketpc_privacy_method_gamma);
            case "dimGamma":
                return context.getString(R.string.pocketpc_privacy_method_dim_gamma);
            case "cover":
                return context.getString(R.string.pocketpc_privacy_method_cover);
            case "dimCover":
                return context.getString(R.string.pocketpc_privacy_method_dim_cover);
            default:
                return context.getString(R.string.pocketpc_privacy_method_none);
        }
    }

    private String problemText(String problem) {
        switch (problem) {
            case "dropped_when_off":
                return context.getString(R.string.pocketpc_privacy_problem_dropped);
            case "cover_failed":
                return context.getString(R.string.pocketpc_privacy_problem_cover_failed);
            case "cannot_hide":
                return context.getString(R.string.pocketpc_privacy_problem_cannot_hide);
            case "gamma_refused":
                return context.getString(R.string.pocketpc_privacy_problem_gamma_refused);
            case "gone":
                return context.getString(R.string.pocketpc_privacy_problem_gone);
            default:
                return problem;
        }
    }

    /** "On since 14:02 (Pixel)". The PC sends ISO-8601 with its own UTC offset. */
    private String onSince(JSONObject section) {
        String since = section.isNull("since") ? null : section.optString("since", null);
        String by = section.isNull("startedBy") ? "" : section.optString("startedBy", "");
        String time = "";
        if (since != null) {
            try {
                // e.g. 2026-12-03T14:02:11.1234567+01:00 → keep up to the seconds and the offset
                String trimmed = since.replaceFirst("(\\d{2}:\\d{2}:\\d{2})(\\.\\d+)?", "$1");
                Date date = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ssXXX", Locale.US).parse(trimmed);
                time = DateFormat.getTimeInstance(DateFormat.SHORT).format(date);
            } catch (ParseException | IllegalArgumentException e) {
                time = "";
            }
        }
        return context.getString(R.string.pocketpc_privacy_on_status, time, by);
    }

    private static String join(JSONArray names) {
        StringBuilder out = new StringBuilder();
        for (int i = 0; i < names.length(); i++) {
            if (i > 0) {
                out.append(", ");
            }
            out.append(names.optString(i));
        }
        return out.toString();
    }

    private TextView text(String value) {
        TextView view = new TextView(context);
        view.setText(value);
        return view;
    }
}
