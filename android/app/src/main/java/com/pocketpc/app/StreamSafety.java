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
import android.widget.PopupMenu;
import android.widget.TextView;

import com.limelight.LimeLog;
import com.limelight.R;
import com.limelight.binding.input.virtual_controller.VirtualControllerConfigurationLoader;
import com.limelight.nvstream.NvConnection;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;
import com.pocketpc.core.ControlsMemory;
import com.pocketpc.core.GameLayout;
import com.pocketpc.core.GamePresets;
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
 * <li>pausing while the stream isn't on screen, while the controls' layout is edited, and while someone uses the
 * PC's own mouse or keyboard (the PC tells the phone over PocketPC's live connection);</li>
 * <li>the game controls (the 🎮 button: tap to show or hide, hold for layouts; see README, "Game controls") only
 * appear by themselves when the PC allows them and the last stream that showed them ended normally; controls turned on
 * in Settings must be kept within 15 seconds or they switch themselves off. Whether they were on, and which layout,
 * is remembered per game.</li>
 * </ul>
 * Game calls the {@code on…} hooks; everything runs on the main thread except the PC link.
 */
public final class StreamSafety {

    /** What the stream screen does for the safety controls. */
    public interface Host {
        /** Ends the stream and closes the stream screen. */
        void disconnect();

        /** Whether Moonlight's Xbox-style on-screen controller (the Gamepad layout) is showing. */
        boolean isGamepadShown();

        /** Shows the Xbox-style controller (as gamepad 1 on the PC; needs the PC's gamepad driver). */
        void showGamepad();

        /** Hides the Xbox-style controller, centring its sticks and letting go of its buttons. */
        void hideGamepad();

        /** Whether the Xbox-style controller's layout is being edited. */
        boolean isEditingGamepad();

        /** Starts moving and resizing the Xbox-style controller's buttons. */
        void editGamepad();

        /** Leaves the Xbox-style controller's layout editing (saving it). */
        void finishEditingGamepad();

        /** The Xbox-style controller's opacity, 0-100 (Moonlight's setting). */
        void setGamepadOpacity(int percent);

        /** Cancels every touch the stream is tracking (so no finger-lift can be lost). */
        void cancelStreamTouches();

        /** Opens or closes the phone's keyboard (typing goes to the PC). */
        void toggleKeyboard();

        /** Opens the phone's keyboard if it isn't open (a chat button). */
        void openKeyboard();

        /**
         * The PC says whether a text box has the keyboard focus there (a Windows text field: the browser's address
         * bar, a search box, a chat app...). Games that draw their own text boxes don't tell Windows.
         */
        default void onPcTextFocus(boolean editable) {
        }
    }

    /**
     * What the earlier on-screen controller was (0 gamepad, 1 mouse, 2 keys); read once to pick the matching layout
     * (see {@link ControlsStore}).
     */
    static final String PREF_OVERLAY_MODE = "pocketpc_osc_mode";
    /** The earlier keys mode's camera setting; only removed now. */
    private static final String PREF_CAMERA_DRAG = "pocketpc_osc_camera_drag";
    /** Open the phone's keyboard when a text box on the PC gets the focus (default on). */
    public static final String PREF_AUTO_KEYBOARD = "pocketpc_auto_keyboard";

    /**
     * Whether the game controls are on (the Settings checkbox, kept in step with the 🎮 button; it applies to games
     * with nothing remembered).
     */
    public static final String PREF_OVERLAY = "pocketpc_controls_on";
    /**
     * Moonlight's own on-screen controller setting. Moonlight adds a virtual gamepad to every stream while it's on, so
     * it stays off: the gamepad is only there for the Gamepad layout (see {@link #startsWithGamepad}). Its old value
     * becomes {@link #PREF_OVERLAY} once.
     */
    private static final String PREF_MOONLIGHT_OVERLAY = "checkbox_show_onscreen_controls";
    /** Kept after turning them on (the 15-second confirmation), or turned on with the 🎮 button. */
    public static final String PREF_OVERLAY_CONFIRMED = "pocketpc_osc_confirmed";
    /** True while a stream that shows the on-screen controller runs; still true next time = it didn't end normally. */
    public static final String PREF_OVERLAY_STREAM_ACTIVE = "pocketpc_osc_stream_active";
    private static final String PREF_LAST_NOTICE = "pocketpc_last_input_notice";
    private static final String PREF_POLICY_PREFIX = "pocketpc_input_policy_";

