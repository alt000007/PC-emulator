package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.drawable.GradientDrawable;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.preference.PreferenceManager;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.limelight.LimeLog;
import com.limelight.R;
import com.limelight.binding.input.virtual_controller.VirtualControllerConfigurationLoader;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;
import com.pocketpc.core.InputGuard;
import com.pocketpc.core.InputPolicy;
import com.pocketpc.core.KeepCountdown;
import com.pocketpc.core.LiveEvent;
import com.pocketpc.core.LiveStream;
import com.pocketpc.core.OverlaySafety;
import com.pocketpc.core.PairedPc;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;

/**
 * Everything that keeps a stream from taking over the PC (see README, "If the phone takes over your PC's mouse"):
 * <ul>
 * <li>an always-visible exit button (disconnect, turn the on-screen controller off, finish editing its layout, let go
 * of every key and button);</li>
 * <li>the idle watchdog: held input is released once nobody touches the phone for a few seconds;</li>
 * <li>pausing while the stream isn't on screen, while the controller layout is edited, and while someone uses the
 * PC's own mouse or keyboard (the PC tells the phone over PocketPC's live connection);</li>
 * <li>the on-screen controller only appears when the PC allows it and the last stream that showed it ended normally;
 * a newly enabled controller must be kept within 15 seconds or it switches itself off.</li>
 * </ul>
 * Game calls the {@code on…} hooks; everything runs on the main thread except the PC link.
 */
public final class StreamSafety {

    /** What the stream screen does for the safety controls. */
    public interface Host {
        /** Ends the stream and closes the stream screen. */
        void disconnect();

        /** Whether the on-screen controller is showing. */
        boolean isOverlayShown();

        /** Hides the on-screen controller for the rest of this stream. */
        void hideOverlay();

        /** Whether the on-screen controller's layout is being edited. */
        boolean isEditingLayout();

        /** Leaves layout editing (saving the layout). */
        void finishEditingLayout();

        /** Cancels every touch the stream is tracking (so no finger-lift can be lost). */
        void cancelStreamTouches();

        /**
         * What the on-screen controller is right now: {@link #MODE_GAMEPAD}, {@link #MODE_MOUSE} (left stick =
         * pointer, A = left click, B = right click) or {@link #MODE_KEYS} (W A S D, Space, mouse look...).
         */
        int getOverlayMode();

        /** Switches what the on-screen controller is (and remembers it for the next stream). */
        void setOverlayMode(int mode);

        /** Keys mode: whether the right stick holds the right mouse button while it turns the camera. */
        boolean isCameraDrag();

        void setCameraDrag(boolean on);

        /** The PC's gamepad driver state from its input section: "installed", "missing" or "unknown". */
        default void onGamepadDriver(String state) {
        }

        /** Opens or closes the phone's keyboard (typing goes to the PC). */
        void toggleKeyboard();

        /**
         * The PC says whether a text box has the keyboard focus there (a Windows text field: the browser's address
         * bar, a search box, a chat app...). Games that draw their own text boxes don't tell Windows.
         */
        default void onPcTextFocus(boolean editable) {
        }
    }

    /** The on-screen controller is a gamepad (games that support controllers; needs the PC's gamepad driver). */
    public static final int MODE_GAMEPAD = 0;
    /** The on-screen controller is a mouse (the desktop). */
    public static final int MODE_MOUSE = 1;
    /** The on-screen controller is a keyboard and mouse (W A S D: Roblox and other PC games, no driver needed). */
    public static final int MODE_KEYS = 2;
    /** What the on-screen controller was last time (one of the MODE_ values). */
    public static final String PREF_OVERLAY_MODE = "pocketpc_osc_mode";
    /** Keys mode: the right stick holds the right mouse button while it moves (default on). */
    public static final String PREF_CAMERA_DRAG = "pocketpc_osc_camera_drag";
    /** Open the phone's keyboard when a text box on the PC gets the focus (default on). */
    public static final String PREF_AUTO_KEYBOARD = "pocketpc_auto_keyboard";

    /** The person's on-screen controller setting (Moonlight's preference). */
    public static final String PREF_OVERLAY = "checkbox_show_onscreen_controls";
    /** Kept after turning it on (the 15-second confirmation). */
    public static final String PREF_OVERLAY_CONFIRMED = "pocketpc_osc_confirmed";
    /** True while a stream that shows the on-screen controller runs; still true next time = it didn't end normally. */
    public static final String PREF_OVERLAY_STREAM_ACTIVE = "pocketpc_osc_stream_active";
    private static final String PREF_LAST_NOTICE = "pocketpc_last_input_notice";
    private static final String PREF_POLICY_PREFIX = "pocketpc_input_policy_";

    /** The PC's live section saying whether a text box has the keyboard focus there: {"editable": true}. */
    static final String TEXT_FOCUS_SECTION = "textFocus";
    private static final long TICK_MS = 250;
    private static final long RECONNECT_MIN_MS = 2000;
    private static final long RECONNECT_MAX_MS = 30000;

