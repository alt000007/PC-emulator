package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.TypedValue;
import android.view.HapticFeedbackConstants;
import android.view.View;
import android.view.Window;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.TextView;
import android.widget.Toast;

import com.limelight.LimeLog;
import com.limelight.R;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.RejectedExecutionException;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

/**
 * The one-tap Lock and the PC screens' brightness, beside the ⌨ Keyboard button on the stream and on the touchpad.
 * <ul>
 * <li>Lock: {@code power.lockNow}, at once (no question, no countdown: locking loses nothing and only protects the PC).
 * The phone says "locked" only when the PC confirmed that Windows locked.</li>
 * <li>Brightness: one slider, with − and +, for every screen that takes it, through its own control (DDC/CI) or
 * Windows dimming ({@code display.setBrightness} with {@code "all"}). After a change the phone asks the PC whether the
 * screen reported the new value back (or Windows took the dimming), and says what it found (verify, never assume).
 * When a screen ignores its own control, the PC switches it to Windows dimming and this window says so.</li>
 * </ul>
 * Both use the hosting screen's own connection to PocketPC on the PC ({@link Link}); requests run one at a time, in order.
 */
final class QuickControls {

    /** What the screen hosting the buttons provides. */
    interface Link {
        /** The connection to PocketPC on the PC right now, or null while there is none. */
        CompanionClient client();

        /** The paired PC's id (for its session token), or null while unknown. */
        String pcId();

        /** The PC's name, for messages. */
        String pcName();

        /** PocketPC on the phone has no session for this PC any more: unlock it the screen's own way (UI thread). */
        void needsUnlock();
    }

    /** While a slider is dragged, at most one command this often; the final value is always sent on release. */
    private static final long SEND_INTERVAL_MS = 150;
    /** When to ask whether the screen reported the change back (the PC reads it back right after writing). */
    private static final long VERIFY_AFTER_MS = 2000;
    private static final int STEP = 5;
    private static final String ALL = "all";

    private final Activity activity;
    private final Link link;
    private final Handler ui = new Handler(Looper.getMainLooper());
    /** One request at a time, in order; the thread goes away by itself when idle. */
    private final ThreadPoolExecutor worker;

    private boolean locking;
    private AlertDialog dialog;
    private Brightness brightness;

    QuickControls(Activity activity, Link link) {
        this.activity = activity;
        this.link = link;
        worker = new ThreadPoolExecutor(1, 1, 30, TimeUnit.SECONDS, new LinkedBlockingQueue<>(), r -> {
            Thread t = new Thread(r, "PocketPC quick controls");
            t.setDaemon(true);
            return t;
        });
        worker.allowCoreThreadTimeOut(true);
    }

    /** Closes the brightness window (the screen is going away or lost the PC). */
    void dismiss() {
        AlertDialog d = dialog;
        if (d != null) {
            try {
                d.dismiss();
            } catch (RuntimeException ignored) {
                // The window may already be gone.
            }
        }
        dialog = null;
        brightness = null;
    }

    // ---- Lock ----