    /** The PC's live section saying whether a text box has the keyboard focus there: {"editable": true}. */
    static final String TEXT_FOCUS_SECTION = "textFocus";
    /** The PC's live section naming the program in front: {"app": "robloxplayerbeta", "name": "Roblox"}. */
    static final String FOREGROUND_SECTION = "foregroundApp";
    /** Moonlight's opacity setting for the Xbox-style controller. */
    private static final String PREF_GAMEPAD_OPACITY = "seekbar_osc_opacity";
    private static final long TICK_MS = 250;
    private static final long RECONNECT_MIN_MS = 2000;
    private static final long RECONNECT_MAX_MS = 30000;

    private final Activity activity;
    private final Host host;
    private final NvConnection conn;
    private final InputGuard guard;
    private final String moonlightUuid;
    private final String streamHost;
    private final OverlaySafety.Decision decision;
    /** The stream's app in the per-game memory. */
    private final String appKey;
    private final ControlsStore store;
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
    /** 🎮 controls, 🔒 Lock and ☀ brightness, just right of the keyboard button (see {@link #placeQuickRow()}). */
    private LinearLayout quickRow;
    private Button controlsButton;
    private Button lockButton;
    private Button brightnessButton;
    /** The keys-and-mouse game controls (the Gamepad layout is Moonlight's controller instead). */
    private GameControlsOverlay controls;
    private ControlsMenu controlsMenu;
    /** The layout shown now (null when the controls are hidden). */
    private String shownLayoutId;
    /** The program in front on the PC in the per-game memory (null until the PC says). */
    private String foregroundKey;
    /** The PC's virtual gamepad driver: "installed", "missing" or "unknown" (not paired with PocketPC). */
    private String gamepadDriver = "unknown";
    private boolean gamepadDriverWarned;
    /** Controls don't come back by themselves for the rest of this stream (the last one didn't end normally). */
    private boolean autoShowSuppressed;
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
    /** Ask PocketPC on the PC to switch Windows HDR off while this SDR stream runs (see {@link #setCleanSdr}). */
    private volatile boolean cleanSdr;
    /** "SDR · HEVC Main · 8-bit" and why, once the stream says (first line of the exit menu), else null. */
    private String streamMode;
    private volatile LiveStream liveStream;
    private Thread linkThread;
    private boolean started;
    /** The stream's link to the PC has no session: PocketPC must be unlocked (banner). */
    private boolean needsUnlock;
    private Networks.Meter dataMeter;
    /** Wakes the link thread early (after an unlock). */
    private final Object linkWake = new Object();

    /** The stream's app in the per-game memory (from the stream screen's intent extras). */
    public static String appKey(String moonlightUuid, int appId, String appName) {
        return ControlsMemory.streamAppKey(moonlightUuid, appId, appName);
    }

    /**
     * Decides, before the stream starts, whether the game controls may appear (call before the gamepad mask and
     * Moonlight's controller are set up). They are wanted when this game had them on last time (or, for a game with
     * nothing remembered, when they were on last time anywhere). The decision switches them off when the last stream
     * with them didn't end normally (and then no game gets them back by itself), or when the PC said no last time.
     */
    public static OverlaySafety.Decision decideOverlay(Context context, String moonlightUuid, String appKey) {
        SharedPreferences prefs = PreferenceManager.getDefaultSharedPreferences(context);
        if (prefs.contains(PREF_MOONLIGHT_OVERLAY)) {
            if (!prefs.contains(PREF_OVERLAY)) {
                prefs.edit().putBoolean(PREF_OVERLAY, prefs.getBoolean(PREF_MOONLIGHT_OVERLAY, false)).commit();
            }
            prefs.edit().remove(PREF_MOONLIGHT_OVERLAY).commit(); // read again for the gamepad count: off from now on
        }
        ControlsStore store = new ControlsStore(context);
        ControlsMemory.Choice remembered = store.remembered(appKey);
        boolean turnedOn = remembered != null ? remembered.on : prefs.getBoolean(PREF_OVERLAY, false);
        boolean confirmed = prefs.getBoolean(PREF_OVERLAY_CONFIRMED, false);
        boolean lastClean = !prefs.getBoolean(PREF_OVERLAY_STREAM_ACTIVE, false);
        OverlaySafety.Decision decision = OverlaySafety.decide(turnedOn, confirmed, lastClean, cachedPolicy(prefs, moonlightUuid));

        SharedPreferences.Editor editor = prefs.edit();
        editor.putBoolean(PREF_OVERLAY_STREAM_ACTIVE, false);
        if (OverlaySafety.turnsSettingOff(decision)) {
            // Off for safety: turning them on again in Settings asks for confirmation again.
            editor.putBoolean(PREF_OVERLAY, false).putBoolean(PREF_OVERLAY_CONFIRMED, false);
        } else if (!turnedOn) {
            editor.putBoolean(PREF_OVERLAY, false); // the Settings checkbox shows what the button did
        }
        editor.commit();
        if (decision == OverlaySafety.Decision.OFF_UNCLEAN_EXIT) {
            store.turnAllOff(); // nothing comes back on by itself; the 🎮 button still works
        }
        LimeLog.info("PocketPC: game controls decision: " + decision + (remembered != null ? " (remembered for this game)" : ""));
        return decision;
    }