    private final Activity activity;
    private final Host host;
    private final InputGuard guard;
    private final String moonlightUuid;
    private final String streamHost;
    private final OverlaySafety.Decision decision;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Runnable tick = new Runnable() {
        @Override
        public void run() {
            guard.tick();
            updateCountdown();
            main.postDelayed(this, TICK_MS);
        }
    };

    private Button exitButton;
    private Button keyboardButton;
    /** 🔒 Lock and ☀ brightness, just right of the keyboard button (see {@link #placeQuickRow()}). */
    private LinearLayout quickRow;
    private QuickControls quick;
    private FrameLayout root;
    private float density;
    /** The link's connection to PocketPC while it has a session (the quick controls use it), else null. */
    private volatile CompanionClient linkClient;
    /** The paired PC behind this stream, or null when it isn't paired with PocketPC. */
    private volatile PairedPc linkPc;
    private TextView banner;
    private AlertDialog keepDialog;
    private KeepCountdown keepCountdown;
    private InputPolicy policy = InputPolicy.DEFAULT;
    private volatile boolean linkWanted;
    private volatile LiveStream liveStream;
    private Thread linkThread;
    private boolean started;
    /** The stream's link to the PC has no session: PocketPC must be unlocked (banner). */
    private boolean needsUnlock;
    private Networks.Meter dataMeter;
    /** Wakes the link thread early (after an unlock). */
    private final Object linkWake = new Object();

    /**
     * Decides, before the stream starts, whether the on-screen controller may appear (call before the gamepad mask and
     * the controller are set up). Switches the person's setting off when the last stream with it didn't end normally,
     * or when the PC said no last time.
     */
    public static OverlaySafety.Decision decideOverlay(Context context, String moonlightUuid) {
        SharedPreferences prefs = PreferenceManager.getDefaultSharedPreferences(context);
        boolean turnedOn = prefs.getBoolean(PREF_OVERLAY, false);
        boolean confirmed = prefs.getBoolean(PREF_OVERLAY_CONFIRMED, false);
        boolean lastClean = !prefs.getBoolean(PREF_OVERLAY_STREAM_ACTIVE, false);
        OverlaySafety.Decision decision = OverlaySafety.decide(turnedOn, confirmed, lastClean, cachedPolicy(prefs, moonlightUuid));

        SharedPreferences.Editor editor = prefs.edit();
        editor.putBoolean(PREF_OVERLAY_STREAM_ACTIVE, false);
        if (!turnedOn || OverlaySafety.turnsSettingOff(decision)) {
            // Off now: turning it on again (in Settings) asks for confirmation again.
            editor.putBoolean(PREF_OVERLAY, false).putBoolean(PREF_OVERLAY_CONFIRMED, false);
        }
        editor.commit();
        LimeLog.info("PocketPC: on-screen controller decision: " + decision);
        return decision;
    }

    /** Settings: turning the on-screen controller on (again) means it must be confirmed in the next stream. */
    public static void onOverlaySettingChanged(Context context, boolean nowOn) {
        PreferenceManager.getDefaultSharedPreferences(context).edit()
                .putBoolean(PREF_OVERLAY_CONFIRMED, false)
                .apply();
        LimeLog.info("PocketPC: on-screen controller setting changed to " + nowOn + "; it will be confirmed in the next stream");
    }

    /**
     * The Remote tab's "Reset settings" (and the way out when the PC can't be reached): the on-screen controller off
     * and unconfirmed, its layout back to the default, and the PCs' input rules learned so far forgotten (they are
     * learned again at the next connection). Pairing is kept.
     */
    public static void resetInputSettings(Context context) {
        SharedPreferences prefs = PreferenceManager.getDefaultSharedPreferences(context);
        SharedPreferences.Editor editor = prefs.edit()
                .putBoolean(PREF_OVERLAY, false)
                .putBoolean(PREF_OVERLAY_CONFIRMED, false)
                .putBoolean(PREF_OVERLAY_STREAM_ACTIVE, false)
                .remove(PREF_OVERLAY_MODE)
                .remove(PREF_CAMERA_DRAG)
                .remove(PREF_AUTO_KEYBOARD)
                .remove(PREF_LAST_NOTICE);
        for (String key : prefs.getAll().keySet()) {
            if (key.startsWith(PREF_POLICY_PREFIX)) {
                editor.remove(key);
            }
        }
        editor.commit();
        context.getSharedPreferences(VirtualControllerConfigurationLoader.OSC_PREFERENCE, Context.MODE_PRIVATE)
                .edit().clear().commit();
        LimeLog.info("PocketPC: input and on-screen controller settings reset");
    }

