package com.pocketpc.app;

import android.app.AlertDialog;
import android.content.Context;
import android.graphics.Typeface;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.Switch;
import android.widget.TextView;

import com.limelight.R;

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
 * Power: keep the PC awake (with a timer), night light, Do Not Disturb, and lock / sleep / restart / shut down.
 * <p>
 * Every power action asks first, then counts down on the PC (and here) so it can still be cancelled from either side.
 * The countdown is counted locally from the seconds the PC sent, so nothing is polled.
 */
final class PowerPanel implements RemotePanel {
    private static final int[] KEEP_AWAKE_MINUTES = {30, 60, 120, 240, 0};
    private static final int[] KEEP_AWAKE_LABELS = {
            R.string.pocketpc_power_30_min,
            R.string.pocketpc_power_1_hour,
            R.string.pocketpc_power_2_hours,
            R.string.pocketpc_power_4_hours,
            R.string.pocketpc_power_until_off,
    };
    private static final String[] ACTIONS = {"lock", "sleep", "restart", "shutdown"};
    private static final int[] ACTION_LABELS = {
            R.string.pocketpc_power_lock,
            R.string.pocketpc_power_sleep,
            R.string.pocketpc_power_restart,
            R.string.pocketpc_power_shutdown,
    };

    private final Context context;
    private final Commands commands;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final List<View> controls = new ArrayList<>();

    private final Switch keepAwake;
    private final TextView keepAwakeNote;
    private final Switch nightLight;
    private final Switch doNotDisturb;
    private final TextView dndNote;
    private final LinearLayout pendingCard;
    private final TextView pendingText;
    private final Button cancel;
    private final TextView lastError;
    private final Button[] actionButtons = new Button[ACTIONS.length];

    private JSONObject last;
    private boolean enabled = true;
    private boolean updatingSwitches;
    private int countdownSeconds = 10;

    /** The action counting down ("shutdown"…), its end time on the PC (identifies it) and here, and who asked. */
    private String pendingAction;
    private String pendingAt;
    private long pendingEndsAt;
    private String pendingBy;

    private final Runnable tick = new Runnable() {
        @Override
        public void run() {
            showPendingText();
            if (pendingAction != null) {
                ui.postDelayed(this, 250);
            }
        }
    };