    /** The layout this stream starts with: the one remembered for its game, else the one used last. */
    public static String startLayout(Context context, String appKey) {
        ControlsStore store = new ControlsStore(context);
        ControlsMemory.Choice remembered = store.remembered(appKey);
        if (remembered != null && store.exists(remembered.layoutId)) {
            return remembered.layoutId;
        }
        return store.currentId();
    }

    /** Whether a stream with this decision starts with Moonlight's Xbox-style controller (the Gamepad layout). */
    public static boolean startsWithGamepad(Context context, String appKey, OverlaySafety.Decision decision) {
        if (!showsOverlay(decision)) {
            return false;
        }
        GameLayout layout = new ControlsStore(context).getOrDefault(startLayout(context, appKey));
        return layout.gamepad;
    }

    /**
     * Settings: the checkbox (kept in step with the 🎮 button) changed. Turned on there, the controls must be
     * confirmed in the next stream; and it becomes the setting for every game (what was remembered per game is
     * forgotten).
     */
    public static void onOverlaySettingChanged(Context context, boolean nowOn) {
        PreferenceManager.getDefaultSharedPreferences(context).edit()
                .putBoolean(PREF_OVERLAY_CONFIRMED, false)
                .apply();
        new ControlsStore(context).forgetGames();
        LimeLog.info("PocketPC: game controls setting changed to " + nowOn + "; it will be confirmed in the next stream");
    }