    /** "Reset everything": also every stream setting back to the app's defaults. Pairing is kept. */
    public static void resetAllSettings(Context context) {
        PreferenceManager.getDefaultSharedPreferences(context).edit().clear().commit();
        resetInputSettings(context);
        LimeLog.info("PocketPC: all stream settings reset");
    }

    /** Whether a decision means the controller is shown in this stream. */
    public static boolean showsOverlay(OverlaySafety.Decision decision) {
        return decision == OverlaySafety.Decision.SHOW || decision == OverlaySafety.Decision.SHOW_AND_CONFIRM;
    }

    public StreamSafety(Activity activity, Host host, InputGuard guard, String moonlightUuid, String streamHost,
                        OverlaySafety.Decision decision) {
        this.activity = activity;
        this.host = host;
        this.guard = guard;
        this.moonlightUuid = moonlightUuid;
        this.streamHost = streamHost;
        this.decision = decision;
        guard.setIdleReleaseControllers(showsOverlay(decision));
    }

    /** Adds the exit button and the status line on top of everything else on the stream screen. */
    public void attach(FrameLayout root) {
        this.root = root;
        float density = activity.getResources().getDisplayMetrics().density;
        this.density = density;

        exitButton = new Button(activity);
        exitButton.setText(R.string.pocketpc_stream_exit_button);
        exitButton.setContentDescription(activity.getString(R.string.pocketpc_stream_exit_description));
        exitButton.setAllCaps(false);
        exitButton.setTextColor(Color.WHITE);
        exitButton.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        exitButton.setMinHeight(0);
        exitButton.setMinimumHeight(0);
        exitButton.setPadding((int) (12 * density), (int) (4 * density), (int) (12 * density), (int) (4 * density));
        GradientDrawable pill = new GradientDrawable();
        pill.setColor(0x99000000);
        pill.setCornerRadius(16 * density);
        pill.setStroke((int) density, 0x66FFFFFF);
        exitButton.setBackground(pill);
        exitButton.setFocusable(false);
        exitButton.setOnClickListener(v -> showExitMenu());
        FrameLayout.LayoutParams exitParams = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.TOP | Gravity.CENTER_HORIZONTAL);
        exitParams.topMargin = (int) (6 * density);
        // Above the on-screen controller (which is added later and re-added when the screen turns): touches and
        // drawing follow the Z order.
        exitButton.setTranslationZ(64 * density);
        exitButton.setElevation(64 * density);
        root.addView(exitButton, exitParams);

