package com.pocketpc.app;

import android.content.Context;
import android.graphics.Typeface;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.Switch;
import android.widget.TextView;

import com.limelight.R;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * Screens: brightness, contrast and on/off per monitor (DDC/CI), plus "All screens" when there are several.
 * Sliders send at most one command per {@link #SEND_INTERVAL_MS} while dragged and the final value on release;
 * the PC writes only the latest value to the monitor. Updates from the PC never move a slider that's being touched.
 */
final class DisplayPanel implements RemotePanel {
    private static final long SEND_INTERVAL_MS = 150;
    private static final String ALL = "all";

    private final Context context;
    private final LinearLayout root;
    private final Commands commands;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final float density;
    private final Map<String, MonitorRow> rows = new LinkedHashMap<>();
    private final List<View> controls = new ArrayList<>();

    private String structure;
    private Level allScreens;
    private TextView status;
    private TextView lockedNote;
    private boolean enabled = true;
    /** Privacy mode is on: the PC refuses screen changes until it's off, so the controls are paused. */
    private boolean locked;

    DisplayPanel(Context context, LinearLayout root, Commands commands) {
        this.context = context;
        this.root = root;
        this.commands = commands;
        this.density = context.getResources().getDisplayMetrics().density;
    }

    @Override
    public void render(JSONObject section) {
        JSONArray monitors = section.optJSONArray("monitors");
        if (monitors == null) {
            monitors = new JSONArray();
        }
        String newStructure = structureOf(monitors);
        if (!newStructure.equals(structure)) {
            build(monitors);
            structure = newStructure;
        }
        locked = !section.isNull("locked") && section.optString("locked", "").length() > 0;
        lockedNote.setVisibility(locked ? View.VISIBLE : View.GONE);
        update(monitors, section.optBoolean("scanning", false));
        setEnabled(enabled);
    }

    @Override
    public void setEnabled(boolean enabled) {
        this.enabled = enabled;
        for (View v : controls) {
            v.setEnabled(enabled && !locked);
        }
    }

    // ---- Building ----

    /** What decides the layout: which monitors exist and what each can do. Values don't. */
    private static String structureOf(JSONArray monitors) {
        StringBuilder key = new StringBuilder();
        for (int i = 0; i < monitors.length(); i++) {
            JSONObject m = monitors.optJSONObject(i);
            if (m == null) {
                continue;
            }
            key.append(m.optString("id")).append('|').append(m.optString("name")).append('|')
                    .append(m.optBoolean("ddc")).append(has(m, "brightness")).append(has(m, "contrast"))
                    .append(m.optBoolean("canTurnOff")).append(';');
        }
        return key.toString();
    }

    private void build(JSONArray monitors) {
        root.removeAllViews();
        rows.clear();
        controls.clear();
        allScreens = null;

        status = text("");
        status.setVisibility(View.GONE);
        root.addView(status);

        lockedNote = text(context.getString(R.string.pocketpc_remote_display_locked));
        lockedNote.setVisibility(View.GONE);
        root.addView(lockedNote);

        int withBrightness = 0;
        for (int i = 0; i < monitors.length(); i++) {
            JSONObject m = monitors.optJSONObject(i);
            if (m != null && has(m, "brightness")) {
                withBrightness++;
            }
        }
        if (withBrightness >= 2) {
            TextView title = text(context.getString(R.string.pocketpc_remote_all_screens));
            title.setTypeface(Typeface.DEFAULT_BOLD);
            root.addView(title);
            allScreens = new Level(R.string.pocketpc_remote_brightness, "display.setBrightness", ALL);
        }

        for (int i = 0; i < monitors.length(); i++) {
            JSONObject m = monitors.optJSONObject(i);
            if (m != null) {
                MonitorRow row = new MonitorRow(m);
                rows.put(m.optString("id"), row);
            }
        }

        Button refresh = new Button(context);
        refresh.setText(R.string.pocketpc_remote_find_monitors);
        refresh.setOnClickListener(v -> commands.send("display.refresh", new JSONObject()));
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        params.topMargin = dp(8);
        root.addView(refresh, params);
        controls.add(refresh);

        setEnabled(enabled);
    }

    private void update(JSONArray monitors, boolean scanning) {
        if (monitors.length() == 0) {
            status.setText(scanning ? R.string.pocketpc_remote_finding_monitors : R.string.pocketpc_remote_no_monitors);
            status.setVisibility(View.VISIBLE);
        } else {
            status.setVisibility(View.GONE);
        }

        int sum = 0;
        int count = 0;
        for (int i = 0; i < monitors.length(); i++) {
            JSONObject m = monitors.optJSONObject(i);
            if (m == null) {
                continue;
            }
            MonitorRow row = rows.get(m.optString("id"));
            if (row != null) {
                row.update(m);
            }
            if (has(m, "brightness")) {
                sum += m.optInt("brightness");
                count++;
            }
        }
        if (allScreens != null && count > 0) {
            allScreens.show(Math.round((float) sum / count));
        }
    }

    // ---- One monitor ----

    private final class MonitorRow {
        private final String id;
        private final Level brightness;
        private final Level contrast;
        private final Switch power;
        private final TextView note;
        private boolean updatingSwitch;

        MonitorRow(JSONObject m) {
            id = m.optString("id");

            String connection = m.isNull("connection") ? null : m.optString("connection", null);
            String heading = m.optString("name") + (connection == null ? "" : " · " + connection)
                    + (m.optBoolean("primary") ? " · " + context.getString(R.string.pocketpc_remote_main_screen) : "");
            TextView title = text(heading);
            title.setTypeface(Typeface.DEFAULT_BOLD);
            title.setPadding(0, dp(12), 0, dp(2));
            root.addView(title);

            boolean ddc = m.optBoolean("ddc");
            brightness = ddc && has(m, "brightness") ? new Level(R.string.pocketpc_remote_brightness, "display.setBrightness", id) : null;
            contrast = ddc && has(m, "contrast") ? new Level(R.string.pocketpc_remote_contrast, "display.setContrast", id) : null;

            if (ddc && m.optBoolean("canTurnOff")) {
                power = new Switch(context);
                power.setText(R.string.pocketpc_remote_screen_on);
                power.setOnCheckedChangeListener((button, checked) -> {
                    if (updatingSwitch) {
                        return;
                    }
                    try {
                        commands.send("display.setPower", new JSONObject().put("monitor", id).put("on", checked));
                    } catch (JSONException e) {
                        throw new IllegalStateException(e);
                    }
                });
                root.addView(power);
                controls.add(power);
                TextView powerNote = text(context.getString("DisplayPort".equals(connection)
                        ? R.string.pocketpc_remote_power_note_dp
                        : R.string.pocketpc_remote_power_note));
                powerNote.setTextAppearance(android.R.style.TextAppearance_Small);
                root.addView(powerNote);
            } else {
                power = null;
            }

            note = text("");
            note.setVisibility(View.GONE);
            root.addView(note);

            if (!ddc) {
                note.setText(noDdcText(m.isNull("noDdcReason") ? "" : m.optString("noDdcReason")));
                note.setVisibility(View.VISIBLE);
            } else if (brightness == null && contrast == null && power == null) {
                note.setText(R.string.pocketpc_remote_ddc_nothing);
                note.setVisibility(View.VISIBLE);
            }
        }

        void update(JSONObject m) {
            if (brightness != null && has(m, "brightness")) {
                brightness.show(m.optInt("brightness"));
            }
            if (contrast != null && has(m, "contrast")) {
                contrast.show(m.optInt("contrast"));
            }
            if (power != null && has(m, "on")) {
                updatingSwitch = true;
                power.setChecked(m.optBoolean("on", true));
                updatingSwitch = false;
            } else if (power != null && !has(m, "on")) {
                updatingSwitch = true;
                power.setChecked(true);
                updatingSwitch = false;
            }
            if (!m.optBoolean("ddc")) {
                // The PC asks a silent screen again a few times (it may have been waking up); say so until it gives up.
                String reason = noDdcText(m.isNull("noDdcReason") ? "" : m.optString("noDdcReason"));
                note.setText(m.optBoolean("ddcRetrying")
                        ? context.getString(R.string.pocketpc_remote_ddc_retrying) + "\n" + reason
                        : reason);
                note.setVisibility(View.VISIBLE);
            } else if (has(m, "error")) {
                note.setText(R.string.pocketpc_remote_monitor_no_reply);
                note.setVisibility(View.VISIBLE);
            } else if ("not_confirmed".equals(m.optString("verified"))) {
                // Verify, don't assume: the screen was asked for the values again and didn't report the change.
                String detail = m.isNull("verifyDetail") ? "" : m.optString("verifyDetail");
                note.setText(context.getString(R.string.pocketpc_remote_not_confirmed, detail));
                note.setVisibility(View.VISIBLE);
            } else if (brightness != null || contrast != null || power != null) {
                note.setVisibility(View.GONE);
            }
        }
    }

    private String noDdcText(String reason) {
        if (reason.startsWith("built_in")) {
            return context.getString(R.string.pocketpc_remote_no_ddc_built_in);
        }
        if (reason.startsWith("virtual")) {
            return context.getString(R.string.pocketpc_remote_no_ddc_virtual);
        }
        return context.getString(R.string.pocketpc_remote_no_ddc);
    }

    // ---- A 0–100 % slider ----

    private final class Level implements SeekBar.OnSeekBarChangeListener {
        private final String action;
        private final String monitor;
        private final SeekBar bar;
        private final TextView label;
        private final int labelRes;
        private boolean touching;
        private long lastSentAt;
        private int lastSent = -1;
        private final Runnable sendLatest = this::sendNow;

        Level(int labelRes, String action, String monitor) {
            this.labelRes = labelRes;
            this.action = action;
            this.monitor = monitor;

            label = text(context.getString(labelRes, 0));
            root.addView(label);
            bar = new SeekBar(context);
            bar.setMax(100);
            bar.setOnSeekBarChangeListener(this);
            bar.setPadding(dp(16), dp(4), dp(16), dp(8));
            root.addView(bar);
            controls.add(bar);
        }

        /** A value from the PC; ignored while the user is dragging this slider. */
        void show(int percent) {
            if (touching) {
                return;
            }
            bar.setProgress(percent);
            label.setText(context.getString(labelRes, percent));
        }

        @Override
        public void onProgressChanged(SeekBar seekBar, int progress, boolean fromUser) {
            label.setText(context.getString(labelRes, progress));
            if (!fromUser) {
                return;
            }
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
            touching = true;
        }

        @Override
        public void onStopTrackingTouch(SeekBar seekBar) {
            touching = false;
            ui.removeCallbacks(sendLatest);
            sendNow();
        }

        private void sendNow() {
            int value = bar.getProgress();
            if (value == lastSent) {
                return;
            }
            lastSent = value;
            lastSentAt = SystemClock.uptimeMillis();
            try {
                commands.send(action, new JSONObject().put("monitor", monitor).put("value", value));
            } catch (JSONException e) {
                throw new IllegalStateException(e);
            }
        }
    }

    // ---- Helpers ----

    private static boolean has(JSONObject o, String key) {
        return o.has(key) && !o.isNull(key);
    }

    private TextView text(String value) {
        TextView view = new TextView(context);
        view.setText(value);
        return view;
    }

    private int dp(int value) {
        return Math.round(value * density);
    }
}