    /**
     * The Remote tab's "Reset settings" (and the way out when the PC can't be reached): the game controls off and
     * unconfirmed, every game forgotten, the ready-made layouts and Moonlight's controller layout back to the
     * defaults, and the PCs' input rules learned so far forgotten (they are learned again at the next connection).
     * Pairing and the person's own layouts are kept.
     */
    public static void resetInputSettings(Context context) {
        SharedPreferences prefs = PreferenceManager.getDefaultSharedPreferences(context);
        SharedPreferences.Editor editor = prefs.edit()
                .putBoolean(PREF_OVERLAY, false)
                .remove(PREF_MOONLIGHT_OVERLAY)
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
        ControlsStore.resetAll(context);
        LimeLog.info("PocketPC: input and game controls settings reset");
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

    public StreamSafety(Activity activity, Host host, NvConnection conn, String moonlightUuid, String streamHost,
                        OverlaySafety.Decision decision, String appKey) {
        this.activity = activity;
        this.host = host;
        this.conn = conn;
        this.guard = conn.getInputGuard();
        this.moonlightUuid = moonlightUuid;
        this.streamHost = streamHost;
        this.decision = decision;
        this.appKey = appKey;
        this.store = new ControlsStore(activity);
        this.autoShowSuppressed = decision == OverlaySafety.Decision.OFF_UNCLEAN_EXIT;
        // What the PC allowed last time, until it says again (the 🎮 button checks it).
        this.policy = cachedPolicy(PreferenceManager.getDefaultSharedPreferences(activity), moonlightUuid);
        guard.setIdleReleaseControllers(host.isGamepadShown());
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

        // Beside the keyboard: the game controls (always: their keys go over the stream), then lock the PC in one tap
        // and the PC screens' brightness. Those two need PocketPC on the PC, so they appear once the stream's PC turns
        // out to be paired with it (startLink).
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
        controlsButton = quickPill(R.string.pocketpc_quick_controls_icon, R.string.pocketpc_quick_controls_description);
        controlsButton.setOnClickListener(v -> toggleControls());
        controlsButton.setOnLongClickListener(v -> {
            showControlsMenu(v);
            return true;
        });
        lockButton = quickPill(R.string.pocketpc_quick_lock_icon, R.string.pocketpc_quick_lock_description);
        lockButton.setOnClickListener(v -> quick.lock(v));
        lockButton.setVisibility(View.GONE);
        brightnessButton = quickPill(R.string.pocketpc_quick_brightness_icon, R.string.pocketpc_quick_brightness_description);
        brightnessButton.setOnClickListener(v -> quick.showBrightness());
        brightnessButton.setVisibility(View.GONE);
        quickRow.addView(controlsButton, new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT));
        LinearLayout.LayoutParams lockParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        lockParams.leftMargin = (int) (6 * density);
        quickRow.addView(lockButton, lockParams);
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

        // The game controls (keys and mouse), under the buttons above.
        controls = new GameControlsOverlay(activity, root, conn, new GameControlsOverlay.Listener() {
            @Override
            public void onEditingChanged(boolean editing) {
                onEditingLayout(editing);
            }

            @Override
            public void onLayoutEdited(GameLayout layout) {
                store.save(layout);
                rememberShown(layout.id);
            }

            @Override
            public void openKeyboard() {
                host.openKeyboard();
            }
        });
        controlsMenu = new ControlsMenu(activity, store, new MenuActions());
        if (showsOverlay(decision)) {
            String id = startLayout(activity, appKey);
            GameLayout layout = store.getOrDefault(id);
            if (layout.gamepad) {
                shownLayoutId = host.isGamepadShown() ? layout.id : null; // Game showed it (the gamepad mask needs it)
            } else {
                controls.show(layout);
                shownLayoutId = layout.id;
            }
        }
        updateControlsButton();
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
     * 🎮, 🔒 and ☀ go just right of the keyboard button. Where that would cover the Xbox-style controller's top-right
     * buttons (its default layout) or run off the screen, they go just left of the exit button instead. (The ready-made
     * layouts keep that strip free; the buttons are above the controls anyway.)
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
        if (host.isGamepadShown()) {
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

    /**
     * Clean SDR: while this stream is SDR, PocketPC on the PC switches Windows HDR off (and back on 10 seconds after
     * the stream ends), because an HDR desktop sent as SDR looks washed out. Call before {@link #onStreamStarted()};
     * a change later reconnects the link with the new choice.
     */
    public void setCleanSdr(boolean on) {
        if (cleanSdr == on) {
            return;
        }
        cleanSdr = on;
        LimeLog.info("PocketPC: clean SDR " + (on ? "on" : "off") + " for this stream");
        if (linkPc != null) {
            restartLink();
        }
    }

    /** What the stream is ("SDR · HEVC Main · 8-bit") and why, for the exit menu. */
    public void setStreamMode(String line, String why) {
        streamMode = why == null || why.isEmpty() ? line : line + " — " + why;
    }

    /** The stream is up: start the watchdog and the PC link, and ask about newly enabled controls. */
    public void onStreamStarted() {
        if (started) {
            return;
        }
        started = true;
        dataMeter = new Networks.Meter();
        main.post(tick);
        if (isOverlayShown()) {
            PreferenceManager.getDefaultSharedPreferences(activity).edit()
                    .putBoolean(PREF_OVERLAY_STREAM_ACTIVE, true).commit();
        }
        startLink();

        switch (decision) {
            case SHOW_AND_CONFIRM:
                if (isOverlayShown()) {
                    askToKeepOverlay();
                }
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
        if (controls != null) {
            controls.hide(); // lets go of what they hold; the remembered choice stays for next time
        }
        guard.releaseAll("stream ended");
        PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_OVERLAY_STREAM_ACTIVE, false).commit();
        dismissKeepDialog();
    }

    /** The stream screen came to the front or left it (another app, screen off, notification shade, dialog). */
    public void onForeground(boolean foreground) {
        if (!foreground && controls != null) {
            controls.releaseAll(); // fingers on the controls are forgotten too: nothing comes back when it returns
        }
        guard.setPaused(InputGuard.PAUSE_BACKGROUND, !foreground);
        updateBanner();
    }

    /** Picture-in-picture: no controls on the little window. */
    public void onPictureInPicture(boolean inPip) {
        if (controls != null) {
            controls.setHiddenForPip(inPip);
        }
    }

    /** Entering or leaving the game controls' (or the Xbox-style controller's) layout editing. */
    public void onEditingLayout(boolean editing) {
        if (editing) {
            // The stream ignores touches while the layout is edited: cancel the ones in progress first, so a held
            // drag can't lose its finger-lift (the cause of the controller-UI lockout).
            host.cancelStreamTouches();
        }
        guard.setPaused(InputGuard.PAUSE_LAYOUT, editing);
        updateBanner();
    }

    /** Whether game controls of any kind are showing (keys and mouse, or the Xbox-style controller). */
    public boolean isOverlayShown() {
        return (controls != null && controls.isShown()) || host.isGamepadShown();
    }

    private boolean isEditingControls() {
        return (controls != null && controls.isEditing()) || host.isEditingGamepad();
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
        if (streamMode != null) {
            // What the stream is (HDR10 or SDR, codec, bit depth): tapping it explains the HDR setting.
            labels.add(streamMode);
            actions.add(this::explainStreamMode);
        }
        labels.add(activity.getString(R.string.pocketpc_stream_disconnect));
        actions.add(host::disconnect);
        if (isEditingControls()) {
            labels.add(activity.getString(R.string.pocketpc_stream_finish_layout));
            actions.add(this::finishEditing);
        }
        if (isOverlayShown()) {
            labels.add(activity.getString(R.string.pocketpc_stream_controls_layout, layoutName(shownLayoutId)));
            actions.add(() -> controlsMenu.chooseLayout());
            labels.add(activity.getString(R.string.pocketpc_stream_overlay_off));
            actions.add(() -> turnControlsOff(true));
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
            if (controls != null) {
                controls.releaseAll();
            }
            guard.releaseAll("released from the exit menu");
        });

        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_stream_exit_title)
                .setItems(labels.toArray(new String[0]), (dialog, which) -> actions.get(which).run())
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private void explainStreamMode() {
        tell(R.string.pocketpc_hdr_mode_title, activity.getString(R.string.pocketpc_hdr_mode_explain, streamMode,
                activity.getString(cleanSdr ? R.string.pocketpc_hdr_clean_sdr_active : R.string.pocketpc_hdr_clean_sdr_inactive)));
    }

    public static boolean isAutoKeyboard(Context context) {
        return PreferenceManager.getDefaultSharedPreferences(context).getBoolean(PREF_AUTO_KEYBOARD, true);
    }

    // ---- Game controls: the 🎮 button ----

    /** Tap on 🎮: the controls appear or disappear at once (and that is remembered for this game). */
    private void toggleControls() {
        if (isEditingControls()) {
            finishEditing();
            return;
        }
        if (isOverlayShown()) {
            turnControlsOff(true);
        } else {
            turnControlsOn(currentLayoutId(), true);
        }
    }

    /** Hold on 🎮: switch layout, edit it, opacity, manage layouts. */
    private void showControlsMenu(View anchor) {
        final boolean shown = isOverlayShown();
        PopupMenu menu = new PopupMenu(activity, anchor);
        menu.getMenu().add(0, 1, 0, shown ? R.string.pocketpc_controls_menu_hide : R.string.pocketpc_controls_menu_show);
        menu.getMenu().add(0, 2, 1, activity.getString(R.string.pocketpc_controls_menu_layout, layoutName(currentLayoutId())));
        menu.getMenu().add(0, 3, 2, R.string.pocketpc_controls_menu_edit);
        menu.getMenu().add(0, 4, 3, R.string.pocketpc_controls_menu_opacity);
        menu.getMenu().add(0, 5, 4, R.string.pocketpc_controls_menu_manage);
        menu.setOnMenuItemClickListener(item -> {
            switch (item.getItemId()) {
                case 1:
                    toggleControls();
                    return true;
                case 2:
                    controlsMenu.chooseLayout();
                    return true;
                case 3:
                    editControls();
                    return true;
                case 4:
                    controlsMenu.askOpacity();
                    return true;
                case 5:
                    controlsMenu.manage();
                    return true;
                default:
                    return false;
            }
        });
        menu.show();
    }

    /** The layout shown now, or the one that would be shown. */
    private String currentLayoutId() {
        if (shownLayoutId != null && store.exists(shownLayoutId)) {
            return shownLayoutId;
        }
        ControlsMemory.Choice choice = foregroundKey != null ? store.remembered(foregroundKey) : null;
        if (choice == null) {
            choice = store.remembered(appKey);
        }
        if (choice != null && store.exists(choice.layoutId)) {
            return choice.layoutId;
        }
        return store.currentId();
    }

    private String layoutName(String id) {
        GameLayout layout = store.getOrDefault(id);
        return layout.name;
    }

    /**
     * Shows the controls with this layout (switching from whatever was shown). {@code byPerson}: from the 🎮 button or
     * its menu, which counts as keeping them (no 15-second question) and is remembered for this game.
     *
     * @return whether they are showing now
     */
    private boolean turnControlsOn(String layoutId, boolean byPerson) {
        if (!policy.overlayAllowed || !policy.phoneInput) {
            if (byPerson) {
                tell(R.string.pocketpc_overlay_off_title, policy.notice != null ? policy.notice
                        : activity.getString(R.string.pocketpc_controls_blocked_by_pc));
            }
            return false;
        }
        GameLayout layout = store.getOrDefault(layoutId);
        if (layout.gamepad && "missing".equals(gamepadDriver)) {
            if (byPerson) {
                showGamepadDriverHelp(false);
            }
            return false;
        }
        if (isEditingControls()) {
            finishEditing();
        }
        host.cancelStreamTouches();
        if (layout.gamepad) {
            if (controls.isShown()) {
                controls.hide();
            }
            if (!host.isGamepadShown()) {
                host.showGamepad();
            }
        } else {
            if (host.isGamepadShown()) {
                host.hideGamepad();
            }
            controls.show(layout);
        }
        guard.releaseAll("controls: " + layout.id);
        guard.setIdleReleaseControllers(layout.gamepad);
        boolean wasShown = shownLayoutId != null;
        shownLayoutId = layout.id;
        SharedPreferences.Editor editor = PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_OVERLAY, true)
                .putBoolean(PREF_OVERLAY_STREAM_ACTIVE, started);
        if (byPerson) {
            editor.putBoolean(PREF_OVERLAY_CONFIRMED, true);
            dismissKeepDialog(); // tapping 🎮 is keeping them
            rememberShown(layout.id);
        }
        editor.commit();
        if (!wasShown) {
            restartLink(); // the PC notes that controls are on (for a crash on the phone's side)
        }
        updateControlsButton();
        placeQuickRow();
        if (layout.gamepad && "unknown".equals(gamepadDriver) && byPerson && linkPc == null) {
            android.widget.Toast.makeText(activity, R.string.pocketpc_controls_gamepad_unknown, android.widget.Toast.LENGTH_LONG).show();
        }
        return true;
    }