    PowerPanel(Context context, LinearLayout root, Commands commands) {
        this.context = context;
        this.commands = commands;
        float density = context.getResources().getDisplayMetrics().density;
        int gap = Math.round(8 * density);

        // Countdown first: when something is about to happen, Cancel must be the first thing seen.
        pendingCard = new LinearLayout(context);
        pendingCard.setOrientation(LinearLayout.HORIZONTAL);
        pendingCard.setGravity(android.view.Gravity.CENTER_VERTICAL);
        pendingCard.setPadding(0, 0, 0, gap);
        pendingCard.setVisibility(View.GONE);
        pendingText = new TextView(context);
        pendingText.setTypeface(Typeface.DEFAULT_BOLD);
        pendingCard.addView(pendingText, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        cancel = new Button(context);
        cancel.setText(R.string.pocketpc_power_cancel);
        cancel.setOnClickListener(v -> commands.send("power.cancel", new JSONObject()));
        pendingCard.addView(cancel);
        root.addView(pendingCard);
        controls.add(cancel);

        keepAwake = new Switch(context);
        keepAwake.setText(R.string.pocketpc_power_keep_awake);
        keepAwake.setOnCheckedChangeListener((button, checked) -> {
            if (updatingSwitches) {
                return;
            }
            if (checked) {
                chooseKeepAwake();
            } else {
                send("power.keepAwake", "on", false);
            }
        });
        root.addView(keepAwake);
        controls.add(keepAwake);

        keepAwakeNote = small();
        root.addView(keepAwakeNote);

        nightLight = new Switch(context);
        nightLight.setText(R.string.pocketpc_power_night_light);
        nightLight.setPadding(0, gap, 0, 0);
        nightLight.setOnCheckedChangeListener((button, checked) -> {
            if (!updatingSwitches) {
                send("power.nightLight", "on", checked);
            }
        });
        root.addView(nightLight);
        controls.add(nightLight);

        doNotDisturb = new Switch(context);
        doNotDisturb.setText(R.string.pocketpc_power_dnd);
        doNotDisturb.setPadding(0, gap, 0, 0);
        doNotDisturb.setOnCheckedChangeListener((button, checked) -> {
            if (!updatingSwitches) {
                send("power.doNotDisturb", "on", checked);
            }
        });
        root.addView(doNotDisturb);
        controls.add(doNotDisturb);

        dndNote = small();
        dndNote.setText(R.string.pocketpc_power_dnd_note);
        root.addView(dndNote);

        LinearLayout buttons = new LinearLayout(context);
        buttons.setOrientation(LinearLayout.HORIZONTAL);
        buttons.setPadding(0, gap, 0, 0);
        for (int i = 0; i < ACTIONS.length; i++) {
            final int index = i;
            Button button = new Button(context);
            button.setText(ACTION_LABELS[i]);
            button.setOnClickListener(v -> confirm(index));
            buttons.addView(button, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
            actionButtons[i] = button;
            controls.add(button);
        }
        root.addView(buttons);

        TextView countdownNote = small();
        countdownNote.setText(R.string.pocketpc_power_countdown_note);
        root.addView(countdownNote);

        lastError = new TextView(context);
        lastError.setVisibility(View.GONE);
        root.addView(lastError);
    }

    @Override
    public void render(JSONObject section) {
        last = section;
        countdownSeconds = section.optInt("countdownSeconds", 10);

        updatingSwitches = true;
        JSONObject awake = section.optJSONObject("keepAwake");
        boolean awakeOn = awake != null && awake.optBoolean("on");
        keepAwake.setChecked(awakeOn);
        String until = awake == null || awake.isNull("until") ? null : awake.optString("until", null);
        // "active": whether Windows took PocketPC's power request (null from an older PocketPC on the PC).
        Boolean active = awake == null || !awake.has("active") || awake.isNull("active") ? null : awake.optBoolean("active");
        String problem = awake == null || awake.isNull("problem") ? null : awake.optString("problem", null);
        if (!awakeOn) {
            keepAwakeNote.setText(R.string.pocketpc_power_keep_awake_off);
        } else if (Boolean.FALSE.equals(active)) {
            keepAwakeNote.setText(problem == null
                    ? context.getString(R.string.pocketpc_power_keep_awake_not_active_unknown)
                    : context.getString(R.string.pocketpc_power_keep_awake_not_active, problem));
        } else {
            String when = until == null
                    ? context.getString(R.string.pocketpc_power_keep_awake_forever)
                    : context.getString(R.string.pocketpc_power_keep_awake_until, time(until));
            keepAwakeNote.setText(Boolean.TRUE.equals(active)
                    ? when + " " + context.getString(R.string.pocketpc_power_keep_awake_confirmed)
                    : when);
        }

        // Null: this Windows doesn't have it (or changed how it's stored), so there's nothing to switch.
        showSwitch(nightLight, section, "nightLight");
        showSwitch(doNotDisturb, section, "doNotDisturb");
        dndNote.setVisibility(doNotDisturb.getVisibility());
        updatingSwitches = false;

        JSONObject pending = section.optJSONObject("pending");
        if (pending == null) {
            pendingAction = null;
            pendingAt = null;
            ui.removeCallbacks(tick);
            pendingCard.setVisibility(View.GONE);
        } else {
            String at = pending.optString("at");
            // Other sections changing re-render this one with the same (older) secondsLeft: keep counting from the
            // first time this countdown was seen instead of jumping back.
            if (!at.equals(pendingAt)) {
                pendingAt = at;
                pendingEndsAt = SystemClock.elapsedRealtime() + pending.optInt("secondsLeft") * 1000L;
            }
            pendingAction = pending.optString("action");
            pendingBy = pending.optString("by");
            pendingCard.setVisibility(View.VISIBLE);
            ui.removeCallbacks(tick);
            tick.run();
        }

        String error = section.isNull("lastError") ? null : section.optString("lastError", null);
        if (error != null) {
            lastError.setText(context.getString(R.string.pocketpc_power_refused, actionLabel(error)));
            lastError.setVisibility(View.VISIBLE);
        } else {
            lastError.setVisibility(View.GONE);
        }
        refreshEnabled();
    }

    @Override
    public void setEnabled(boolean enabled) {
        this.enabled = enabled;
        refreshEnabled();
    }

    private void refreshEnabled() {
        for (View v : controls) {
            boolean isAction = false;
            for (Button b : actionButtons) {
                isAction |= v == b;
            }
            // One action at a time: the buttons wait while one is counting down.
            v.setEnabled(enabled && !(isAction && pendingAction != null));
        }
    }

    private void showSwitch(Switch view, JSONObject section, String key) {
        if (section.isNull(key)) {
            view.setVisibility(View.GONE);
            return;
        }
        view.setVisibility(View.VISIBLE);
        view.setChecked(section.optBoolean(key));
    }

    private void showPendingText() {
        if (pendingAction == null) {
            return;
        }
        int left = (int) Math.max(0, Math.ceil((pendingEndsAt - SystemClock.elapsedRealtime()) / 1000.0));
        int text;
        switch (pendingAction) {
            case "lock":
                text = R.string.pocketpc_power_pending_lock;
                break;
            case "sleep":
                text = R.string.pocketpc_power_pending_sleep;
                break;
            case "restart":
                text = R.string.pocketpc_power_pending_restart;
                break;
            default:
                text = R.string.pocketpc_power_pending_shutdown;
                break;
        }
        pendingText.setText(context.getString(text, left, pendingBy));
    }

    private void chooseKeepAwake() {
        String[] labels = new String[KEEP_AWAKE_LABELS.length];
        for (int i = 0; i < labels.length; i++) {
            labels[i] = context.getString(KEEP_AWAKE_LABELS[i]);
        }
        new AlertDialog.Builder(context)
                .setTitle(R.string.pocketpc_power_keep_awake_for)
                .setItems(labels, (d, which) -> {
                    try {
                        JSONObject args = new JSONObject().put("on", true);
                        if (KEEP_AWAKE_MINUTES[which] > 0) {
                            args.put("minutes", KEEP_AWAKE_MINUTES[which]);
                        }
                        commands.send("power.keepAwake", args);
                    } catch (JSONException e) {
                        throw new IllegalStateException(e);
                    }
                })
                // Backed out: show the PC's state again (the switch flipped on before asking).
                .setOnCancelListener(d -> {
                    if (last != null) {
                        render(last);
                    }
                })
                .show();
    }

    private void confirm(final int index) {
        int title;
        int message;
        switch (ACTIONS[index]) {
            case "lock":
                title = R.string.pocketpc_power_lock_title;
                message = R.string.pocketpc_power_lock_message;
                break;
            case "sleep":
                title = R.string.pocketpc_power_sleep_title;
                message = R.string.pocketpc_power_sleep_message;
                break;
            case "restart":
                title = R.string.pocketpc_power_restart_title;
                message = R.string.pocketpc_power_restart_message;
                break;
            default:
                title = R.string.pocketpc_power_shutdown_title;
                message = R.string.pocketpc_power_shutdown_message;
                break;
        }
        new AlertDialog.Builder(context)
                .setTitle(title)
                .setMessage(context.getString(message, countdownSeconds))
                .setPositiveButton(ACTION_LABELS[index], (d, which) -> {
                    try {
                        commands.send("power.action", new JSONObject().put("action", ACTIONS[index]).put("confirm", true));
                    } catch (JSONException e) {
                        throw new IllegalStateException(e);
                    }
                })
                .setNegativeButton(R.string.pocketpc_power_cancel, null)
                .show();
    }

    private String actionLabel(String action) {
        for (int i = 0; i < ACTIONS.length; i++) {
            if (ACTIONS[i].equals(action)) {
                return context.getString(ACTION_LABELS[i]);
            }
        }
        return action;
    }

    private void send(String action, String key, boolean value) {
        try {
            commands.send(action, new JSONObject().put(key, value));
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    /** "23:30" from the PC's ISO-8601 time (with its UTC offset); the raw text if it can't be read. */
    private static String time(String iso) {
        try {
            String trimmed = iso.replaceFirst("(\\d{2}:\\d{2}:\\d{2})(\\.\\d+)?", "$1");
            Date date = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ssXXX", Locale.US).parse(trimmed);
            return DateFormat.getTimeInstance(DateFormat.SHORT).format(date);
        } catch (ParseException | IllegalArgumentException e) {
            return iso;
        }
    }

    private TextView small() {
        TextView view = new TextView(context);
        view.setTextAppearance(android.R.style.TextAppearance_Small);
        return view;
    }
}