        // The phone's keyboard, one tap away (games draw their own text boxes, so the PC can't always say when to
        // open it). Top right, clear of the exit button and the controller's top buttons.
        keyboardButton = new Button(activity);
        keyboardButton.setText(R.string.pocketpc_stream_keyboard_button);
        keyboardButton.setContentDescription(activity.getString(R.string.pocketpc_stream_keyboard_description));
        keyboardButton.setAllCaps(false);
        keyboardButton.setTextColor(Color.WHITE);
        keyboardButton.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        keyboardButton.setMinHeight(0);
        keyboardButton.setMinimumHeight(0);
        keyboardButton.setMinWidth(0);
        keyboardButton.setMinimumWidth(0);
        keyboardButton.setPadding((int) (12 * density), (int) (4 * density), (int) (12 * density), (int) (4 * density));
        GradientDrawable keyboardPill = new GradientDrawable();
        keyboardPill.setColor(0x99000000);
        keyboardPill.setCornerRadius(16 * density);
        keyboardPill.setStroke((int) density, 0x66FFFFFF);
        keyboardButton.setBackground(keyboardPill);
        keyboardButton.setFocusable(false);
        keyboardButton.setOnClickListener(v -> host.toggleKeyboard());
        FrameLayout.LayoutParams keyboardParams = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.TOP | Gravity.CENTER_HORIZONTAL);
        keyboardParams.topMargin = (int) (6 * density);
        keyboardButton.setTranslationX(112 * density); // just right of the exit button
        keyboardButton.setTranslationZ(64 * density);
        keyboardButton.setElevation(64 * density);
        root.addView(keyboardButton, keyboardParams);

        // Beside the keyboard: lock the PC in one tap, and the PC screens' brightness. They need PocketPC on the PC,
        // so they appear once the stream's PC turns out to be paired with it (startLink).
        quick = new QuickControls(activity, new QuickControls.Link() {
            @Override
            public CompanionClient client() {
                return linkClient;
            }

            @Override
            public String pcId() {
                PairedPc pc = linkPc;
                return pc != null ? pc.pcId : null;
            }

            @Override
            public String pcName() {
                PairedPc pc = linkPc;
                return pc != null ? pc.name : "";
            }

            @Override
            public void needsUnlock() {
                unlockInPlace();
            }
        });
        quickRow = new LinearLayout(activity);
        quickRow.setOrientation(LinearLayout.HORIZONTAL);
        Button lockButton = quickPill(R.string.pocketpc_quick_lock_icon, R.string.pocketpc_quick_lock_description);
        lockButton.setOnClickListener(v -> quick.lock(v));
        Button brightnessButton = quickPill(R.string.pocketpc_quick_brightness_icon, R.string.pocketpc_quick_brightness_description);
        brightnessButton.setOnClickListener(v -> quick.showBrightness());
        quickRow.addView(lockButton, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT));
        LinearLayout.LayoutParams brightnessParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        brightnessParams.leftMargin = (int) (6 * density);
        quickRow.addView(brightnessButton, brightnessParams);
        FrameLayout.LayoutParams quickParams = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.TOP | Gravity.LEFT);
        quickParams.topMargin = (int) (6 * density);
        quickRow.setTranslationZ(64 * density);
        quickRow.setElevation(64 * density);
        quickRow.setVisibility(View.GONE);
        root.addView(quickRow, quickParams);
        View.OnLayoutChangeListener place = (v, l, t, r, b, oldL, oldT, oldR, oldB) -> placeQuickRow();
        root.addOnLayoutChangeListener(place);
        exitButton.addOnLayoutChangeListener(place);
        keyboardButton.addOnLayoutChangeListener(place);
        quickRow.addOnLayoutChangeListener(place);

        banner = new TextView(activity);
        banner.setTextColor(Color.WHITE);
        banner.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        banner.setGravity(Gravity.CENTER);
        banner.setBackgroundColor(0xCC202020);
        banner.setPadding((int) (12 * density), (int) (6 * density), (int) (12 * density), (int) (6 * density));
        banner.setVisibility(View.GONE);
        banner.setTranslationZ(64 * density);
        banner.setElevation(64 * density);
        banner.setOnClickListener(v -> {
            if (needsUnlock) {
                unlockInPlace();
            } else {
                showExitMenu();
            }
        });
        FrameLayout.LayoutParams bannerParams = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT,
                Gravity.TOP | Gravity.CENTER_HORIZONTAL);
        bannerParams.topMargin = (int) (44 * density);
        root.addView(banner, bannerParams);
    }

    /** A small round button like the exit and keyboard ones, for the quick controls. */
    private Button quickPill(int text, int description) {
        Button button = new Button(activity);
        button.setText(text);
        button.setContentDescription(activity.getString(description));
        button.setAllCaps(false);
        button.setTextColor(Color.WHITE);
        button.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        button.setMinHeight(0);
        button.setMinimumHeight(0);
        button.setMinWidth(0);
        button.setMinimumWidth(0);
        button.setPadding((int) (12 * density), (int) (4 * density), (int) (12 * density), (int) (4 * density));
        GradientDrawable pill = new GradientDrawable();
        pill.setColor(0x99000000);
        pill.setCornerRadius(16 * density);
        pill.setStroke((int) density, 0x66FFFFFF);
        button.setBackground(pill);
        button.setFocusable(false);
        return button;
    }

    /**
     * 🔒 and ☀ go just right of the keyboard button. Where that would cover the on-screen controller's top-right
     * buttons (its default layout) or run off the screen, they go just left of the exit button instead.
     */
    private void placeQuickRow() {
        if (quickRow == null || root == null || quickRow.getVisibility() != View.VISIBLE) {
            return;
        }
        int width = root.getWidth();
        int height = root.getHeight();
        int rowWidth = quickRow.getWidth();
        if (width == 0 || rowWidth == 0) {
            return; // not measured yet; the layout listener comes back
        }
        float gap = 6 * density;
        float right = keyboardButton.getX() + keyboardButton.getWidth() + gap;
        float limit = width;
        if (host.isOverlayShown()) {
            limit = Math.min(limit, controllerTopRightLeft(width, height));
        }
        float x = right + rowWidth + gap <= limit ? right : exitButton.getX() - gap - rowWidth;
        quickRow.setX(Math.max(0, x));
    }

    /** Where the on-screen controller's top-right buttons start in its default layout (Moonlight's 128×72 grid). */
    private static float controllerTopRightLeft(int width, int height) {
        float unit = height / 72f;
        return unit * 96 + (width - height * 16f / 9f);
    }

    /** The stream is up: start the watchdog and the PC link, and ask about a newly enabled controller. */
    public void onStreamStarted() {
        if (started) {
            return;
        }
        started = true;
        dataMeter = new Networks.Meter();
        main.post(tick);
        if (showsOverlay(decision)) {
            PreferenceManager.getDefaultSharedPreferences(activity).edit()
                    .putBoolean(PREF_OVERLAY_STREAM_ACTIVE, true).commit();
        }
        startLink();

        switch (decision) {
            case SHOW_AND_CONFIRM:
                askToKeepOverlay();
                break;
            case OFF_UNCLEAN_EXIT:
                tell(R.string.pocketpc_overlay_off_title, activity.getString(R.string.pocketpc_overlay_off_unclean));
                break;
            case OFF_BLOCKED_BY_PC:
                tell(R.string.pocketpc_overlay_off_title, activity.getString(R.string.pocketpc_overlay_off_pc));
                break;
            default:
                break;
        }
    }

    /** The stream is ending normally: no "didn't end normally" next time, and nothing left running. */
    public void onStreamEnded() {
        if (started && dataMeter != null && Networks.onMobileData(activity)) {
            long used = dataMeter.used();
            if (used > 0) {
                android.widget.Toast.makeText(activity.getApplicationContext(),
                        activity.getString(R.string.pocketpc_stream_data_used, Networks.formatBytes(used)),
                        android.widget.Toast.LENGTH_LONG).show();
            }
        }
        started = false;
        main.removeCallbacks(tick);
        stopLink();
        if (quick != null) {
            quick.dismiss();
        }
        guard.releaseAll("stream ended");
        PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_OVERLAY_STREAM_ACTIVE, false).commit();
        dismissKeepDialog();
    }

    /** The stream screen came to the front or left it (another app, screen off, notification shade, dialog). */
    public void onForeground(boolean foreground) {
        guard.setPaused(InputGuard.PAUSE_BACKGROUND, !foreground);
        updateBanner();
    }

    /** Entering or leaving the on-screen controller's layout editing. */
    public void onEditingLayout(boolean editing) {
        if (editing) {
            // The stream ignores touches while the layout is edited: cancel the ones in progress first, so a held
            // drag can't lose its finger-lift (the cause of the controller-UI lockout).
            host.cancelStreamTouches();
        }
        guard.setPaused(InputGuard.PAUSE_LAYOUT, editing);
        updateBanner();
    }

    /** The on-screen controller was hidden for the rest of the stream. */
    public void onOverlayHidden() {
        guard.setIdleReleaseControllers(false);
        guard.releaseAll("on-screen controller off");
        PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_OVERLAY_STREAM_ACTIVE, false).commit();
        restartLink();
        placeQuickRow(); // the controller's buttons are gone: room right of the keyboard again
    }

    /** Every input event the stream screen receives (touch, key, controller). */
    public void noteUserActivity() {
        guard.noteUserActivity();
    }

    /** Fingers on the stream screen right now: a finger held still on the on-screen controller is not idle. */
    public void setFingersOnScreen(int count) {
        guard.setFingersOnScreen(count);
    }

    // ---- Exit menu ----

    private void showExitMenu() {
        final List<String> labels = new ArrayList<>();
        final List<Runnable> actions = new ArrayList<>();
        labels.add(activity.getString(R.string.pocketpc_stream_disconnect));
        actions.add(host::disconnect);
        if (host.isEditingLayout()) {
            labels.add(activity.getString(R.string.pocketpc_stream_finish_layout));
            actions.add(() -> {
                host.finishEditingLayout();
                onEditingLayout(false);
            });
        }
        if (host.isOverlayShown()) {
            // A gamepad only reaches games that support one (and needs the PC's gamepad driver); keys mode is a
            // keyboard and mouse for PC games; mouse mode is for the desktop.
            labels.add(activity.getString(R.string.pocketpc_stream_overlay_mode, modeName(host.getOverlayMode())));
            actions.add(this::chooseOverlayMode);
            if (host.getOverlayMode() == MODE_KEYS) {
                final boolean drag = host.isCameraDrag();
                labels.add(activity.getString(drag ? R.string.pocketpc_stream_camera_drag_on : R.string.pocketpc_stream_camera_drag_off));
                actions.add(() -> {
                    host.setCameraDrag(!drag);
                    PreferenceManager.getDefaultSharedPreferences(activity).edit().putBoolean(PREF_CAMERA_DRAG, !drag).apply();
                });
            }
            labels.add(activity.getString(R.string.pocketpc_stream_overlay_off));
            actions.add(() -> turnOverlayOff(null));
        }
        final boolean autoKeyboard = isAutoKeyboard(activity);
        labels.add(activity.getString(autoKeyboard ? R.string.pocketpc_stream_auto_keyboard_on : R.string.pocketpc_stream_auto_keyboard_off));
        actions.add(() -> PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_AUTO_KEYBOARD, !autoKeyboard).apply());
        if (needsUnlock) {
            labels.add(activity.getString(R.string.pocketpc_stream_unlock));
            actions.add(this::unlockInPlace);
        }
        labels.add(activity.getString(R.string.pocketpc_stream_release_all));
        actions.add(() -> {
            host.cancelStreamTouches();
            guard.releaseAll("released from the exit menu");
        });

        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_stream_exit_title)
                .setItems(labels.toArray(new String[0]), (dialog, which) -> actions.get(which).run())
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    /** Gamepad, keyboard and mouse, or mouse: switches at once and is remembered for the next stream. */
    public void chooseOverlayMode() {
        final int current = host.getOverlayMode();
        final int[] modes = {MODE_KEYS, MODE_GAMEPAD, MODE_MOUSE};
        String[] items = new String[modes.length];
        int checked = 0;
        for (int i = 0; i < modes.length; i++) {
            items[i] = modeDescription(modes[i]);
            if (modes[i] == current) {
                checked = i;
            }
        }
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_stream_overlay_mode_title)
                .setSingleChoiceItems(items, checked, (dialog, which) -> {
                    dialog.dismiss();
                    setOverlayMode(modes[which]);
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    /** Switches the controller's mode, letting go of everything the old mode held, and remembers it. */
    public void setOverlayMode(int mode) {
        if (mode == host.getOverlayMode()) {
            return;
        }
        host.cancelStreamTouches();
        guard.releaseAll("controller to " + modeName(mode));
        host.setOverlayMode(mode);
        PreferenceManager.getDefaultSharedPreferences(activity).edit().putInt(PREF_OVERLAY_MODE, mode).apply();
    }

    /** The controller's mode from last time (gamepad if never chosen). */
    public static int savedOverlayMode(Context context) {
        int mode = PreferenceManager.getDefaultSharedPreferences(context).getInt(PREF_OVERLAY_MODE, MODE_GAMEPAD);
        return mode == MODE_MOUSE || mode == MODE_KEYS ? mode : MODE_GAMEPAD;
    }

    public static boolean savedCameraDrag(Context context) {
        return PreferenceManager.getDefaultSharedPreferences(context).getBoolean(PREF_CAMERA_DRAG, true);
    }

    public static boolean isAutoKeyboard(Context context) {
        return PreferenceManager.getDefaultSharedPreferences(context).getBoolean(PREF_AUTO_KEYBOARD, true);
    }

    private String modeName(int mode) {
        switch (mode) {
            case MODE_KEYS:
                return activity.getString(R.string.pocketpc_stream_mode_keys);
            case MODE_MOUSE:
                return activity.getString(R.string.pocketpc_stream_mode_mouse);
            default:
                return activity.getString(R.string.pocketpc_stream_mode_gamepad);
        }
    }

    private String modeDescription(int mode) {
        switch (mode) {
            case MODE_KEYS:
                return activity.getString(R.string.pocketpc_stream_mode_keys_description);
            case MODE_MOUSE:
                return activity.getString(R.string.pocketpc_stream_mode_mouse_description);
            default:
                return activity.getString(R.string.pocketpc_stream_mode_gamepad_description);
        }
    }

    private void turnOverlayOff(String why) {
        if (host.isOverlayShown()) {
            host.cancelStreamTouches();
            host.hideOverlay();
            onOverlayHidden();
        }
        PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_OVERLAY, false)
                .putBoolean(PREF_OVERLAY_CONFIRMED, false)
                .commit();
        dismissKeepDialog();
        if (why != null) {
            tell(R.string.pocketpc_overlay_off_title, why);
        }
    }

    // ---- "Keep the on-screen controller?" ----

    private void askToKeepOverlay() {
        keepCountdown = new KeepCountdown(SystemClock.uptimeMillis(), KeepCountdown.DEFAULT_MILLIS);
        keepDialog = new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_overlay_keep_title)
                .setMessage(keepMessage(15))
                .setCancelable(false)
                .setPositiveButton(R.string.pocketpc_overlay_keep, (d, w) -> {
                    if (keepCountdown != null && keepCountdown.keep()) {
                        PreferenceManager.getDefaultSharedPreferences(activity).edit()
                                .putBoolean(PREF_OVERLAY_CONFIRMED, true).apply();
                    }
                    keepCountdown = null;
                })
                .setNegativeButton(R.string.pocketpc_overlay_turn_off, (d, w) -> {
                    if (keepCountdown != null && keepCountdown.revert()) {
                        turnOverlayOff(null);
                    }
                    keepCountdown = null;
                })
                .create();
        keepDialog.show();
    }

    private void updateCountdown() {
        KeepCountdown countdown = keepCountdown;
        if (countdown == null) {
            return;
        }
        long now = SystemClock.uptimeMillis();
        if (countdown.tick(now)) {
            keepCountdown = null;
            turnOverlayOff(activity.getString(R.string.pocketpc_overlay_off_not_kept));
            return;
        }
        if (keepDialog != null && keepDialog.isShowing()) {
            keepDialog.setMessage(keepMessage(countdown.secondsLeft(now)));
        }
    }

    private String keepMessage(int seconds) {
        return activity.getResources().getQuantityString(R.plurals.pocketpc_overlay_keep_message, seconds, seconds);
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
        keepCountdown = null;
    }

    // ---- What the PC allows ----

    private void onPolicy(InputPolicy newPolicy, JSONObject input) {
        if (input != null) {
            host.onGamepadDriver(input.optString("gamepadDriver", "unknown"));
        }
        policy = newPolicy;
        cachePolicy(newPolicy);
        guard.setIdleReleaseMillis(newPolicy.idleReleaseMillis());
        guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, newPolicy.pauseForLocalInput());
        guard.setPaused(InputGuard.PAUSE_BLOCKED, !newPolicy.phoneInput);

        if ((!newPolicy.overlayAllowed || !newPolicy.phoneInput) && host.isOverlayShown()) {
            turnOverlayOff(newPolicy.notice != null ? newPolicy.notice : activity.getString(R.string.pocketpc_overlay_off_pc));
        } else if (newPolicy.notice != null && newPolicy.noticeId != null) {
            SharedPreferences prefs = PreferenceManager.getDefaultSharedPreferences(activity);
            if (!newPolicy.noticeId.equals(prefs.getString(PREF_LAST_NOTICE, null))) {
                prefs.edit().putString(PREF_LAST_NOTICE, newPolicy.noticeId).apply();
                tell(R.string.pocketpc_input_notice_title, newPolicy.notice);
            }
        }
        updateBanner();
    }

    private void updateBanner() {
        if (banner == null) {
            return;
        }
        String text = null;
        if (guard.isPausedFor(InputGuard.PAUSE_BLOCKED)) {
            text = activity.getString(policy.safeMode ? R.string.pocketpc_input_paused_safe_mode : R.string.pocketpc_input_paused_blocked);
        } else if (guard.isPausedFor(InputGuard.PAUSE_LOCAL_INPUT)) {
            text = activity.getString(R.string.pocketpc_input_paused_local);
        } else if (guard.isPausedFor(InputGuard.PAUSE_LAYOUT)) {
            text = activity.getString(R.string.pocketpc_input_paused_layout);
        } else if (needsUnlock) {
            text = activity.getString(R.string.pocketpc_stream_locked_banner);
        }
        banner.setText(text);
        banner.setVisibility(text == null ? View.GONE : View.VISIBLE);
    }

    private void tell(int title, String message) {
        if (activity.isFinishing()) {
            return;
        }
        new AlertDialog.Builder(activity)
                .setTitle(title)
                .setMessage(message)
                .setPositiveButton(android.R.string.ok, null)
                .show();
    }

    private static InputPolicy cachedPolicy(SharedPreferences prefs, String uuid) {
        if (uuid == null) {
            return InputPolicy.DEFAULT;
        }
        String raw = prefs.getString(PREF_POLICY_PREFIX + uuid, null);
        if (raw == null) {
            return InputPolicy.DEFAULT;
        }
        try {
            JSONObject json = new JSONObject(raw);
            // Someone being at the PC last time says nothing about now; the rest is what the PC allowed.
            json.put("localActive", false);
            return InputPolicy.fromJson(json);
        } catch (JSONException e) {
            return InputPolicy.DEFAULT;
        }
    }

    private void cachePolicy(InputPolicy p) {
        if (moonlightUuid == null) {
            return;
        }
        try {
            JSONObject json = new JSONObject()
                    .put("phoneInput", p.phoneInput)
                    .put("overlayAllowed", p.overlayAllowed)
                    .put("localInputWins", p.localInputWins)
                    .put("idleReleaseSeconds", p.idleReleaseSeconds)
                    .put("safeMode", p.safeMode);
            PreferenceManager.getDefaultSharedPreferences(activity).edit()
                    .putString(PREF_POLICY_PREFIX + moonlightUuid, json.toString()).apply();
        } catch (JSONException ignored) {
            // Not cached: next time starts from the defaults and the PC's answer.
        }
    }

    // ---- Link to PocketPC on the PC ----

    private void startLink() {
        final PairedPc pc = moonlightUuid == null ? null : PairedPcStore.findByMoonlightUuid(activity, moonlightUuid);
        if (pc == null) {
            LimeLog.info("PocketPC: this PC isn't paired with PocketPC; the phone-side protections still apply");
            return;
        }
        linkPc = pc;
        if (quickRow != null && quickRow.getVisibility() != View.VISIBLE) {
            quickRow.setVisibility(View.VISIBLE); // placed by the layout listener once it's measured
        }
        linkWanted = true;
        final boolean overlay = host.isOverlayShown();
        linkThread = new Thread(() -> runLink(pc, overlay), "PocketPC stream link");
        linkThread.setDaemon(true);
        linkThread.start();
    }

    private void stopLink() {
        linkWanted = false;
        LiveStream stream = liveStream;
        if (stream != null) {
            stream.close();
        }
        if (linkThread != null) {
            linkThread.interrupt();
            linkThread = null;
        }
    }

    private void restartLink() {
        if (started) {
            stopLink();
            startLink();
        }
    }

    private void runLink(PairedPc pc, boolean overlay) {
        long wait = RECONNECT_MIN_MS;
        while (linkWanted) {
            try {
                List<String> hosts = new ArrayList<>();
                if (streamHost != null) {
                    hosts.add(streamHost); // the address the stream reached works right now
                }
                for (String h : pc.hostsToTry(streamHost == null || !PairedPc.isTailscaleAddress(streamHost))) {
                    if (!hosts.contains(h)) {
                        hosts.add(h);
                    }
                }
                CompanionClient client = CompanionClient.connectFirstReachable(
                        DeviceIdentity.get(), hosts, pc.port, pc.serverFingerprint);
                try {
                    Sessions.ensure(client, pc);
                } catch (PasskeyStore.NeedsUserException | PasskeyStore.LostException e) {
                    setNeedsUnlock(true);
                    throw new IOException("PocketPC is locked: no session for the stream's link to the PC");
                }
                LiveStream stream = client.openLive(true, overlay);
                setNeedsUnlock(false);
                liveStream = stream;
                linkClient = client;
                wait = RECONNECT_MIN_MS;
                try {
                    LiveEvent event;
                    while (linkWanted && (event = stream.next()) != null) {
                        JSONObject input = null;
                        JSONObject textFocus = null;
                        boolean relevant = false;
                        if (LiveEvent.SNAPSHOT.equals(event.name)) {
                            input = event.sections().optJSONObject("input");
                            // Not the text focus: (re)connecting mustn't pop the keyboard open; only a change does.
                            relevant = true;
                        } else if (LiveEvent.STATE.equals(event.name) && TEXT_FOCUS_SECTION.equals(event.section())) {
                            textFocus = event.value();
                        } else if (LiveEvent.STATE.equals(event.name) && "input".equals(event.section())) {
                            input = event.value();
                            relevant = true;
                        } else if (LiveEvent.BYE.equals(event.name)) {
                            if ("locked".equals(event.reason()) || "session_expired".equals(event.reason())) {
                                Sessions.forget(pc.pcId);
                            }
                            break;
                        }
                        if (textFocus != null) {
                            final boolean editable = textFocus.optBoolean("editable", false);
                            main.post(() -> {
                                // Someone typing at the PC itself: that text box is theirs, don't pop the phone's
                                // keyboard up for it.
                                if (linkWanted && !(editable && guard.isPausedFor(InputGuard.PAUSE_LOCAL_INPUT))) {
                                    host.onPcTextFocus(editable);
                                }
                            });
                        }
                        if (relevant) {
                            final InputPolicy p = InputPolicy.fromJson(input);
                            final JSONObject section = input;
                            main.post(() -> {
                                if (linkWanted) {
                                    onPolicy(p, section);
                                }
                            });
                        }
                    }
                } finally {
                    stream.close();
                    liveStream = null;
                    linkClient = null;
                }
            } catch (Exception e) {
                if (e instanceof CompanionException
                        && (((CompanionException) e).needsUnlock() || ((CompanionException) e).needsPasskey())) {
                    Sessions.forget(pc.pcId); // the PC no longer takes this token: unlock again (silently if possible)
                }
                LimeLog.info("PocketPC: stream link to the PC: " + e.getMessage());
            }

            if (!linkWanted) {
                break;
            }
            // Lost the PC: someone at the PC can't be detected now, so don't stay paused because of it.
            main.post(() -> {
                if (linkWanted && guard.isPausedFor(InputGuard.PAUSE_LOCAL_INPUT)) {
                    guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, false);
                    updateBanner();
                }
            });
            try {
                synchronized (linkWake) {
                    linkWake.wait(wait);
                }
            } catch (InterruptedException e) {
                break;
            }
            wait = Math.min(RECONNECT_MAX_MS, wait * 2);
        }
    }

    private void setNeedsUnlock(boolean value) {
        main.post(() -> {
            if (needsUnlock != value) {
                needsUnlock = value;
                updateBanner();
            }
        });
    }

    /**
     * Unlocks PocketPC with the phone's fingerprint, face or screen lock in a system dialog over the stream (another
     * screen would end the stream), then wakes the link so it gets its session at once.
     */
    private void unlockInPlace() {
        UserCheck.prompt(activity, activity.getString(R.string.pocketpc_unlock_app_title),
                activity.getString(R.string.pocketpc_stream_unlock_why), new UserCheck.Callback() {
                    @Override
                    public void done(boolean ok, CharSequence error) {
                        if (ok) {
                            AppLock.unlocked();
                            synchronized (linkWake) {
                                linkWake.notifyAll();
                            }
                        } else if (error != null && !activity.isFinishing()) {
                            android.widget.Toast.makeText(activity, error, android.widget.Toast.LENGTH_LONG).show();
                        }
                    }

                    @Override
                    public void useScreenLock() {
                        if (!activity.isFinishing()) {
                            tell(R.string.pocketpc_stream_unlock, activity.getString(R.string.pocketpc_stream_unlock_in_remote));
                        }
                    }
                });
    }
}