    /** The person hid the controls (🎮 or the exit menu); remembered for this game. */
    private void turnControlsOff(boolean byPerson) {
        hideControls();
        PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_OVERLAY, false)
                .commit();
        if (byPerson) {
            dismissKeepDialog();
            String layoutId = lastLayoutId;
            store.remember(appKey, false, layoutId);
            store.remember(foregroundKey, false, layoutId);
        }
    }

    /** The layout shown before the controls were hidden (remembered with "off", so they come back the same). */
    private String lastLayoutId;

    private void hideControls() {
        if (isEditingControls()) {
            finishEditing();
        }
        boolean wasShown = isOverlayShown();
        if (shownLayoutId != null) {
            lastLayoutId = shownLayoutId;
        }
        host.cancelStreamTouches();
        if (controls != null && controls.isShown()) {
            controls.hide();
        }
        if (host.isGamepadShown()) {
            host.hideGamepad();
        }
        shownLayoutId = null;
        guard.setIdleReleaseControllers(false);
        guard.releaseAll("controls off");
        PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_OVERLAY_STREAM_ACTIVE, false).commit();
        if (wasShown) {
            restartLink();
        }
        updateControlsButton();
        placeQuickRow(); // the controller's buttons are gone: room right of the keyboard again
    }

    /** Turned off for safety (the PC said no, or turned-on controls weren't kept): confirm again next time. */
    private void turnOverlayOff(String why) {
        hideControls();
        PreferenceManager.getDefaultSharedPreferences(activity).edit()
                .putBoolean(PREF_OVERLAY, false)
                .putBoolean(PREF_OVERLAY_CONFIRMED, false)
                .commit();
        dismissKeepDialog();
        if (why != null) {
            tell(R.string.pocketpc_overlay_off_title, why);
        }
    }

    /** This game (the stream's app, and the program in front on the PC) has the controls on with this layout. */
    private void rememberShown(String layoutId) {
        store.setCurrent(layoutId);
        store.remember(appKey, true, layoutId);
        store.remember(foregroundKey, true, layoutId);
    }

    private void editControls() {
        if (!isOverlayShown() && !turnControlsOn(currentLayoutId(), true)) {
            return;
        }
        if (host.isGamepadShown()) {
            host.editGamepad();
        } else {
            controls.startEditing();
        }
    }

    private void finishEditing() {
        if (controls != null && controls.isEditing()) {
            controls.finishEditing(true);
        }
        if (host.isEditingGamepad()) {
            host.finishEditingGamepad();
            onEditingLayout(false);
        }
    }

    /** 🎮 looks pressed while the controls show. */
    private void updateControlsButton() {
        if (controlsButton == null) {
            return;
        }
        GradientDrawable pill = new GradientDrawable();
        boolean on = isOverlayShown();
        pill.setColor(on ? 0xCC1E5A78 : 0x99000000);
        pill.setCornerRadius(16 * density);
        pill.setStroke((int) density, on ? 0xFF4FC3F7 : 0x66FFFFFF);
        controlsButton.setBackground(pill);
    }

    /**
     * The program in front on the PC changed (a game started, the person switched windows). If the controls were
     * remembered for it, they come back (or go away) with its layout; for a program with nothing remembered they stay
     * as they are.
     */
    private void onForegroundApp(String process) {
        String key = process == null || process.isEmpty() ? null : ControlsMemory.foregroundKey(moonlightUuid, process);
        if (key == null || key.equals(foregroundKey)) {
            return;
        }
        foregroundKey = key;
        ControlsMemory.Choice choice = store.remembered(key);
        if (choice == null || isEditingControls()) {
            return;
        }
        if (!choice.on) {
            if (isOverlayShown()) {
                LimeLog.info("PocketPC: controls off for " + process + " (remembered)");
                hideControls();
                PreferenceManager.getDefaultSharedPreferences(activity).edit().putBoolean(PREF_OVERLAY, false).apply();
            }
            return;
        }
        if (autoShowSuppressed) {
            return; // the last stream with controls didn't end normally: only the 🎮 button brings them back
        }
        String layoutId = store.exists(choice.layoutId) ? choice.layoutId : store.currentId();
        if (isOverlayShown() && layoutId.equals(shownLayoutId)) {
            return;
        }
        LimeLog.info("PocketPC: controls on for " + process + " (remembered): " + layoutId);
        if (turnControlsOn(layoutId, false)
                && !PreferenceManager.getDefaultSharedPreferences(activity).getBoolean(PREF_OVERLAY_CONFIRMED, false)
                && keepDialog == null) {
            askToKeepOverlay();
        }
    }

    /**
     * The Gamepad layout needs a virtual gamepad driver on the PC. {@code shownAnyway}: the Xbox-style controller is
     * showing (it reaches nothing there), so offer a layout that works without the driver.
     */
    private void showGamepadDriverHelp(boolean shownAnyway) {
        if (activity.isFinishing()) {
            return;
        }
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_stream_no_gamepad_driver_title)
                .setMessage(R.string.pocketpc_controls_gamepad_driver_help)
                .setPositiveButton(R.string.pocketpc_controls_use_fps, (d, w) -> turnControlsOn(GamePresets.FPS, true))
                .setNeutralButton(R.string.pocketpc_controls_use_roblox, (d, w) -> turnControlsOn(GamePresets.ROBLOX, true))
                .setNegativeButton(shownAnyway ? R.string.pocketpc_controls_keep_gamepad : android.R.string.cancel, null)
                .show();
    }

    /** What the layout menus do here. */
    private final class MenuActions implements ControlsMenu.Actions {
        @Override
        public boolean isShown() {
            return isOverlayShown();
        }

        @Override
        public String currentLayoutId() {
            return StreamSafety.this.currentLayoutId();
        }

        @Override
        public void use(String layoutId) {
            turnControlsOn(layoutId, true);
        }

        @Override
        public void edit(String layoutId) {
            if (turnControlsOn(layoutId, true)) {
                editControls();
            }
        }

        @Override
        public void layoutChanged(String layoutId) {
            // Reset, deleted or imported over: what is showing follows.
            if (shownLayoutId != null && shownLayoutId.equals(layoutId)) {
                turnControlsOn(store.exists(layoutId) ? layoutId : store.currentId(), true);
            }
        }

        @Override
        public float opacity() {
            GameLayout layout = store.getOrDefault(currentLayoutId());
            if (layout.gamepad) {
                return PreferenceManager.getDefaultSharedPreferences(activity).getInt(PREF_GAMEPAD_OPACITY, 90) / 100f;
            }
            return layout.opacity;
        }

        @Override
        public void previewOpacity(float opacity) {
            GameLayout layout = store.getOrDefault(currentLayoutId());
            if (layout.gamepad) {
                host.setGamepadOpacity(Math.round(opacity * 100));
            } else if (controls.isShown()) {
                controls.setOpacity(opacity);
            }
        }

        @Override
        public void keepOpacity(float opacity) {
            GameLayout layout = store.getOrDefault(currentLayoutId());
            if (layout.gamepad) {
                PreferenceManager.getDefaultSharedPreferences(activity).edit()
                        .putInt(PREF_GAMEPAD_OPACITY, Math.round(opacity * 100)).apply();
                host.setGamepadOpacity(Math.round(opacity * 100));
            } else {
                layout.opacity = opacity;
                store.save(layout);
                if (controls.isShown()) {
                    controls.setOpacity(opacity);
                }
            }
        }

        @Override
        public boolean gamepadMissing() {
            return "missing".equals(gamepadDriver);
        }

        @Override
        public void showGamepadHelp() {
            showGamepadDriverHelp(false);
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
                        notKept(null);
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
            notKept(activity.getString(R.string.pocketpc_overlay_off_not_kept));
            return;
        }
        if (keepDialog != null && keepDialog.isShowing()) {
            keepDialog.setMessage(keepMessage(countdown.secondsLeft(now)));
        }
    }

    /** Controls that appeared by themselves weren't kept: off, and off for this game next time too. */
    private void notKept(String why) {
        String layoutId = shownLayoutId;
        turnOverlayOff(why);
        store.remember(appKey, false, layoutId);
        store.remember(foregroundKey, false, layoutId);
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
            onGamepadDriver(input.optString("gamepadDriver", "unknown"));
        }
        policy = newPolicy;
        cachePolicy(newPolicy);
        guard.setIdleReleaseMillis(newPolicy.idleReleaseMillis());
        guard.setPaused(InputGuard.PAUSE_LOCAL_INPUT, newPolicy.pauseForLocalInput());
        guard.setPaused(InputGuard.PAUSE_BLOCKED, !newPolicy.phoneInput);

        if ((!newPolicy.overlayAllowed || !newPolicy.phoneInput) && isOverlayShown()) {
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

    /**
     * The PC's virtual gamepad driver (ViGEmBus): without it the Xbox-style controller reaches nothing there. Said once
     * per stream while it shows, with layouts that need no driver.
     */
    private void onGamepadDriver(String state) {
        gamepadDriver = state == null ? "unknown" : state;
        if ("missing".equals(gamepadDriver) && host.isGamepadShown() && !gamepadDriverWarned) {
            gamepadDriverWarned = true;
            showGamepadDriverHelp(true);
        }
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
        if (lockButton != null && lockButton.getVisibility() != View.VISIBLE) {
            lockButton.setVisibility(View.VISIBLE); // the row is placed again by the layout listener
            brightnessButton.setVisibility(View.VISIBLE);
        }
        linkWanted = true;
        final boolean overlay = isOverlayShown();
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
                LiveStream stream = client.openLive(true, overlay, cleanSdr);
                setNeedsUnlock(false);
                liveStream = stream;
                linkClient = client;
                wait = RECONNECT_MIN_MS;
                try {
                    LiveEvent event;
                    while (linkWanted && (event = stream.next()) != null) {
                        JSONObject input = null;
                        JSONObject textFocus = null;
                        JSONObject foreground = null;
                        boolean relevant = false;
                        if (LiveEvent.SNAPSHOT.equals(event.name)) {
                            input = event.sections().optJSONObject("input");
                            // Not the text focus: (re)connecting mustn't pop the keyboard open; only a change does.
                            // The program in front does count: the game may already be running.
                            foreground = event.sections().optJSONObject(FOREGROUND_SECTION);
                            relevant = true;
                        } else if (LiveEvent.STATE.equals(event.name) && TEXT_FOCUS_SECTION.equals(event.section())) {
                            textFocus = event.value();
                        } else if (LiveEvent.STATE.equals(event.name) && FOREGROUND_SECTION.equals(event.section())) {
                            foreground = event.value();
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
                        if (foreground != null) {
                            final String process = foreground.optString("app", "");
                            main.post(() -> {
                                if (linkWanted) {
                                    onForegroundApp(process);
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
