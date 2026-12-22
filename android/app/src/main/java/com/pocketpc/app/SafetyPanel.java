package com.pocketpc.app;

import android.app.AlertDialog;
import android.content.Context;
import android.content.res.Resources;
import android.graphics.Typeface;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.View;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.RadioButton;
import android.widget.RadioGroup;
import android.widget.Switch;
import android.widget.TextView;
import android.widget.Toast;

import com.limelight.R;
import com.pocketpc.core.KeepCountdown;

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
 * Phone control and the ways out (the PC's {@code input} section): whether this phone may use the PC's mouse and
 * keyboard, whether the on-screen controller is allowed, whether the PC's own mouse and keyboard pause the phone, when
 * dark screens come back by themselves, whether risky actions ask for the passkey again, running PocketPC as
 * administrator (for administrator windows), the virtual gamepad driver, the emergency hotkey, resetting settings and
 * restoring a backup.
 * <p>
 * A riskier change ("Keep these settings?") is undone by the PC after 15 seconds unless Keep is pressed here; the PC
 * counts, so it is undone even if this phone goes away. Reset works without the PC too: then only this phone's
 * settings are reset.
 */
final class SafetyPanel implements RemotePanel {
    /** "Screens come back when no phone is connected for": the choices, in minutes (0 = never). */
    private static final int[] AUTO_RESTORE_MINUTES = {15, 30, 60, 120, 240, 480, 1440, 0};

    /** What the Remote screen does for this panel. */
    interface Host {
        /** The PC forgot every phone (reset with "forget pairing"): forget it here too. */
        void pairingForgotten();
    }

    private final Context context;
    private final Requests requests;
    private final Host host;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final List<View> controls = new ArrayList<>();

    private final TextView notice;
    private final TextView safeMode;
    private final Switch phoneInput;
    private final Switch overlayAllowed;
    private final Switch localWins;
    private final TextView localNote;
    private final Switch riskyPasskey;
    private final Switch adminMode;
    private final TextView adminNote;
    private final TextView gamepadNote;
    private final Button autoRestore;
    private final TextView autoRestoreNote;
    private final TextView pendingNote;
    private final TextView hotkey;
    private final Button reset;
    private final Button restore;
    private final TextView folder;

    private JSONObject last;
    private boolean enabled = true;
    private boolean updating;

    /** The change this phone made that the PC wants kept, its countdown and dialog; null when none. */
    private String keepId;
    private boolean keepSeenOnPc;
    private KeepCountdown keepCountdown;
    private String keepWhat;
    private AlertDialog keepDialog;

    private final Runnable tick = new Runnable() {
        @Override
        public void run() {
            updateKeepDialog();
            if (keepCountdown != null) {
                ui.postDelayed(this, 250);
            }
        }
    };

    SafetyPanel(Context context, LinearLayout root, Requests requests, Host host) {
        this.context = context;
        this.requests = requests;
        this.host = host;
        float density = context.getResources().getDisplayMetrics().density;
        int gap = Math.round(8 * density);

        // Why things are off (emergency stop, a crash, safe mode, a change not kept) comes first.
        notice = new TextView(context);
        notice.setTypeface(Typeface.DEFAULT_BOLD);
        notice.setPadding(0, 0, 0, gap);
        notice.setVisibility(View.GONE);
        root.addView(notice);

        safeMode = small();
        safeMode.setPadding(0, 0, 0, gap);
        safeMode.setVisibility(View.GONE);
        root.addView(safeMode);

        phoneInput = new Switch(context);
        phoneInput.setText(R.string.pocketpc_safety_phone_input);
        phoneInput.setOnCheckedChangeListener((b, checked) -> {
            if (!updating) {
                set("phoneInput", checked);
            }
        });
        root.addView(phoneInput);
        controls.add(phoneInput);

        overlayAllowed = new Switch(context);
        overlayAllowed.setText(R.string.pocketpc_safety_overlay);
        overlayAllowed.setPadding(0, gap, 0, 0);
        overlayAllowed.setOnCheckedChangeListener((b, checked) -> {
            if (!updating) {
                set("overlayAllowed", checked);
            }
        });
        root.addView(overlayAllowed);
        controls.add(overlayAllowed);

        localWins = new Switch(context);
        localWins.setText(R.string.pocketpc_safety_local_wins);
        localWins.setPadding(0, gap, 0, 0);
        localWins.setOnCheckedChangeListener((b, checked) -> {
            if (!updating) {
                set("localInputWins", checked);
            }
        });
        root.addView(localWins);
        controls.add(localWins);

        localNote = small();
        root.addView(localNote);

        riskyPasskey = new Switch(context);
        riskyPasskey.setText(R.string.pocketpc_safety_risky_passkey);
        riskyPasskey.setPadding(0, gap, 0, 0);
        riskyPasskey.setOnCheckedChangeListener((b, checked) -> {
            if (!updating) {
                set("riskyNeedsPasskey", checked);
            }
        });
        root.addView(riskyPasskey);
        controls.add(riskyPasskey);

        adminMode = new Switch(context);
        adminMode.setText(R.string.pocketpc_safety_admin_mode);
        adminMode.setPadding(0, gap, 0, 0);
        adminMode.setOnCheckedChangeListener((b, checked) -> {
            if (!updating) {
                setAdminMode(checked);
            }
        });
        root.addView(adminMode);
        controls.add(adminMode);

        adminNote = small();
        root.addView(adminNote);

        autoRestore = new Button(context);
        autoRestore.setAllCaps(false);
        autoRestore.setOnClickListener(v -> chooseAutoRestore());
        LinearLayout.LayoutParams wrap = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        wrap.topMargin = gap;
        root.addView(autoRestore, wrap);
        controls.add(autoRestore);

        autoRestoreNote = small();
        root.addView(autoRestoreNote);

        pendingNote = small();
        pendingNote.setTypeface(Typeface.DEFAULT_BOLD);
        pendingNote.setPadding(0, gap, 0, 0);
        pendingNote.setVisibility(View.GONE);
        root.addView(pendingNote);

        hotkey = small();
        hotkey.setPadding(0, gap, 0, 0);
        root.addView(hotkey);

        gamepadNote = small();
        gamepadNote.setPadding(0, gap, 0, 0);
        gamepadNote.setVisibility(View.GONE);
        root.addView(gamepadNote);

        LinearLayout buttons = new LinearLayout(context);
        buttons.setOrientation(LinearLayout.HORIZONTAL);
        buttons.setPadding(0, gap, 0, 0);
        reset = new Button(context);
        reset.setText(R.string.pocketpc_safety_reset);
        reset.setOnClickListener(v -> chooseReset());
        buttons.addView(reset, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        restore = new Button(context);
        restore.setText(R.string.pocketpc_safety_restore);
        restore.setOnClickListener(v -> loadBackups());
        buttons.addView(restore, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        root.addView(buttons);
        controls.add(restore); // Reset stays usable without the PC: it then resets this phone only.

        folder = small();
        root.addView(folder);
    }

    @Override
    public void render(JSONObject section) {
        last = section;
        boolean inSafeMode = section.optBoolean("safeMode");

        String noticeText = text(section, "notice");
        notice.setText(noticeText == null ? "" : noticeText);
        notice.setVisibility(noticeText == null ? View.GONE : View.VISIBLE);

        String reason = text(section, "safeModeReason");
        safeMode.setText(context.getString(R.string.pocketpc_safety_safe_mode,
                reason == null ? context.getString(R.string.pocketpc_safety_safe_mode_asked) : reason));
        safeMode.setVisibility(inSafeMode ? View.VISIBLE : View.GONE);

        updating = true;
        boolean input = section.optBoolean("phoneInput", true);
        phoneInput.setChecked(input);
        overlayAllowed.setChecked(section.optBoolean("overlayAllowed", true));
        localWins.setChecked(section.optBoolean("localInputWins", true));
        riskyPasskey.setChecked(section.optBoolean("riskyNeedsPasskey", true));
        adminMode.setChecked(section.optBoolean("adminMode"));
        updating = false;

        boolean adminSupported = section.optBoolean("adminModeSupported", section.has("adminMode"));
        // The PC refuses admin mode while PocketPC.exe is in a folder normal programs can change.
        String adminBlocked = section.isNull("adminModeBlocked") ? "" : section.optString("adminModeBlocked", "");
        adminMode.setVisibility(adminSupported ? View.VISIBLE : View.GONE);
        adminMode.setEnabled(adminBlocked.isEmpty() || section.optBoolean("adminMode"));
        adminNote.setVisibility(adminSupported ? View.VISIBLE : View.GONE);
        boolean elevated = section.optBoolean("elevated");
        if (!adminBlocked.isEmpty() && !elevated) {
            adminNote.setText(context.getString(R.string.pocketpc_safety_admin_blocked, adminBlocked));
        } else if (section.optBoolean("adminMode") && !elevated) {
            adminNote.setText(R.string.pocketpc_safety_admin_waiting);
        } else if (elevated) {
            adminNote.setText(R.string.pocketpc_safety_admin_on_note);
        } else {
            adminNote.setText(R.string.pocketpc_safety_admin_off_note);
        }

        String driver = section.optString("gamepadDriver", "unknown");
        if ("missing".equals(driver)) {
            gamepadNote.setText(R.string.pocketpc_safety_gamepad_missing);
            gamepadNote.setVisibility(View.VISIBLE);
        } else if ("installed".equals(driver)) {
            gamepadNote.setText(R.string.pocketpc_safety_gamepad_installed);
            gamepadNote.setVisibility(View.VISIBLE);
        } else {
            gamepadNote.setVisibility(View.GONE);
        }

        if (section.optBoolean("localActive")) {
            localNote.setText(R.string.pocketpc_safety_local_active);
        } else if (section.optBoolean("localInputWins", true)) {
            localNote.setText(context.getString(R.string.pocketpc_safety_local_wins_note, section.optInt("localPauseSeconds", 3)));
        } else {
            localNote.setText(R.string.pocketpc_safety_local_wins_off_note);
        }

        int minutes = section.optInt("displayAutoRestoreMinutes", 60);
        autoRestore.setText(context.getString(R.string.pocketpc_safety_auto_restore, minutesLabel(minutes)));
        String at = text(section, "autoRestoreAt");
        autoRestoreNote.setText(at != null
                ? context.getString(R.string.pocketpc_safety_auto_restore_at, time(at, false))
                : context.getString(minutes == 0 ? R.string.pocketpc_safety_auto_restore_never_note : R.string.pocketpc_safety_auto_restore_note));

        renderPending(section.optJSONArray("pending"));

        String combo = section.optString("emergencyHotkey", "Ctrl+Alt+Shift+P");
        hotkey.setText(section.optBoolean("hotkeyRegistered", true)
                ? context.getString(R.string.pocketpc_safety_hotkey, combo)
                : context.getString(R.string.pocketpc_safety_hotkey_taken, combo));

        String settingsFolder = text(section, "settingsFolder");
        folder.setText(settingsFolder == null ? "" : context.getString(R.string.pocketpc_safety_folder, settingsFolder));
        folder.setVisibility(settingsFolder == null ? View.GONE : View.VISIBLE);

        applyEnabled();
    }

    @Override
    public void setEnabled(boolean value) {
        enabled = value;
        applyEnabled();
    }

    private void applyEnabled() {
        boolean inSafeMode = last != null && last.optBoolean("safeMode");
        for (View view : controls) {
            view.setEnabled(enabled);
        }
        phoneInput.setEnabled(enabled && !inSafeMode);
        overlayAllowed.setEnabled(enabled && !inSafeMode && phoneInput.isChecked());
        restore.setEnabled(enabled && (last == null || last.optBoolean("resetSupported", true)));
        reset.setEnabled(true);
    }

    // ---- Changes, and "Keep these settings?" ----

    /**
     * Running PocketPC as administrator: on asks the PC (the passkey first, then someone at the PC must say yes to
     * Windows' prompt); off takes effect when PocketPC next starts.
     */
    private void setAdminMode(boolean on) {
        if (!on) {
            sendAdminMode(false);
            return;
        }
        new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_touchpad_admin_title)
                .setMessage(R.string.pocketpc_touchpad_admin_message)
                .setPositiveButton(R.string.pocketpc_touchpad_admin_go, (d, which) -> sendAdminMode(true))
                .setNegativeButton(R.string.pocketpc_unlock_cancel, (d, which) -> {
                    if (last != null) {
                        render(last);
                    }
                })
                .setOnCancelListener(d -> {
                    if (last != null) {
                        render(last);
                    }
                })
                .show();
    }

    private void sendAdminMode(boolean on) {
        JSONObject args = new JSONObject();
        try {
            args.put("enabled", on);
        } catch (JSONException e) {
            return;
        }
        requests.request("input.adminMode", args, new Reply() {
            @Override
            public void onResult(JSONObject result) {
                if (on && result.optBoolean("restart")) {
                    toast(context.getString(R.string.pocketpc_touchpad_admin_sent));
                } else if (!on) {
                    toast(context.getString(R.string.pocketpc_safety_admin_off_done));
                }
            }

            @Override
            public void onError(String message) {
                toast(message);
                if (last != null) {
                    render(last);
                }
            }
        });
    }

    private void set(String key, Object value) {
        JSONObject args = new JSONObject();
        try {
            args.put(key, value);
        } catch (JSONException e) {
            return;
        }
        requests.request("input.set", args, new Reply() {
            @Override
            public void onResult(JSONObject result) {
                if (!result.isNull("confirmId")) {
                    askToKeep(result.optString("confirmId"), result.optString("what"), result.optInt("seconds", 15));
                }
            }

            @Override
            public void onError(String message) {
                toast(message);
                if (last != null) {
                    render(last); // back to what the PC has
                }
            }
        });
    }

    private void askToKeep(String id, String what, int seconds) {
        dismissKeepDialog();
        keepId = id;
        keepSeenOnPc = false;
        keepWhat = what;
        keepCountdown = new KeepCountdown(SystemClock.uptimeMillis(), Math.max(1, seconds) * 1000L);
        keepDialog = new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_safety_keep_title)
                .setMessage(keepMessage(seconds))
                .setCancelable(false)
                .setPositiveButton(R.string.pocketpc_safety_keep, (d, w) -> answer(true))
                .setNegativeButton(R.string.pocketpc_safety_undo, (d, w) -> answer(false))
                .create();
        keepDialog.show();
        ui.removeCallbacks(tick);
        ui.postDelayed(tick, 250);
        if (last != null) {
            renderPending(last.optJSONArray("pending")); // the PC's update may have arrived before this answer
        }
    }

    private void answer(boolean keep) {
        KeepCountdown countdown = keepCountdown;
        String id = keepId;
        keepDialog = null;
        clearKeep();
        if (countdown == null || id == null || !(keep ? countdown.keep() : countdown.revert())) {
            return;
        }
        JSONObject args = new JSONObject();
        try {
            args.put("id", id);
        } catch (JSONException e) {
            return;
        }
        requests.request(keep ? "confirm.keep" : "confirm.revert", args, new Reply() {
            @Override
            public void onResult(JSONObject result) {
                // The PC publishes the outcome; nothing else to do.
            }

            @Override
            public void onError(String message) {
                // Kept too late (or the PC already undid it): it went back, which is the safe outcome.
                toast(keep ? context.getString(R.string.pocketpc_safety_not_kept) : message);
            }
        });
    }

    private void updateKeepDialog() {
        KeepCountdown countdown = keepCountdown;
        if (countdown == null) {
            return;
        }
        long now = SystemClock.uptimeMillis();
        if (countdown.tick(now)) {
            // The PC undoes it at the same moment, by itself.
            dismissKeepDialog();
            toast(context.getString(R.string.pocketpc_safety_not_kept));
            return;
        }
        if (keepDialog != null && keepDialog.isShowing()) {
            keepDialog.setMessage(keepMessage(countdown.secondsLeft(now)));
        }
    }

    private String keepMessage(int seconds) {
        return context.getResources().getQuantityString(R.plurals.pocketpc_safety_keep_message, seconds, keepWhat, seconds);
    }

    /** Lists changes waiting to be kept; closes this phone's dialog once the PC no longer waits for it. */
    private void renderPending(JSONArray pending) {
        List<String> others = new ArrayList<>();
        boolean mineThere = false;
        for (int i = 0; pending != null && i < pending.length(); i++) {
            JSONObject item = pending.optJSONObject(i);
            if (item == null) {
                continue;
            }
            String id = item.optString("id");
            if (id.equals(keepId)) {
                mineThere = true;
            } else {
                others.add(item.optString("what"));
            }
        }
        if (mineThere) {
            keepSeenOnPc = true;
        } else if (keepId != null && keepSeenOnPc) {
            dismissKeepDialog(); // kept or undone elsewhere (the tray, the emergency stop)
        }
        pendingNote.setText(others.isEmpty() ? "" : context.getString(R.string.pocketpc_safety_pending_other, join(others)));
        pendingNote.setVisibility(others.isEmpty() ? View.GONE : View.VISIBLE);
    }

    private void dismissKeepDialog() {
        if (keepDialog != null) {
            try {
                keepDialog.dismiss();
            } catch (RuntimeException ignored) {
                // The window may already be gone.
            }
            keepDialog = null;
        }
        clearKeep();
    }

    private void clearKeep() {
        keepId = null;
        keepSeenOnPc = false;
        keepCountdown = null;
        ui.removeCallbacks(tick);
    }

    // ---- Screens' auto-restore ----

    private void chooseAutoRestore() {
        int current = last == null ? 60 : last.optInt("displayAutoRestoreMinutes", 60);
        String[] labels = new String[AUTO_RESTORE_MINUTES.length];
        int checked = -1;
        for (int i = 0; i < AUTO_RESTORE_MINUTES.length; i++) {
            labels[i] = minutesLabel(AUTO_RESTORE_MINUTES[i]);
            if (AUTO_RESTORE_MINUTES[i] == current) {
                checked = i;
            }
        }
        new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_safety_auto_restore_title)
                .setSingleChoiceItems(labels, checked, (d, which) -> {
                    d.dismiss();
                    set("displayAutoRestoreMinutes", AUTO_RESTORE_MINUTES[which]);
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private String minutesLabel(int minutes) {
        Resources res = context.getResources();
        if (minutes <= 0) {
            return context.getString(R.string.pocketpc_safety_never);
        }
        if (minutes % 60 == 0) {
            return res.getQuantityString(R.plurals.pocketpc_safety_hours, minutes / 60, minutes / 60);
        }
        return res.getQuantityString(R.plurals.pocketpc_safety_minutes, minutes, minutes);
    }

    // ---- Reset settings ----

    private void chooseReset() {
        float density = context.getResources().getDisplayMetrics().density;
        int pad = Math.round(20 * density);
        LinearLayout view = new LinearLayout(context);
        view.setOrientation(LinearLayout.VERTICAL);
        view.setPadding(pad, pad / 2, pad, 0);

        RadioGroup scope = new RadioGroup(context);
        RadioButton inputOnly = new RadioButton(context);
        inputOnly.setId(View.generateViewId());
        inputOnly.setText(R.string.pocketpc_safety_reset_input);
        RadioButton everything = new RadioButton(context);
        everything.setId(View.generateViewId());
        everything.setText(R.string.pocketpc_safety_reset_everything);
        scope.addView(inputOnly);
        TextView inputNote = small();
        inputNote.setText(R.string.pocketpc_safety_reset_input_note);
        scope.addView(inputNote);
        scope.addView(everything);
        TextView everythingNote = small();
        everythingNote.setText(R.string.pocketpc_safety_reset_everything_note);
        scope.addView(everythingNote);
        scope.check(inputOnly.getId());
        view.addView(scope);

        CheckBox forget = new CheckBox(context);
        forget.setText(R.string.pocketpc_safety_reset_forget);
        forget.setEnabled(false);
        view.addView(forget);
        scope.setOnCheckedChangeListener((group, id) -> {
            boolean all = id == everything.getId();
            forget.setEnabled(all);
            if (!all) {
                forget.setChecked(false);
            }
        });

        TextView backupNote = small();
        backupNote.setText(enabled ? R.string.pocketpc_safety_reset_backup_note : R.string.pocketpc_safety_reset_offline_note);
        backupNote.setPadding(0, pad / 2, 0, 0);
        view.addView(backupNote);

        new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_safety_reset_title)
                .setView(view)
                .setPositiveButton(R.string.pocketpc_safety_reset_go, (d, w) -> {
                    boolean all = everything.isChecked();
                    boolean forgetPairing = all && forget.isChecked();
                    if (forgetPairing) {
                        new AlertDialog.Builder(context)
                                .setMessage(R.string.pocketpc_safety_forget_confirm)
                                .setPositiveButton(R.string.pocketpc_safety_reset_go, (d2, w2) -> reset(true, true))
                                .setNegativeButton(android.R.string.cancel, null)
                                .show();
                    } else {
                        reset(all, false);
                    }
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private void reset(final boolean everything, final boolean forgetPairing) {
        if (!enabled) {
            resetPhone(everything);
            showMessage(context.getString(R.string.pocketpc_safety_reset_phone_only,
                    context.getString(R.string.pocketpc_remote_err_offline)));
            return;
        }
        JSONObject args = new JSONObject();
        try {
            args.put("scope", everything ? "everything" : "input");
            args.put("forgetPairing", forgetPairing);
        } catch (JSONException e) {
            return;
        }
        requests.request("settings.reset", args, new Reply() {
            @Override
            public void onResult(JSONObject result) {
                resetPhone(everything);
                if (forgetPairing) {
                    showMessage(context.getString(R.string.pocketpc_safety_reset_done_forgot));
                    host.pairingForgotten();
                } else {
                    showMessage(context.getString(everything
                            ? R.string.pocketpc_safety_reset_done_everything
                            : R.string.pocketpc_safety_reset_done_input));
                }
            }

            @Override
            public void onError(String message) {
                new AlertDialog.Builder(context)
                        .setMessage(context.getString(R.string.pocketpc_safety_reset_pc_failed, message))
                        .setPositiveButton(R.string.pocketpc_safety_reset_phone_anyway, (d, w) -> {
                            resetPhone(everything);
                            toast(context.getString(R.string.pocketpc_safety_reset_phone_done));
                        })
                        .setNegativeButton(android.R.string.cancel, null)
                        .show();
            }
        });
    }

    private void resetPhone(boolean everything) {
        if (everything) {
            StreamSafety.resetAllSettings(context);
        } else {
            StreamSafety.resetInputSettings(context);
        }
    }

    // ---- Restore a backup ----

    private void loadBackups() {
        requests.request("settings.backups", new JSONObject(), new Reply() {
            @Override
            public void onResult(JSONObject result) {
                showBackups(result.optJSONArray("backups"));
            }

            @Override
            public void onError(String message) {
                toast(message);
            }
        });
    }

    private void showBackups(JSONArray backups) {
        if (backups == null || backups.length() == 0) {
            showMessage(context.getString(R.string.pocketpc_safety_restore_none));
            return;
        }
        final List<String> ids = new ArrayList<>();
        final List<String> labels = new ArrayList<>();
        for (int i = 0; i < backups.length(); i++) {
            JSONObject backup = backups.optJSONObject(i);
            if (backup == null) {
                continue;
            }
            String reason = text(backup, "reason");
            ids.add(backup.optString("id"));
            labels.add(time(backup.optString("createdAt"), true) + (reason == null ? "" : " – " + reason));
        }
        new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_safety_restore_title)
                .setItems(labels.toArray(new String[0]), (d, which) -> confirmRestore(ids.get(which), labels.get(which)))
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private void confirmRestore(final String id, String label) {
        new AlertDialog.Builder(context)
                .setMessage(context.getString(R.string.pocketpc_safety_restore_confirm, label))
                .setPositiveButton(R.string.pocketpc_safety_restore_go, (d, w) -> {
                    JSONObject args = new JSONObject();
                    try {
                        args.put("id", id);
                    } catch (JSONException e) {
                        return;
                    }
                    requests.request("settings.restore", args, new Reply() {
                        @Override
                        public void onResult(JSONObject result) {
                            toast(context.getString(R.string.pocketpc_safety_restored));
                        }

                        @Override
                        public void onError(String message) {
                            toast(message);
                        }
                    });
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    // ---- Helpers ----

    private static String text(JSONObject json, String key) {
        if (json.isNull(key)) {
            return null;
        }
        String value = json.optString(key, "");
        return value.isEmpty() ? null : value;
    }

    private static String join(List<String> items) {
        StringBuilder text = new StringBuilder();
        for (String item : items) {
            if (text.length() > 0) {
                text.append("; ");
            }
            text.append(item);
        }
        return text.toString();
    }

    private static String time(String iso, boolean withDate) {
        try {
            String trimmed = iso.replaceFirst("(\\d{2}:\\d{2}:\\d{2})(\\.\\d+)?", "$1");
            Date date = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ssXXX", Locale.US).parse(trimmed);
            return withDate
                    ? DateFormat.getDateTimeInstance(DateFormat.MEDIUM, DateFormat.SHORT).format(date)
                    : DateFormat.getTimeInstance(DateFormat.SHORT).format(date);
        } catch (ParseException | IllegalArgumentException e) {
            return iso;
        }
    }

    private void toast(String message) {
        Toast.makeText(context, message, Toast.LENGTH_LONG).show();
    }

    private void showMessage(String message) {
        new AlertDialog.Builder(context)
                .setMessage(message)
                .setPositiveButton(android.R.string.ok, null)
                .show();
    }

    private TextView small() {
        TextView view = new TextView(context);
        view.setTextAppearance(android.R.style.TextAppearance_Small);
        return view;
    }
}
