package com.pocketpc.app;

import android.app.AlertDialog;
import android.content.Context;
import android.graphics.Typeface;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.Gravity;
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
 * Screens: brightness, contrast and on/off per monitor, plus "All screens" when there are several.
 * Brightness goes through the monitor's own control (DDC/CI) or Windows dimming, whichever the PC uses for that
 * monitor; "Change" picks it. The PC switches a monitor to Windows dimming by itself when the monitor ignores
 * brightness (or has no DDC/CI, like the MSI MAG 242F), and this panel says so. Windows dimming is the colour table
 * while Windows HDR is off and Windows' "SDR content brightness" while it's on; the PC checks each change by reading it
 * back, and the first time a way is used this panel asks whether the screen really got darker (the read-back can't see
 * the screen). With the colour table, Windows normally stops at about half; "Allow darker dimming" changes that.
 * Sliders send at most one command per {@link #SEND_INTERVAL_MS} while dragged and the final value on release;
 * the PC writes only the latest value to the monitor. Updates from the PC never move a slider that's being touched.
 */
final class DisplayPanel implements RemotePanel {
    private static final long SEND_INTERVAL_MS = 150;
    private static final String ALL = "all";
    private static final String VIA_MONITOR = "monitor";
    private static final String VIA_WINDOWS = "windows";
    /** The darkest Windows dimming the PC ever asks for; a higher floor is this PC's own limit and is shown. */
    private static final int LOWEST_WINDOWS_DIMMING = 20;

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
    /** Windows' limit on colour-table dimming: "default" (about half), "full" or null (the PC doesn't say). */
    private String gammaRange;
    /** Darker dimming was allowed and counts after the PC restarts. */
    private boolean gammaRangeRestart;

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
        gammaRange = section.isNull("gammaRange") ? null : section.optString("gammaRange", null);
        gammaRangeRestart = section.optBoolean("gammaRangeRestart", false);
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
            JSONArray methods = m.optJSONArray("brightnessMethods");
            key.append(m.optString("id")).append('|').append(m.optString("name")).append('|')
                    .append(m.optBoolean("ddc")).append(brightnessVia(m)).append(has(m, "contrast"))
                    .append(m.optBoolean("canTurnOff")).append(methods == null ? "-" : methods.toString()).append(';');
        }
        return key.toString();
    }

    /**
     * How this monitor's brightness slider works: "monitor" (DDC/CI) or "windows" (Windows dimming), null when it
     * has none. A PC from before Windows dimming only sends {@code ddc} and {@code brightness}.
     */
    static String brightnessVia(JSONObject m) {
        if (m.has("brightnessVia")) {
            return m.isNull("brightnessVia") ? null : m.optString("brightnessVia", null);
        }
        return m.optBoolean("ddc") && has(m, "brightness") ? VIA_MONITOR : null;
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
            if (m != null && brightnessVia(m) != null) {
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
            if (brightnessVia(m) != null && has(m, "brightness")) {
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
        private final String name;
        private final String via;
        private final Level brightness;
        private final TextView method;
        private final Level contrast;
        private final Switch power;
        private final TextView note;
        /** "Did the screen get darker?" with Yes / No (see {@link #askIfDarker}). */
        private final LinearLayout darkerQuestion;
        /** Lets colour-table dimming go further than Windows' usual half (asks on the PC). */
        private final Button allowDarker;
        private JSONArray methods;
        private String choice = "auto";
        private boolean updatingSwitch;

        MonitorRow(JSONObject m) {
            id = m.optString("id");
            name = m.optString("name");

            String connection = m.isNull("connection") ? null : m.optString("connection", null);
            String heading = name + (connection == null ? "" : " · " + connection)
                    + (m.optBoolean("primary") ? " · " + context.getString(R.string.pocketpc_remote_main_screen) : "");
            TextView title = text(heading);
            title.setTypeface(Typeface.DEFAULT_BOLD);
            title.setPadding(0, dp(12), 0, dp(2));
            root.addView(title);

            boolean ddc = m.optBoolean("ddc");
            via = brightnessVia(m);
            brightness = via != null ? new Level(R.string.pocketpc_remote_brightness, "display.setBrightness", id) : null;

            // How the brightness slider works, with "Change" when there's a choice (a PC that can do Windows dimming).
            methods = m.optJSONArray("brightnessMethods");
            if (brightness != null && methods != null) {
                LinearLayout line = new LinearLayout(context);
                line.setOrientation(LinearLayout.HORIZONTAL);
                line.setGravity(Gravity.CENTER_VERTICAL);
                method = text("");
                method.setTextAppearance(android.R.style.TextAppearance_Small);
                line.addView(method, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
                if (methods.length() > 2) {
                    Button change = new Button(context);
                    change.setText(R.string.pocketpc_remote_brightness_change);
                    change.setOnClickListener(v -> chooseMethod());
                    line.addView(change);
                    controls.add(change);
                }
                root.addView(line);
            } else {
                method = null;
            }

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

            if (VIA_WINDOWS.equals(via) || (methods != null && methods.toString().contains(VIA_WINDOWS))) {
                darkerQuestion = new LinearLayout(context);
                darkerQuestion.setOrientation(LinearLayout.HORIZONTAL);
                darkerQuestion.setGravity(Gravity.CENTER_VERTICAL);
                TextView question = text(context.getString(R.string.pocketpc_remote_dimming_question));
                darkerQuestion.addView(question, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
                Button yes = new Button(context);
                yes.setText(R.string.pocketpc_remote_dimming_yes);
                yes.setOnClickListener(v -> confirmDimming(true));
                darkerQuestion.addView(yes);
                controls.add(yes);
                Button no = new Button(context);
                no.setText(R.string.pocketpc_remote_dimming_no);
                no.setOnClickListener(v -> confirmDimming(false));
                darkerQuestion.addView(no);
                controls.add(no);
                darkerQuestion.setVisibility(View.GONE);
                root.addView(darkerQuestion);

                allowDarker = new Button(context);
                allowDarker.setText(R.string.pocketpc_remote_allow_darker);
                allowDarker.setOnClickListener(v -> askAllowDarker());
                allowDarker.setVisibility(View.GONE);
                root.addView(allowDarker, new LinearLayout.LayoutParams(
                        LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT));
                controls.add(allowDarker);
            } else {
                darkerQuestion = null;
                allowDarker = null;
            }

            if (!ddc && brightness == null) {
                note.setText(noDdcText(m.isNull("noDdcReason") ? "" : m.optString("noDdcReason")));
                note.setVisibility(View.VISIBLE);
            } else if (ddc && brightness == null && contrast == null && power == null) {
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

            JSONArray latest = m.optJSONArray("brightnessMethods");
            if (latest != null) {
                methods = latest;
            }
            choice = m.optString("brightnessMethod", "auto");
            if (method != null) {
                method.setText(methodLine(m));
            }

            String detail = m.isNull("errorDetail") ? null : m.optString("errorDetail", null);
            String windowsError = m.isNull("windowsError") ? null : m.optString("windowsError", null);
            boolean ddc = m.optBoolean("ddc");
            String noDdc = noDdcText(m.isNull("noDdcReason") ? "" : m.optString("noDdcReason"));
            String text = null;
            if (m.optBoolean("brightnessIgnored")) {
                // The PC gave up on the monitor's own brightness: say why, and how to try it again.
                text = context.getString(R.string.pocketpc_remote_brightness_ignored, name);
            } else if (windowsError != null) {
                text = windowsErrorText(windowsError);
            } else if (!ddc) {
                // The PC asks a silent screen again a few times (it may have been waking up); say so until it gives up.
                String reason = VIA_WINDOWS.equals(via) ? context.getString(R.string.pocketpc_remote_no_ddc_windows) : noDdc;
                text = m.optBoolean("ddcRetrying")
                        ? context.getString(R.string.pocketpc_remote_ddc_retrying) + "\n" + reason
                        : reason;
            } else if (has(m, "error")) {
                text = context.getString(R.string.pocketpc_remote_monitor_no_reply)
                        + (detail == null ? "" : "\n" + context.getString(R.string.pocketpc_remote_windows_said, detail));
            } else if ("not_confirmed".equals(m.optString("verified"))) {
                // Verify, don't assume: the screen was asked for the values again and didn't report the change.
                String verifyDetail = m.isNull("verifyDetail") ? "" : m.optString("verifyDetail");
                text = context.getString(R.string.pocketpc_remote_not_confirmed, verifyDetail);
                if (VIA_MONITOR.equals(via) && methods != null && methods.length() > 2) {
                    text += "\n" + context.getString(R.string.pocketpc_remote_brightness_try_windows);
                }
            }
            // Windows dimming: what the user said about it, and Windows HDR switched off by PocketPC (or not back on).
            String way = m.isNull("dimmingWay") ? null : m.optString("dimmingWay", null);
            boolean dimmed = VIA_WINDOWS.equals(via) && has(m, "brightness") && m.optInt("brightness") < 100;
            Boolean confirmed = has(m, "dimmingConfirmed") ? m.optBoolean("dimmingConfirmed") : null;
            if (VIA_WINDOWS.equals(via) && Boolean.FALSE.equals(confirmed) && windowsError == null) {
                text = join(text, context.getString("sdrWhite".equals(way)
                        ? R.string.pocketpc_remote_dimming_not_seen_sdr_white
                        : R.string.pocketpc_remote_dimming_not_seen_color_table));
            }
            text = join(text, hdrNote(m));
            boolean tableLimited = VIA_WINDOWS.equals(via) && "colorTable".equals(way) && "default".equals(gammaRange)
                    && ((has(m, "windowsFloor") && m.optInt("windowsFloor") > LOWEST_WINDOWS_DIMMING) || Boolean.FALSE.equals(confirmed));
            if (VIA_WINDOWS.equals(via) && "colorTable".equals(way) && "full".equals(gammaRange) && gammaRangeRestart) {
                text = join(text, context.getString(R.string.pocketpc_remote_allow_darker_restart));
            }
            if (text != null) {
                note.setText(text);
                note.setVisibility(View.VISIBLE);
            } else if (brightness != null || contrast != null || power != null) {
                note.setVisibility(View.GONE);
            }
            if (darkerQuestion != null) {
                darkerQuestion.setVisibility(dimmed && confirmed == null && windowsError == null && way != null
                        ? View.VISIBLE : View.GONE);
            }
            if (allowDarker != null) {
                allowDarker.setVisibility(tableLimited ? View.VISIBLE : View.GONE);
            }
        }

        /** The answer to "Did the screen get darker?": the PC keeps it for this screen and this way of dimming. */
        private void confirmDimming(boolean worked) {
            if (darkerQuestion != null) {
                darkerQuestion.setVisibility(View.GONE);
            }
            try {
                commands.send("display.confirmDimming", new JSONObject().put("monitor", id).put("worked", worked));
            } catch (JSONException e) {
                throw new IllegalStateException(e);
            }
        }

        private void askAllowDarker() {
            new AlertDialog.Builder(context)
                    .setTitle(R.string.pocketpc_remote_allow_darker_title)
                    .setMessage(R.string.pocketpc_remote_allow_darker_message)
                    .setPositiveButton(R.string.pocketpc_remote_allow_darker_go,
                            (dialog, which) -> commands.send("display.allowDarkerDimming", new JSONObject()))
                    .setNegativeButton(android.R.string.cancel, null)
                    .show();
        }

        /** "Brightness: the screen's own (DDC/CI) · automatic", with the tip that fits it. */
        private String methodLine(JSONObject m) {
            String line;
            boolean sdrWhite = "sdrWhite".equals(m.isNull("dimmingWay") ? null : m.optString("dimmingWay", null));
            if (VIA_WINDOWS.equals(via) && sdrWhite) {
                // Windows HDR is on: dimming is Windows' "SDR content brightness" (80 nits at the lowest).
                line = has(m, "windowsFloor") && m.optInt("windowsFloor") > LOWEST_WINDOWS_DIMMING
                        ? context.getString(R.string.pocketpc_remote_brightness_via_sdr_white_floor, m.optInt("windowsFloor"))
                        : context.getString(R.string.pocketpc_remote_brightness_via_sdr_white);
            } else if (VIA_WINDOWS.equals(via)) {
                line = has(m, "windowsFloor") && m.optInt("windowsFloor") > LOWEST_WINDOWS_DIMMING
                        ? context.getString(R.string.pocketpc_remote_brightness_via_windows_floor, m.optInt("windowsFloor"))
                        : context.getString(R.string.pocketpc_remote_brightness_via_windows);
            } else {
                line = context.getString(R.string.pocketpc_remote_brightness_via_monitor);
            }
            if ("auto".equals(choice)) {
                line += " · " + context.getString(R.string.pocketpc_remote_brightness_automatic);
            }
            if (VIA_MONITOR.equals(via) && methods != null && methods.length() > 2) {
                line += "\n" + context.getString(R.string.pocketpc_remote_brightness_monitor_tip);
            } else if (VIA_WINDOWS.equals(via)) {
                line += "\n" + context.getString(sdrWhite
                        ? R.string.pocketpc_remote_brightness_sdr_white_tip
                        : R.string.pocketpc_remote_brightness_windows_tip);
            }
            return line;
        }

        private void chooseMethod() {
            if (methods == null) {
                return;
            }
            final String[] keys = new String[methods.length()];
            String[] labels = new String[methods.length()];
            int checked = 0;
            for (int i = 0; i < methods.length(); i++) {
                keys[i] = methods.optString(i);
                switch (keys[i]) {
                    case VIA_MONITOR:
                        labels[i] = context.getString(R.string.pocketpc_remote_brightness_choice_monitor);
                        break;
                    case VIA_WINDOWS:
                        labels[i] = context.getString(R.string.pocketpc_remote_brightness_choice_windows);
                        break;
                    default:
                        labels[i] = context.getString(R.string.pocketpc_remote_brightness_choice_auto);
                        break;
                }
                if (keys[i].equals(choice)) {
                    checked = i;
                }
            }
            new AlertDialog.Builder(context)
                    .setTitle(context.getString(R.string.pocketpc_remote_brightness_choice_title, name))
                    .setSingleChoiceItems(labels, checked, (dialog, which) -> {
                        dialog.dismiss();
                        if (keys[which].equals(choice)) {
                            return;
                        }
                        try {
                            commands.send("display.setBrightnessMethod",
                                    new JSONObject().put("monitor", id).put("method", keys[which]));
                        } catch (JSONException e) {
                            throw new IllegalStateException(e);
                        }
                    })
                    .setNegativeButton(android.R.string.cancel, null)
                    .show();
        }
    }

    /** Why Windows dimming didn't happen on this screen (the PC checked by reading it back). */
    private String windowsErrorText(String error) {
        switch (error) {
            case "gamma_unreadable":
                return context.getString(R.string.pocketpc_remote_windows_dim_unreadable);
            case "gamma_unavailable":
                return context.getString(R.string.pocketpc_remote_windows_dim_unavailable);
            case "sdr_white_refused":
                return context.getString(R.string.pocketpc_remote_sdr_white_refused);
            case "sdr_white_lowest":
                return context.getString(R.string.pocketpc_remote_sdr_white_lowest);
            case "sdr_white_unreadable":
                return context.getString(R.string.pocketpc_remote_sdr_white_unreadable);
            default:
                return context.getString(R.string.pocketpc_remote_windows_dim_refused);
        }
    }

    /** Windows HDR switched off by PocketPC for a clean SDR stream or privacy mode, or not back on yet. */
    private String hdrNote(JSONObject m) {
        String text = null;
        JSONArray heldBy = m.optJSONArray("hdrHeldBy");
        if (heldBy != null && heldBy.length() > 0) {
            boolean stream = heldBy.toString().contains("\"stream\"");
            boolean privacy = heldBy.toString().contains("\"privacy\"");
            text = context.getString(stream && privacy ? R.string.pocketpc_remote_hdr_held_both
                    : stream ? R.string.pocketpc_remote_hdr_held_stream : R.string.pocketpc_remote_hdr_held_privacy);
        }
        String error = m.isNull("hdrError") ? null : m.optString("hdrError", null);
        if ("hdr_off_refused".equals(error)) {
            text = join(text, context.getString(R.string.pocketpc_remote_hdr_off_refused));
        } else if ("hdr_on_refused".equals(error)) {
            text = join(text, context.getString(R.string.pocketpc_remote_hdr_on_refused));
        } else if ("hdr_on_waiting".equals(error)) {
            text = join(text, context.getString(R.string.pocketpc_remote_hdr_on_waiting));
        }
        return text;
    }

    private static String join(String first, String second) {
        if (second == null) {
            return first;
        }
        return first == null ? second : first + "\n" + second;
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
            // The PC may have stopped short of what was sent (Windows' dimming limit): the next drag sends again.
            if (percent != lastSent) {
                lastSent = -1;
            }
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