    /** Locks the PC at once. {@code source}: the button, for the tap's feedback. */
    void lock(View source) {
        if (locking) {
            return;
        }
        final CompanionClient c = link.client();
        final String pcId = link.pcId();
        final String pcName = link.pcName();
        if (c == null || pcId == null) {
            toast(activity.getString(R.string.pocketpc_quick_not_connected, pcName));
            return;
        }
        locking = true;
        if (source != null) {
            source.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);
        }
        toast(activity.getString(R.string.pocketpc_quick_locking, pcName));
        boolean queued = run(() -> {
            String message = null;
            boolean unlock = false;
            try {
                Sessions.apply(c, pcId);
                JSONObject result = c.remoteCommand("power.lockNow", null);
                // Verify, never assume: "locked" only when the PC saw Windows lock.
                boolean confirmed = result != null && !result.isNull("locked") && result.optBoolean("locked", false);
                message = activity.getString(confirmed ? R.string.pocketpc_quick_locked : R.string.pocketpc_quick_lock_unconfirmed, pcName);
            } catch (CompanionException e) {
                if (e.needsUnlock() || e.needsPasskey()) {
                    Sessions.forget(pcId);
                    unlock = true;
                } else {
                    message = lockError(e, pcName);
                }
            } catch (IOException e) {
                LimeLog.info("PocketPC: one-tap lock: " + e.getMessage());
                message = activity.getString(R.string.pocketpc_quick_unreachable, pcName);
            }
            final String text = message;
            final boolean askUnlock = unlock;
            ui.post(() -> {
                locking = false;
                if (activity.isFinishing()) {
                    return;
                }
                if (askUnlock) {
                    link.needsUnlock();
                } else if (text != null) {
                    toast(text);
                }
            });
        });
        if (!queued) {
            locking = false;
        }
    }

    private String lockError(CompanionException e, String pcName) {
        if ("unknown_action".equals(e.error) || e.isRemoteUnsupported()) {
            return activity.getString(R.string.pocketpc_quick_lock_update_pc, pcName);
        }
        if ("device_error".equals(e.error)) {
            return activity.getString(R.string.pocketpc_quick_lock_refused);
        }
        if ("not_applied".equals(e.error)) {
            return activity.getString(R.string.pocketpc_quick_lock_not_confirmed, e.detail != null ? e.detail : e.error);
        }
        return commonError(e);
    }

    private String commonError(CompanionException e) {
        if (e.isRemoteNotAllowed()) {
            return activity.getString(R.string.pocketpc_quick_not_allowed);
        }
        if ("rate_limited".equals(e.error)) {
            return activity.getString(R.string.pocketpc_quick_busy);
        }
        return activity.getString(R.string.pocketpc_quick_failed, e.error);
    }

    // ---- Brightness ----

    /** Opens the brightness window (asks the PC for its screens first). */
    void showBrightness() {
        if (dialog != null && dialog.isShowing()) {
            return;
        }
        if (link.client() == null || link.pcId() == null) {
            toast(activity.getString(R.string.pocketpc_quick_not_connected, link.pcName()));
            return;
        }
        final Brightness shown = new Brightness();
        final AlertDialog d = new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_quick_brightness_title)
                .setView(shown.view)
                .setPositiveButton(R.string.pocketpc_quick_done, null)
                .create();
        d.setOnDismissListener(x -> {
            shown.closed();
            if (dialog == d) {
                dialog = null;
                brightness = null;
            }
        });
        brightness = shown;
        dialog = d;
        d.show();
        Window window = d.getWindow();
        if (window != null) {
            window.setDimAmount(0.25f); // the stream or touchpad stays visible behind it
        }
        shown.load();
    }

    /** The brightness window's content and what it sends. Everything here runs on the UI thread. */
    private final class Brightness implements SeekBar.OnSeekBarChangeListener {
        final LinearLayout view;
        private final TextView heading;
        private final TextView label;
        private final LinearLayout row;
        private final Button minus;
        private final SeekBar bar;
        private final Button plus;
        private final TextView note;
        private final Runnable sendLatest = this::sendNow;
        private final Runnable verifyLater = this::verify;

        private boolean closed;
        private boolean touching;
        private long lastSentAt;
        private int lastSent = -1;

        Brightness() {
            float density = activity.getResources().getDisplayMetrics().density;
            int pad = Math.round(20 * density);

            view = new LinearLayout(activity);
            view.setOrientation(LinearLayout.VERTICAL);
            view.setPadding(pad, pad / 2, pad, 0);

            heading = new TextView(activity);
            heading.setText(R.string.pocketpc_quick_brightness_loading);
            view.addView(heading);

            label = new TextView(activity);
            label.setTextSize(TypedValue.COMPLEX_UNIT_SP, 18);
            label.setPadding(0, pad / 2, 0, 0);
            label.setVisibility(View.GONE);
            view.addView(label);

            row = new LinearLayout(activity);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(android.view.Gravity.CENTER_VERTICAL);
            row.setVisibility(View.GONE);
            minus = new Button(activity);
            minus.setText("−");
            minus.setContentDescription(activity.getString(R.string.pocketpc_quick_brightness_down));
            minus.setOnClickListener(v -> step(-STEP));
            bar = new SeekBar(activity);
            bar.setMax(100);
            bar.setOnSeekBarChangeListener(this);
            plus = new Button(activity);
            plus.setText("+");
            plus.setContentDescription(activity.getString(R.string.pocketpc_quick_brightness_up));
            plus.setOnClickListener(v -> step(STEP));
            row.addView(minus, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT));
            row.addView(bar, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f));
            row.addView(plus, new LinearLayout.LayoutParams(LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT));
            view.addView(row);

            note = new TextView(activity);
            note.setPadding(0, pad / 2, 0, pad / 2);
            view.addView(note);
            setControlsEnabled(false);
        }

        void closed() {
            closed = true;
            ui.removeCallbacks(sendLatest);
            ui.removeCallbacks(verifyLater);
        }

        /** Asks the PC for its screens and what they're set to. */
        void load() {
            final CompanionClient c = link.client();
            final String pcId = link.pcId();
            if (c == null || pcId == null) {
                showProblem(activity.getString(R.string.pocketpc_quick_not_connected, link.pcName()));
                return;
            }
            run(() -> {
                try {
                    Sessions.apply(c, pcId);
                    final JSONObject display = c.remoteState().sections.optJSONObject("display");
                    ui.post(() -> {
                        if (!closed) {
                            show(display);
                        }
                    });
                } catch (CompanionException e) {
                    ui.post(() -> failed(e));
                } catch (IOException e) {
                    LimeLog.info("PocketPC: brightness: " + e.getMessage());
                    ui.post(() -> {
                        if (!closed) {
                            showProblem(activity.getString(R.string.pocketpc_quick_unreachable, link.pcName()));
                        }
                    });
                }
            });
        }

        private void show(JSONObject display) {
            if (display == null) {
                showProblem(activity.getString(R.string.pocketpc_quick_brightness_update_pc, link.pcName()));
                return;
            }
            JSONArray monitors = display.optJSONArray("monitors");
            if (monitors == null) {
                monitors = new JSONArray();
            }
            List<JSONObject> capable = new ArrayList<>();
            StringBuilder others = new StringBuilder();
            for (int i = 0; i < monitors.length(); i++) {
                JSONObject m = monitors.optJSONObject(i);
                if (m == null) {
                    continue;
                }
                if (DisplayPanel.brightnessVia(m) != null && has(m, "brightness")) {
                    capable.add(m);
                } else {
                    others.append('\n').append(m.optString("name")).append(": ").append(whyNot(m));
                }
            }
            if (capable.isEmpty()) {
                if (monitors.length() == 0) {
                    showProblem(activity.getString(display.optBoolean("scanning", false)
                            ? R.string.pocketpc_remote_finding_monitors : R.string.pocketpc_remote_no_monitors));
                } else {
                    showProblem(activity.getString(R.string.pocketpc_quick_brightness_none) + others);
                }
                return;
            }

            heading.setText(capable.size() == 1
                    ? capable.get(0).optString("name")
                    : activity.getString(R.string.pocketpc_quick_brightness_all, capable.size()));
            label.setVisibility(View.VISIBLE);
            row.setVisibility(View.VISIBLE);
            showValue(average(capable));

            boolean privacy = has(display, "locked") && display.optString("locked", "").length() > 0;
            if (privacy) {
                // The PC refuses screen changes while privacy mode hides them (it puts them back exactly afterwards).
                note.setText(R.string.pocketpc_remote_display_locked);
                setControlsEnabled(false);
            } else {
                List<String> lines = new ArrayList<>();
                for (JSONObject m : capable) {
                    if ("windows".equals(DisplayPanel.brightnessVia(m))) {
                        lines.add(windowsLine(m));
                    }
                }
                if (others.length() > 0) {
                    lines.add(activity.getString(R.string.pocketpc_quick_brightness_skipped) + others);
                }
                note.setText(android.text.TextUtils.join("\n", lines));
                setControlsEnabled(true);
            }
        }

        /** "MSI MAG 242F: Windows dimming (darker only, lowest 50 %)", or why it switched to it. */
        private String windowsLine(JSONObject m) {
            String name = m.optString("name");
            if (m.optBoolean("brightnessIgnored")) {
                return activity.getString(R.string.pocketpc_quick_brightness_switched, name);
            }
            int floor = has(m, "windowsFloor") ? m.optInt("windowsFloor") : 0;
            return floor > 20
                    ? activity.getString(R.string.pocketpc_quick_brightness_windows_floor, name, floor)
                    : activity.getString(R.string.pocketpc_quick_brightness_windows, name);
        }

        private void showProblem(String text) {
            heading.setVisibility(View.GONE);
            label.setVisibility(View.GONE);
            row.setVisibility(View.GONE);
            note.setText(text);
            setControlsEnabled(false);
        }

        private void showValue(int percent) {
            bar.setProgress(percent);
            label.setText(activity.getString(R.string.pocketpc_remote_brightness, percent));
        }

        private void setControlsEnabled(boolean on) {
            minus.setEnabled(on);
            bar.setEnabled(on);
            plus.setEnabled(on);
        }

        private void step(int by) {
            showValue(Math.max(0, Math.min(100, bar.getProgress() + by)));
            ui.removeCallbacks(sendLatest);
            sendNow();
        }

        @Override
        public void onProgressChanged(SeekBar seekBar, int progress, boolean fromUser) {
            label.setText(activity.getString(R.string.pocketpc_remote_brightness, progress));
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
            if (closed) {
                return;
            }
            final int value = bar.getProgress();
            if (value == lastSent) {
                return;
            }
            final CompanionClient c = link.client();
            final String pcId = link.pcId();
            if (c == null || pcId == null) {
                note.setText(activity.getString(R.string.pocketpc_quick_not_connected, link.pcName()));
                return;
            }
            lastSent = value;
            lastSentAt = SystemClock.uptimeMillis();
            ui.removeCallbacks(verifyLater);
            note.setText("");
            run(() -> {
                try {
                    Sessions.apply(c, pcId);
                    c.remoteCommand("display.setBrightness", new JSONObject().put("monitor", ALL).put("value", value));
                    ui.post(() -> {
                        if (!closed && value == lastSent) {
                            note.setText(R.string.pocketpc_quick_brightness_checking);
                            ui.removeCallbacks(verifyLater);
                            ui.postDelayed(verifyLater, VERIFY_AFTER_MS);
                        }
                    });
                } catch (CompanionException e) {
                    ui.post(() -> failed(e));
                } catch (IOException | JSONException e) {
                    LimeLog.info("PocketPC: brightness: " + e.getMessage());
                    ui.post(() -> {
                        if (!closed) {
                            note.setText(activity.getString(R.string.pocketpc_quick_unreachable, link.pcName()));
                        }
                    });
                }
            });
        }

        /** Verify, never assume: did the screens report the new value back? */
        private void verify() {
            final CompanionClient c = link.client();
            final String pcId = link.pcId();
            if (closed || c == null || pcId == null) {
                return;
            }
            final int expected = lastSent;
            run(() -> {
                try {
                    Sessions.apply(c, pcId);
                    final JSONObject display = c.remoteState().sections.optJSONObject("display");
                    ui.post(() -> {
                        if (!closed && expected == lastSent) {
                            showVerified(display);
                        }
                    });
                } catch (CompanionException | IOException e) {
                    LimeLog.info("PocketPC: brightness check: " + e.getMessage());
                    ui.post(() -> {
                        if (!closed && expected == lastSent) {
                            note.setText(R.string.pocketpc_quick_brightness_unverified);
                        }
                    });
                }
            });
        }

        private void showVerified(JSONObject display) {
            JSONArray monitors = display != null ? display.optJSONArray("monitors") : null;
            if (monitors == null) {
                note.setText(R.string.pocketpc_quick_brightness_unverified);
                return;
            }
            List<JSONObject> capable = new ArrayList<>();
            List<String> notConfirmed = new ArrayList<>();
            List<String> problems = new ArrayList<>();
            List<String> notes = new ArrayList<>();
            boolean allConfirmed = true;
            boolean allWindows = true;
            boolean differs = false;
            for (int i = 0; i < monitors.length(); i++) {
                JSONObject m = monitors.optJSONObject(i);
                String via = m == null ? null : DisplayPanel.brightnessVia(m);
                if (via == null || !has(m, "brightness")) {
                    continue;
                }
                capable.add(m);
                String name = m.optString("name");
                if ("windows".equals(via)) {
                    // The PC reads Windows' colour table back after setting it: no error means Windows holds it.
                    String windowsError = m.isNull("windowsError") ? null : m.optString("windowsError", null);
                    if (windowsError != null) {
                        problems.add(name + ": " + activity.getString("gamma_unreadable".equals(windowsError)
                                ? R.string.pocketpc_remote_windows_dim_unreadable
                                : R.string.pocketpc_remote_windows_dim_refused));
                    } else {
                        notes.add(windowsLine(m));
                    }
                    differs |= Math.abs(m.optInt("brightness") - lastSent) > 1;
                    continue;
                }
                allWindows = false;
                String detail = m.isNull("errorDetail") ? null : m.optString("errorDetail", null);
                String verified = m.isNull("verified") ? null : m.optString("verified", null);
                if (has(m, "error")) {
                    problems.add(name + ": " + activity.getString(R.string.pocketpc_remote_monitor_no_reply)
                            + (detail == null ? "" : " " + activity.getString(R.string.pocketpc_remote_windows_said, detail)));
                    differs = true;
                } else if ("not_confirmed".equals(verified)) {
                    String verifyDetail = m.isNull("verifyDetail") ? "" : m.optString("verifyDetail", "");
                    notConfirmed.add(name + ": " + verifyDetail);
                    differs = true;
                    JSONArray methods = m.optJSONArray("brightnessMethods");
                    if (methods != null && methods.toString().contains("\"windows\"")) {
                        notes.add(activity.getString("auto".equals(m.optString("brightnessMethod", "auto"))
                                ? R.string.pocketpc_quick_brightness_will_switch
                                : R.string.pocketpc_quick_brightness_pick_windows, name));
                    }
                } else if (!"confirmed".equals(verified)) {
                    allConfirmed = false; // not read back yet (or by an older PocketPC that can't tell)
                }
            }
            if (capable.isEmpty()) {
                note.setText(R.string.pocketpc_quick_brightness_unverified);
                return;
            }
            int reported = average(capable);
            if (differs && !touching) {
                // Show what the screens really report (or how far Windows dimmed), not what was asked.
                showValue(reported);
                lastSent = reported;
            }
            List<String> lines = new ArrayList<>();
            if (!notConfirmed.isEmpty()) {
                lines.add(activity.getString(R.string.pocketpc_remote_not_confirmed, android.text.TextUtils.join(" ", notConfirmed)));
            }
            lines.addAll(problems);
            if (notConfirmed.isEmpty() && problems.isEmpty()) {
                lines.add(!allConfirmed
                        ? activity.getString(R.string.pocketpc_quick_brightness_unverified)
                        : allWindows
                        ? activity.getString(R.string.pocketpc_quick_brightness_dimmed, reported)
                        : activity.getString(R.string.pocketpc_quick_brightness_confirmed, reported));
            }
            lines.addAll(notes);
            note.setText(android.text.TextUtils.join("\n", lines));
        }

        private void failed(CompanionException e) {
            if (closed) {
                return;
            }
            if (e.needsUnlock() || e.needsPasskey()) {
                String pcId = link.pcId();
                if (pcId != null) {
                    Sessions.forget(pcId);
                }
                dismiss();
                link.needsUnlock();
                return;
            }
            if (e.isRemoteUnsupported()) {
                showProblem(activity.getString(R.string.pocketpc_quick_brightness_update_pc, link.pcName()));
                return;
            }
            switch (e.error != null ? e.error : "") {
                case "privacy_on":
                    note.setText(R.string.pocketpc_remote_display_locked);
                    setControlsEnabled(false);
                    break;
                case "no_ddc":
                    note.setText(R.string.pocketpc_remote_no_ddc);
                    break;
                case "not_supported":
                    note.setText(R.string.pocketpc_remote_ddc_nothing);
                    break;
                case "unknown_monitor":
                    note.setText(R.string.pocketpc_quick_brightness_changed);
                    break;
                default:
                    note.setText(commonError(e));
                    break;
            }
            lastSent = -1; // not applied: the same value can be sent again
        }

        private String whyNot(JSONObject m) {
            if (m.optBoolean("ddc")) {
                return activity.getString(R.string.pocketpc_remote_ddc_nothing);
            }
            String reason = m.isNull("noDdcReason") ? "" : m.optString("noDdcReason", "");
            if (reason.startsWith("built_in")) {
                return activity.getString(R.string.pocketpc_remote_no_ddc_built_in);
            }
            if (reason.startsWith("virtual")) {
                return activity.getString(R.string.pocketpc_remote_no_ddc_virtual);
            }
            return activity.getString(R.string.pocketpc_remote_no_ddc);
        }
    }

    // ---- Helpers ----

    private static int average(List<JSONObject> monitors) {
        int sum = 0;
        for (JSONObject m : monitors) {
            sum += m.optInt("brightness");
        }
        return Math.round((float) sum / monitors.size());
    }

    private static boolean has(JSONObject o, String key) {
        return o.has(key) && !o.isNull(key);
    }

    /** Runs on the worker thread; false when it can't take more work. */
    private boolean run(Runnable task) {
        try {
            worker.execute(task);
            return true;
        } catch (RejectedExecutionException e) {
            LimeLog.info("PocketPC: quick controls: " + e.getMessage());
            return false;
        }
    }

    private void toast(String text) {
        if (!activity.isFinishing()) {
            Toast.makeText(activity, text, Toast.LENGTH_SHORT).show();
        }
    }
}
