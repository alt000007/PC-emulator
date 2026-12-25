package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.res.Configuration;
import android.graphics.Color;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.HapticFeedbackConstants;
import android.view.MotionEvent;
import android.view.View;
import android.view.inputmethod.InputMethodManager;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.SeekBar;
import android.widget.TextView;
import android.widget.Toast;
import android.widget.ToggleButton;

import com.limelight.LimeLog;
import com.limelight.R;
import com.limelight.utils.UiHelper;
import com.pocketpc.core.ClickMode;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;
import com.pocketpc.core.PadInput;
import com.pocketpc.core.PairedPc;
import com.pocketpc.core.PcKeys;
import com.pocketpc.core.ScrollEngine;
import com.pocketpc.core.ScrollHold;
import com.pocketpc.core.StickyModifiers;
import com.pocketpc.core.TouchpadConnection;
import com.pocketpc.core.TouchpadGestures;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.security.GeneralSecurityException;
import java.text.SimpleDateFormat;
import java.util.ArrayDeque;
import java.util.Date;
import java.util.Locale;

/**
 * The touchpad: the phone as the PC's mouse and keyboard, through PocketPC on the PC (not the stream). Works on the
 * home network and through Tailscale, like the Remote tab.
 * <p>
 * The top line is the live indicator the PC keeps up to date: connected, input reaching the PC, or blocked and why
 * (an administrator window, a Windows security screen, someone using the PC's own mouse, phone input switched off,
 * safe mode). Opening the touchpad is a risky action: the PC wants a recent passkey unlock first.
 * <p>
 * Nothing stays pressed: leaving the screen, losing the connection or a block lets go of every button, here and on the
 * PC (which also lets go by itself when it stops hearing from the phone).
 */
public class TouchpadActivity extends Activity {
    private static final String EXTRA_PC = "pocketpc.touchpad.pc";
    private static final String PREFS = ControlSettings.PREFS;
    private static final String KEY_SPEED = "speed";
    private static final String KEY_ACCELERATION = "acceleration";
    private static final String KEY_ABSOLUTE = "absolute";
    private static final String KEY_LONG_PRESS = "long_press_right_click";
    private static final String KEY_DEBUG = "debug_trace";
    private static final int REQUEST_UNLOCK = 7401;
    private static final int REQUEST_FRESH = 7402;
    private static final int COLOR_OK = Color.rgb(46, 160, 67);
    private static final int COLOR_WAIT = Color.rgb(210, 150, 0);
    private static final int COLOR_ERROR = Color.rgb(200, 60, 50);
    private static final int TRACE_LINES = 8;

    private static final long SENT_MS = 1100;

    public static Intent intent(Context context, String pcId) {
        return new Intent(context, TouchpadActivity.class).putExtra(EXTRA_PC, pcId);
    }

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final TouchpadGestures.Settings settings = new TouchpadGestures.Settings();
    private final ArrayDeque<String> traceLines = new ArrayDeque<>();
    private final SimpleDateFormat clock = new SimpleDateFormat("HH:mm:ss.SSS", Locale.ROOT);
    private TouchpadGestures gestures;
    private PadInput input;
    private final PadInput.Settings padSettings = new PadInput.Settings();
    /** Scrolling, shortcuts, left-handed use and the rest shared with the stream. */
    private ControlSettings control;
    /** The shortcuts panel, with the sticky Ctrl, Shift, Alt and Win. */
    private ControlPanel panel;
    private RemoteTools tools;
    private TextBar textBar;
    /** Whether the screen is laid out sideways (the pad on the left, the buttons on the right); null before the first. */
    private Boolean wideShape;
    /** The R button: the next tap on the pad (or every tap, sticky) is a right click. */
    private ClickMode clickMode;
    private boolean debug;

    /** Bumped whenever the connection should stop (screen hidden, settings changed); stale threads check it. */
    private volatile int generation;
    private volatile TouchpadConnection touchpad;
    private volatile CompanionClient client;
    private Thread connectThread;

    private PairedPc pc;
    private String host;
    private boolean elevated;
    private boolean unlockShowing;
    private boolean unlockDeclined;
    private boolean freshShowing;
    /** The person cancelled the passkey confirmation for the touchpad: show a button instead of asking again. */
    private boolean freshDeclined;
    /** A risky command (run as administrator) to send once the passkey confirmed it. */
    private Runnable afterFresh;
    private Runnable whenConnected;
    private boolean holdChanging;
    private boolean keyboardOpen;
    private Networks.Meter dataMeter;
    /** 🔒 Lock and ☀ brightness beside the keyboard button, over this screen's connection. */
    private QuickControls quick;

    private TextView dot;
    private TextView status;
    private TextView network;
    private Button fix;
    private TouchpadView pad;
    private ToggleButton hold;
    private TextView trace;
    private TextView sent;
    private final Runnable hideSent = () -> sent.setVisibility(View.GONE);

    private final Runnable networkRefresh = new Runnable() {
        @Override
        public void run() {
            showNetwork();
            ui.postDelayed(this, 1000);
        }
    };

    /** The gesture engine's output: straight to the open connection (dropped while there is none). */
    private final TouchpadGestures.Output output = new TouchpadGestures.Output() {
        @Override
        public void move(int dx, int dy) {
            TouchpadConnection t = touchpad;
            if (t != null) {
                t.move(dx, dy);
            }
        }

        @Override
        public void moveTo(double x, double y) {
            TouchpadConnection t = touchpad;
            if (t != null) {
                t.moveTo(x, y);
            }
        }

        @Override
        public void click(TouchpadConnection.Button button, int count) {
            TouchpadConnection t = touchpad;
            if (t != null) {
                StickyModifiers.Active with = panel.sticky().take();
                t.click(button, count, with);
                showClick(with);
            }
            control.tick(pad);
            traceLocal("click " + button.name().toLowerCase(Locale.ROOT) + (count > 1 ? " ×" + count : ""));
        }

        @Override
        public void button(TouchpadConnection.Button button, boolean down) {
            TouchpadConnection t = touchpad;
            if (t != null) {
                sendButton(t, button, down);
            }
            traceLocal(button.name().toLowerCase(Locale.ROOT) + (down ? " down" : " up"));
        }

        @Override
        public void scroll(int vertical, int horizontal) {
            sendScroll(vertical, horizontal);
        }

        @Override
        public void feedback() {
            if (control.haptic) {
                pad.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS);
            }
        }

        @Override
        public void holdChanged(boolean held) {
            setHoldChecked(held);
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        UiHelper.setLocale(this);
        setContentView(R.layout.activity_pocketpc_touchpad);
        UiHelper.notifyNewRootView(this);

        dot = findViewById(R.id.pocketpcTouchpadDot);
        status = findViewById(R.id.pocketpcTouchpadStatus);
        network = findViewById(R.id.pocketpcTouchpadNetwork);
        fix = findViewById(R.id.pocketpcTouchpadFix);
        pad = findViewById(R.id.pocketpcTouchpadPad);
        hold = findViewById(R.id.pocketpcTouchpadHold);
        trace = findViewById(R.id.pocketpcTouchpadTrace);

        sent = findViewById(R.id.pocketpcTouchpadSent);

        control = new ControlSettings(this);
        loadSettings();
        gestures = new TouchpadGestures(output, settings, getResources().getDisplayMetrics().density);
        clickMode = new ClickMode(StreamSafety.rightClickStyle(this));
        gestures.setClickMode(clickMode);
        new RightClickButton(this, findViewById(R.id.pocketpcTouchpadRightClick), clickMode, false);
        gestures.setScroller(new ScrollEngine(this::sendScroll, control.scroll));
        input = new PadInput(gestures, new ScrollEngine(this::sendScroll, control.scroll), padSettings,
                getResources().getDisplayMetrics().density);
        pad.setInput(input);
        pad.setKeys(new TouchpadView.Keys() {
            @Override
            public void text(String text) {
                typeText(text);
                traceLocal("type " + text.length() + " character(s)");
            }

            @Override
            public void key(String name) {
                sendKey(name);
            }
        });
        pad.setTouchListener((what, uptime) -> {
            if (debug) {
                long wall = System.currentTimeMillis() - (SystemClock.uptimeMillis() - uptime);
                addTrace(clock.format(new Date(wall)) + " touch " + what);
            }
        });

        bindMouseButton(findViewById(R.id.pocketpcTouchpadLeft), TouchpadConnection.Button.LEFT);
        bindMouseButton(findViewById(R.id.pocketpcTouchpadMiddle), TouchpadConnection.Button.MIDDLE);
        bindMouseButton(findViewById(R.id.pocketpcTouchpadRight), TouchpadConnection.Button.RIGHT);
        hold.setOnCheckedChangeListener((button, checked) -> {
            if (!holdChanging) {
                gestures.setHold(checked);
            }
        });
        findViewById(R.id.pocketpcTouchpadKeyboard).setOnClickListener(v -> toggleKeyboard());
        RemoteTools.Link link = new RemoteTools.Link() {
            @Override
            public CompanionClient client() {
                return client;
            }

            @Override
            public String pcId() {
                return pc != null ? pc.pcId : null;
            }

            @Override
            public String pcName() {
                return pc != null ? pc.name : "";
            }

            @Override
            public void needsUnlock() {
                askToUnlock();
            }

            @Override
            public void needsFreshUnlock(String risk, Runnable retry) {
                askFreshUnlock(risk, retry);
            }
        };
        quick = new QuickControls(this, link);
        tools = new RemoteTools(this, link);
        buildPanel();
        buildTextBar();
        ToggleButton scrollMode = findViewById(R.id.pocketpcTouchpadScrollMode);
        scrollMode.setOnCheckedChangeListener((button, checked) -> {
            control.tick(button);
            gestures.setScrollMode(checked);
            showHint();
        });
        ToggleButton precision = findViewById(R.id.pocketpcTouchpadPrecision);
        precision.setOnCheckedChangeListener((button, checked) -> {
            control.tick(button);
            settings.precision = checked;
        });
        findViewById(R.id.pocketpcTouchpadPanelButton).setOnClickListener(v -> {
            control.tick(v);
            panel.toggle();
        });
        findViewById(R.id.pocketpcTouchpadText).setOnClickListener(v -> {
            control.tick(v);
            textBar.open();
        });
        findViewById(R.id.pocketpcTouchpadLock).setOnClickListener(v -> quick.lock(v));
        findViewById(R.id.pocketpcTouchpadBrightness).setOnClickListener(v -> quick.showBrightness());
        findViewById(R.id.pocketpcTouchpadSettings).setOnClickListener(v -> showSettings());
        trace.setVisibility(debug ? View.VISIBLE : View.GONE);
        applyControlSettings();
    }

    /** The phone turned, or the window changed size (split screen): the screen isn't recreated, so the connection stays. */
    @Override
    public void onConfigurationChanged(Configuration newConfig) {
        super.onConfigurationChanged(newConfig);
        applyShape(newConfig);
    }

    /**
     * Upright: the pad on top, the buttons under it (as in the layout file). Sideways: the pad on the left and the
     * buttons on the right (about 45 % of the width, as wide as the upright screen on a phone), with the Left / Middle /
     * Right buttons growing to fill the height, so the pad keeps nearly the whole height instead of a thin strip.
     * Left-handed, the buttons are on the left. While the shortcuts panel is open it takes the place of the rows under
     * the mouse buttons, and upright the lower half. Changing shape lets go of anything held first (a drag, Hold), like the stream does when the phone turns.
     */
    private void applyShape(Configuration config) {
        boolean wide = config.screenWidthDp > config.screenHeightDp;
        if (wideShape != null && wideShape == wide) {
            return;
        }
        if (wideShape != null && input != null) {
            input.reset(); // nothing stays held across a turn
        }
        wideShape = wide;
        layOut();
    }

    private void layOut() {
        boolean wide = wideShape != null && wideShape;
        boolean open = panel.isOpen();
        float density = getResources().getDisplayMetrics().density;
        int gap = (int) (8 * density);
        LinearLayout body = findViewById(R.id.pocketpcTouchpadBody);
        View padFrame = findViewById(R.id.pocketpcTouchpadPadFrame);
        View buttons = findViewById(R.id.pocketpcTouchpadPanel);
        View mouseRow = findViewById(R.id.pocketpcTouchpadMouseRow);
        body.setOrientation(wide ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);

        // The buttons first: on the left for the left hand, or above the pad when chosen so.
        boolean buttonsFirst = wide ? control.leftHanded : control.otherSide;
        if ((body.getChildAt(0) == buttons) != buttonsFirst) {
            body.removeView(buttons);
            body.addView(buttons, buttonsFirst ? 0 : 1);
        }

        LinearLayout.LayoutParams padParams = (LinearLayout.LayoutParams) padFrame.getLayoutParams();
        LinearLayout.LayoutParams panelParams = (LinearLayout.LayoutParams) buttons.getLayoutParams();
        LinearLayout.LayoutParams rowParams = (LinearLayout.LayoutParams) mouseRow.getLayoutParams();
        if (wide) {
            padParams.width = 0;
            padParams.height = LinearLayout.LayoutParams.MATCH_PARENT;
            padParams.weight = 55;
            panelParams.width = 0;
            panelParams.height = LinearLayout.LayoutParams.MATCH_PARENT;
            panelParams.weight = 45;
            panelParams.leftMargin = buttonsFirst ? 0 : gap;
            panelParams.rightMargin = buttonsFirst ? gap : 0;
            panelParams.topMargin = gap;
            rowParams.height = open ? (int) (64 * density) : 0;
            rowParams.weight = open ? 0 : 1; // the mouse buttons take the panel's free height
            rowParams.topMargin = 0;
        } else {
            padParams.width = LinearLayout.LayoutParams.MATCH_PARENT;
            padParams.height = 0;
            padParams.weight = 1;
            panelParams.width = LinearLayout.LayoutParams.MATCH_PARENT;
            panelParams.height = open ? 0 : LinearLayout.LayoutParams.WRAP_CONTENT;
            panelParams.weight = open ? 1.2f : 0;
            panelParams.leftMargin = 0;
            panelParams.rightMargin = 0;
            panelParams.topMargin = 0;
            rowParams.height = (int) (64 * density * (open ? 1 : control.scale()));
            rowParams.weight = 0;
            rowParams.topMargin = gap;
        }
        padParams.topMargin = gap;
        // At least as tall as upright, so the buttons stay easy to hit on a short window.
        mouseRow.setMinimumHeight((int) (64 * density));
        padFrame.setLayoutParams(padParams);
        buttons.setLayoutParams(panelParams);
        mouseRow.setLayoutParams(rowParams);
        findViewById(R.id.pocketpcTouchpadMore).setVisibility(open ? View.GONE : View.VISIBLE);
    }

    @Override
    protected void onStart() {
        super.onStart();
        String pcId = getIntent().getStringExtra(EXTRA_PC);
        pc = pcId != null ? PairedPcStore.findById(this, pcId) : null;
        if (pc == null) {
            finish();
            return;
        }
        setTitle(getString(R.string.pocketpc_touchpad_title_pc, pc.name));
        clickMode.setStyle(StreamSafety.rightClickStyle(this)); // Settings may have changed it meanwhile
        dataMeter = new Networks.Meter();
        setControlsEnabled(false);
        if (AppLock.isLocked()) {
            showState(COLOR_WAIT, getString(R.string.pocketpc_remote_locked), null, null);
            return; // the app's lock screen opens over this one; this screen connects once it's unlocked
        }
        connect();
    }

    /** Another app, a dialog over the screen, the screen going off: Ctrl, Shift, Alt and Win go off. */
    @Override
    protected void onPause() {
        super.onPause();
        panel.letGo();
        input.reset();
    }

    @Override
    protected void onStop() {
        super.onStop();
        disconnect();
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQUEST_UNLOCK) {
            unlockShowing = false;
            unlockDeclined = resultCode != RESULT_OK;
        } else if (requestCode == REQUEST_FRESH) {
            freshShowing = false;
            Runnable retry = afterFresh;
            afterFresh = null;
            if (resultCode == RESULT_OK) {
                freshDeclined = false;
                // The unlock screen covered this one, so the touchpad is reconnecting; send right after.
                whenConnected = retry;
            } else if (retry == null) {
                freshDeclined = true; // the touchpad itself wasn't confirmed: nothing is sent to the PC
            } else {
                Toast.makeText(this, R.string.pocketpc_remote_passkey_declined, Toast.LENGTH_SHORT).show();
            }
        }
    }

    // ---- Connection ----

    private void connect() {
        final int gen = ++generation;
        final PairedPc target = pc;
        showState(COLOR_WAIT, getString(R.string.pocketpc_remote_connecting, target.name), null, null);
        pad.setHint(getString(R.string.pocketpc_touchpad_hint_connecting));
        connectThread = new Thread(() -> runConnection(gen, target), "PocketPC-touchpad-connect");
        connectThread.start();
    }

    private void disconnect() {
        generation++;
        ui.removeCallbacks(networkRefresh);
        input.reset(); // a waiting click is sent and held buttons are let go, before the connection closes
        panel.letGo();
        clickMode.reset(); // the screen left (or the connection closes): taps are left clicks again
        TouchpadConnection t = touchpad;
        touchpad = null;
        if (t != null) {
            // Closing sends what's queued and writes to the network, which Android forbids on the UI thread.
            new Thread(t::close, "PocketPC-touchpad-close").start();
        }
        if (connectThread != null) {
            connectThread.interrupt();
            connectThread = null;
        }
        client = null;
        hideKeyboard();
        if (quick != null) {
            quick.dismiss();
        }
        tools.dismiss();
        setControlsEnabled(false);
    }

    private boolean isCurrent(int gen) {
        return gen == generation;
    }

    /** Waits for one touchpad connection to end. */
    private static final class Ended {
        private boolean ended;
        private String reason;

        synchronized void signal(String why) {
            ended = true;
            reason = why;
            notifyAll();
        }

        synchronized String await() throws InterruptedException {
            while (!ended) {
                wait();
            }
            return reason;
        }
    }

    /** Runs on its own thread until the screen is hidden, or the PC needs something from the person. */
    private void runConnection(int gen, PairedPc target) {
        long backoffMs = 1000;
        boolean retriedSilently = false;
        while (isCurrent(gen)) {
            long retryInMs = backoffMs;
            PairedPc stored = PairedPcStore.findById(this, target.pcId);
            PairedPc current = stored != null ? stored : target;
            try {
                CompanionClient c = CompanionClient.connectFirstReachable(
                        DeviceIdentity.get(), current.hostsToTry(Networks.mayBeHome(this)), current.port, current.serverFingerprint);
                PairedPc preferred = current.withPreferredHost(c.host());
                if (!preferred.hosts.equals(current.hosts)) {
                    PairedPcStore.save(this, preferred);
                }
                try {
                    Sessions.ensure(c, current);
                } catch (PasskeyStore.NeedsUserException | PasskeyStore.LostException e) {
                    post(gen, this::askToUnlock);
                    return;
                }

                Ended ended = new Ended();
                TouchpadConnection t = c.openTouchpad(listener(gen, ended), debug);
                if (!isCurrent(gen)) {
                    t.close();
                    return;
                }
                t.setDataSaver(Networks.saverActive(this));
                client = c;
                touchpad = t;
                retriedSilently = false;
                backoffMs = 1000;
                final String connectedHost = c.host();
                post(gen, () -> onConnected(connectedHost));

                String reason = ended.await();
                touchpad = null;
                if (!isCurrent(gen)) {
                    return;
                }
                post(gen, this::onConnectionEnded);
                if ("session_expired".equals(reason)) {
                    // The app locked, the session ran out, or the PC reset this phone's passkey.
                    Sessions.forget(target.pcId);
                    if (!retriedSilently) {
                        retriedSilently = true;
                        continue;
                    }
                    post(gen, this::askToUnlock);
                    return;
                }
                LimeLog.info("PocketPC touchpad: connection to " + target.name + " ended: " + reason);
                post(gen, () -> showState(COLOR_WAIT, getString(R.string.pocketpc_touchpad_reconnecting, target.name), null, null));
                retryInMs = 500;
            } catch (CompanionException e) {
                if (e.isNotPaired()) {
                    post(gen, () -> showState(COLOR_ERROR, getString(R.string.pocketpc_error_not_paired), null, null));
                    return;
                }
                if (e.needsFreshUnlock()) {
                    final String risk = e.detail;
                    post(gen, () -> askFreshUnlock(risk, null));
                    return;
                }
                if (e.needsUnlock() || e.needsPasskey()) {
                    Sessions.forget(target.pcId);
                    if (e.needsUnlock() && !retriedSilently) {
                        retriedSilently = true;
                        continue;
                    }
                    post(gen, this::askToUnlock);
                    return;
                }
                if (e.isRemoteNotAllowed()) {
                    post(gen, () -> showState(COLOR_ERROR, getString(R.string.pocketpc_remote_not_allowed), null, null));
                    retryInMs = 30000;
                } else if ("not_supported".equals(e.error) || e.isRemoteUnsupported()) {
                    post(gen, () -> showState(COLOR_ERROR, getString(R.string.pocketpc_touchpad_update_pc, target.name), null, null));
                    return;
                } else {
                    post(gen, () -> showState(COLOR_ERROR, getString(R.string.pocketpc_remote_error, e.error), null, null));
                }
            } catch (IOException e) {
                if (!isCurrent(gen)) {
                    return;
                }
                LimeLog.info("PocketPC touchpad: can't reach " + target.name + ": " + e.getMessage());
                post(gen, () -> showState(COLOR_ERROR, getString(R.string.pocketpc_remote_unreachable, target.name), null, null));
            } catch (GeneralSecurityException e) {
                post(gen, () -> showState(COLOR_ERROR, getString(R.string.pocketpc_error_keystore, e.getMessage()), null, null));
                return;
            } catch (InterruptedException e) {
                return; // the screen was hidden
            } finally {
                touchpad = null;
                client = null;
            }

            try {
                Thread.sleep(retryInMs);
            } catch (InterruptedException e) {
                return;
            }
            backoffMs = Math.min(backoffMs * 2, 15000);
        }
    }

    private TouchpadConnection.Listener listener(int gen, Ended ended) {
        return new TouchpadConnection.Listener() {
            @Override
            public void onHello(int screenWidth, int screenHeight, boolean pcElevated) {
                post(gen, () -> elevated = pcElevated);
            }

            @Override
            public void onStatus(boolean reaching, String reason, String window, long injected) {
                post(gen, () -> showInputState(reaching, reason, window));
            }

            @Override
            public void onApp(String app, String name) {
                post(gen, () -> panel.setApp(app, name));
            }

            @Override
            public void onTrace(JSONObject message) {
                post(gen, () -> addPcTrace(message));
            }

            @Override
            public void onError(String error, String detail) {
                post(gen, () -> onPcError(error, detail));
            }

            @Override
            public void onReleased(String why) {
                post(gen, () -> onPcReleased(why));
            }

            @Override
            public void onClosed(String reason) {
                ended.signal(reason);
            }
        };
    }

    /** Runs on the UI thread, unless the connection it belongs to was replaced or stopped meanwhile. */
    private void post(int gen, Runnable action) {
        ui.post(() -> {
            if (isCurrent(gen) && !isFinishing()) {
                action.run();
            }
        });
    }

    private void onConnected(String connectedHost) {
        host = connectedHost;
        unlockDeclined = false;
        freshDeclined = false;
        setControlsEnabled(true);
        showState(COLOR_WAIT, getString(R.string.pocketpc_touchpad_connected_waiting), null, null);
        showHint();
        if (control.pointerSize > 0) {
            tools.setPointerSize(control.pointerSize);
        }
        ui.removeCallbacks(networkRefresh);
        ui.post(networkRefresh);
        Runnable confirmed = whenConnected;
        whenConnected = null;
        if (confirmed != null) {
            confirmed.run();
        }
    }

    private void onConnectionEnded() {
        input.reset(); // the PC let go of everything when the connection ended; nothing is held here either
        panel.letGo();
        clickMode.reset(); // the connection dropped: back to left click
        setControlsEnabled(false);
        ui.removeCallbacks(networkRefresh);
        network.setVisibility(View.GONE);
    }

    // ---- What the PC says ----

    /** The live indicator: input reaching the PC, or blocked and why. */
    private void showInputState(boolean reaching, String reason, String window) {
        if (reaching) {
            showState(COLOR_OK, getString(R.string.pocketpc_touchpad_reaching), null, null);
            showHint();
            return;
        }
        // The PC let go of whatever it held for this phone: keep this side in step (no button stays "down" here).
        input.reset();
        String text;
        int color = COLOR_ERROR;
        String fixLabel = null;
        Runnable fixAction = null;
        if ("admin_window".equals(reason)) {
            text = getString(R.string.pocketpc_touchpad_blocked_admin,
                    window != null && !window.isEmpty() ? window : getString(R.string.pocketpc_touchpad_window_unknown));
            if (!elevated) {
                fixLabel = getString(R.string.pocketpc_touchpad_admin_offer);
                fixAction = this::offerAdminMode;
            }
        } else if ("secure_desktop".equals(reason)) {
            text = getString(R.string.pocketpc_touchpad_blocked_secure);
        } else if ("local_input".equals(reason)) {
            text = getString(R.string.pocketpc_touchpad_blocked_local);
            color = COLOR_WAIT;
        } else if ("phone_input_off".equals(reason)) {
            text = getString(R.string.pocketpc_touchpad_blocked_off);
        } else if ("safe_mode".equals(reason)) {
            text = getString(R.string.pocketpc_touchpad_blocked_safe_mode);
        } else {
            text = getString(R.string.pocketpc_touchpad_blocked_other, reason != null ? reason : "?");
        }
        showState(color, text, fixLabel, fixAction);
        pad.setHint(text);
    }

    private void onPcError(String error, String detail) {
        if ("ctrl_alt_del".equals(error)) {
            explainCtrlAltDel();
            return;
        }
        String text = detail != null && !detail.isEmpty() ? error + ": " + detail : error;
        addTrace("PC refused: " + text);
        Toast.makeText(this, getString(R.string.pocketpc_touchpad_pc_refused, text), Toast.LENGTH_SHORT).show();
    }

    private void onPcReleased(String why) {
        if ("asked".equals(why)) {
            return; // this phone did
        }
        input.reset();
        addTrace("PC let go of held buttons: " + why);
        Toast.makeText(this, R.string.pocketpc_touchpad_released, Toast.LENGTH_SHORT).show();
    }

    // ---- Passkey ----

    private void askToUnlock() {
        setControlsEnabled(false);
        if (AppLock.isLocked()) {
            showState(COLOR_WAIT, getString(R.string.pocketpc_remote_locked), null, null);
            return;
        }
        showState(COLOR_WAIT, getString(R.string.pocketpc_touchpad_needs_unlock), getString(R.string.pocketpc_unlock_button), () -> {
            unlockDeclined = false;
            askToUnlock();
        });
        pad.setHint(getString(R.string.pocketpc_touchpad_needs_unlock));
        if (unlockShowing || unlockDeclined) {
            return;
        }
        unlockShowing = true;
        startActivityForResult(UnlockActivity.forPc(this, pc.pcId), REQUEST_UNLOCK);
    }

    /**
     * The PC wants the passkey right before a risky action: the touchpad itself ({@code retry} null), or running as
     * administrator. A cancelled confirmation sends nothing.
     */
    private void askFreshUnlock(String risk, Runnable retry) {
        setControlsEnabled(touchpad != null);
        if (retry == null) {
            showState(COLOR_WAIT, getString(R.string.pocketpc_touchpad_needs_confirm),
                    getString(R.string.pocketpc_touchpad_confirm), () -> {
                        freshDeclined = false;
                        askFreshUnlock(risk, null);
                    });
            pad.setHint(getString(R.string.pocketpc_touchpad_needs_confirm));
            if (freshDeclined) {
                return;
            }
        }
        if (freshShowing) {
            return;
        }
        freshShowing = true;
        afterFresh = retry;
        startActivityForResult(UnlockActivity.fresh(this, pc.pcId, risk), REQUEST_FRESH);
    }

    // ---- Run as administrator ----

    private void offerAdminMode() {
        new AlertDialog.Builder(this)
                .setTitle(R.string.pocketpc_touchpad_admin_title)
                .setMessage(R.string.pocketpc_touchpad_admin_message)
                .setPositiveButton(R.string.pocketpc_touchpad_admin_go, (d, which) -> sendAdminMode())
                .setNegativeButton(R.string.pocketpc_unlock_cancel, null)
                .show();
    }

    private void sendAdminMode() {
        final CompanionClient c = client;
        final int gen = generation;
        if (c == null) {
            Toast.makeText(this, R.string.pocketpc_touchpad_not_connected, Toast.LENGTH_SHORT).show();
            return;
        }
        Sessions.apply(c, pc.pcId); // a fresh unlock may have just renewed the session
        new Thread(() -> {
            try {
                JSONObject args = new JSONObject();
                args.put("enabled", true);
                JSONObject reply = c.remoteCommand("input.adminMode", args);
                boolean restart = reply != null && reply.optBoolean("restart");
                post(gen, () -> Toast.makeText(this, restart ? R.string.pocketpc_touchpad_admin_sent
                        : R.string.pocketpc_touchpad_admin_already, Toast.LENGTH_LONG).show());
            } catch (CompanionException e) {
                if (e.needsFreshUnlock()) {
                    final String risk = e.detail;
                    post(gen, () -> askFreshUnlock(risk, this::sendAdminMode));
                } else if (e.needsUnlock() || e.needsPasskey()) {
                    Sessions.forget(pc.pcId);
                    post(gen, this::askToUnlock);
                } else if ("admin_mode_unsafe_location".equals(e.error)) {
                    final String why = e.detail;
                    post(gen, () -> new AlertDialog.Builder(this)
                            .setTitle(R.string.pocketpc_touchpad_admin_title)
                            .setMessage(getString(R.string.pocketpc_safety_admin_blocked, why == null ? "" : why))
                            .setPositiveButton(android.R.string.ok, null)
                            .show());
                } else {
                    post(gen, () -> Toast.makeText(this, getString(R.string.pocketpc_remote_error, e.error), Toast.LENGTH_LONG).show());
                }
            } catch (IOException | JSONException e) {
                post(gen, () -> Toast.makeText(this, getString(R.string.pocketpc_remote_unreachable, pc.name), Toast.LENGTH_LONG).show());
            }
        }, "PocketPC-admin-mode").start();
    }

    // ---- Controls ----

    /** Left / Middle / Right press and let go like real mouse buttons: hold one and move a finger on the pad to drag. */
    private void bindMouseButton(Button view, TouchpadConnection.Button which) {
        view.setOnTouchListener((v, event) -> {
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN: {
                    TouchpadConnection t = touchpad;
                    if (t != null) {
                        sendButton(t, which, true);
                    }
                    traceLocal(which.name().toLowerCase(Locale.ROOT) + " button down");
                    v.setPressed(true);
                    control.tick(v);
                    return true;
                }
                case MotionEvent.ACTION_UP:
                case MotionEvent.ACTION_CANCEL: {
                    TouchpadConnection t = touchpad;
                    if (t != null) {
                        sendButton(t, which, false);
                    }
                    traceLocal(which.name().toLowerCase(Locale.ROOT) + " button up");
                    v.setPressed(false);
                    if (event.getActionMasked() == MotionEvent.ACTION_UP) {
                        v.performClick();
                    }
                    return true;
                }
                default:
                    return true;
            }
        });
    }

    /** A button with the sticky modifiers around it (Ctrl+click, Shift+drag). */
    private void sendButton(TouchpadConnection t, TouchpadConnection.Button which, boolean down) {
        if (down) {
            StickyModifiers.Active with = panel.sticky().take();
            t.button(which, true, with);
            showClick(with);
        } else {
            t.button(which, false);
        }
    }

    /** A modifier for one time stays on while scrolling (it is many small events); the next click or key uses it. */
    private void sendScroll(int vertical, int horizontal) {
        TouchpadConnection t = touchpad;
        if (t != null) {
            t.scroll(vertical, horizontal, panel.sticky().peek());
        }
    }

    /** From the phone's keyboard: with a modifier on, a letter is a shortcut (Ctrl locked, "z"). */
    private void typeText(String text) {
        TouchpadConnection t = touchpad;
        if (t == null) {
            return;
        }
        if (panel.sticky().anyActive() && text.codePointCount(0, text.length()) == 1) {
            StickyModifiers.Active with = panel.sticky().take();
            t.character(text, with);
            showSent(with.prefix() + text.toUpperCase(Locale.ROOT));
        } else {
            t.text(text);
        }
    }

    private void showClick(StickyModifiers.Active with) {
        if (!with.isEmpty()) {
            showSent(with.prefix() + getString(R.string.pocketpc_sent_click));
        }
    }

    private void showSent(String label) {
        if (!control.showSent) {
            return;
        }
        sent.setText(label);
        sent.setVisibility(View.VISIBLE);
        ui.removeCallbacks(hideSent);
        ui.postDelayed(hideSent, SENT_MS);
    }

    private void showHint() {
        if (touchpad == null) {
            return; // it says why there is no connection
        }
        pad.setHint(getString(gestures.isScrollMode() ? R.string.pocketpc_touchpad_hint_scroll
                : settings.absolute ? R.string.pocketpc_touchpad_hint_absolute
                : control.strips ? R.string.pocketpc_touchpad_hint_strips : R.string.pocketpc_touchpad_hint));
    }

    private void buildPanel() {
        panel = new ControlPanel(this, control, tools, new ControlPanel.Host() {
            @Override
            public boolean canSend() {
                return touchpad != null;
            }

            @Override
            public void whenReady(Runnable action) {
                action.run();
            }

            @Override
            public void key(String name, StickyModifiers.Active with) {
                TouchpadConnection t = touchpad;
                if (t != null) {
                    t.key(name, with);
                }
                traceLocal("key " + with.prefix() + name);
            }

            @Override
            public void nudge(int dx, int dy) {
                TouchpadConnection t = touchpad;
                if (t != null) {
                    t.nudge(dx, dy);
                }
            }

            @Override
            public void releaseModifiers() {
                TouchpadConnection t = touchpad;
                if (t != null) {
                    t.releaseAll();
                }
            }

            @Override
            public void sent(String label) {
                showSent(label);
            }

            @Override
            public boolean isPrecise() {
                return settings.precision;
            }

            @Override
            public void setPrecise(boolean on) {
                ((ToggleButton) findViewById(R.id.pocketpcTouchpadPrecision)).setChecked(on);
            }

            @Override
            public void openTextBar() {
                textBar.open();
            }

            @Override
            public void toggleKeyboard() {
                TouchpadActivity.this.toggleKeyboard();
            }

            @Override
            public void showSettings() {
                TouchpadActivity.this.showSettings();
            }

            @Override
            public void onPanelChanged(boolean open) {
                layOut();
                TouchpadConnection t = touchpad;
                if (open && t != null && !t.supports("modifiers")) {
                    Toast.makeText(TouchpadActivity.this, getString(R.string.pocketpc_tools_update_pc, pc.name), Toast.LENGTH_LONG).show();
                }
            }

            @Override
            public void onPinsChanged() {
                fillPins();
            }
        });
        LinearLayout buttons = findViewById(R.id.pocketpcTouchpadPanel);
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, 0, 1);
        params.topMargin = (int) (6 * getResources().getDisplayMetrics().density);
        buttons.addView(panel, params);
    }

    /** The pinned shortcuts, then Ctrl+Alt+Del (which only explains what to do instead). */
    private void fillPins() {
        LinearLayout row = findViewById(R.id.pocketpcTouchpadShortcuts);
        panel.fillPins(row);
        Button ctrlAltDel = panel.button("Ctrl+Alt+Del");
        ctrlAltDel.setOnClickListener(v -> explainCtrlAltDel());
        row.addView(ctrlAltDel);
        for (int i = 0; i < row.getChildCount(); i++) {
            row.getChildAt(i).setEnabled(touchpad != null);
        }
    }

    private void buildTextBar() {
        textBar = new TextBar(this, control, new TextBar.Output() {
            @Override
            public boolean canSend() {
                return touchpad != null;
            }

            @Override
            public void text(String text) {
                TouchpadConnection t = touchpad;
                if (t != null) {
                    t.text(text);
                }
                traceLocal("type " + text.length() + " character(s)");
            }

            @Override
            public void key(String name) {
                TouchpadConnection t = touchpad;
                if (t != null) {
                    t.key(name);
                }
            }

            @Override
            public void sent(String label) {
                showSent(label);
            }

            @Override
            public void closed() {
                keyboardOpen = false;
            }
        });
        textBar.setVisibility(View.GONE);
        ((FrameLayout) findViewById(R.id.pocketpcTouchpadTextBar)).addView(textBar);
    }

    /** Puts {@link #control} into effect: strips, scroll buttons, sizes, left-handed. */
    private void applyControlSettings() {
        settings.twoFingerScroll = control.twoFingerScroll;
        padSettings.strips = control.strips;
        padSettings.leftHanded = control.leftHanded;
        input.reset();
        pad.invalidate();

        float density = getResources().getDisplayMetrics().density;
        LinearLayout scrollButtons = findViewById(R.id.pocketpcTouchpadScrollButtons);
        scrollButtons.removeAllViews();
        for (int direction = 1; direction >= -1; direction -= 2) {
            Button button = panel.button(direction > 0 ? "▲" : "▼");
            button.setContentDescription(getString(direction > 0 ? R.string.pocketpc_scroll_up : R.string.pocketpc_scroll_down));
            button.setEnabled(touchpad != null);
            RepeatTouch.scroll(button, new ScrollHold(this::sendScroll, control.scroll), direction, 0, control);
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams((int) (48 * density * control.scale()),
                    (int) (56 * density * control.scale()));
            p.topMargin = (int) (6 * density);
            scrollButtons.addView(button, p);
        }
        FrameLayout.LayoutParams place = (FrameLayout.LayoutParams) scrollButtons.getLayoutParams();
        place.gravity = Gravity.CENTER_VERTICAL | (control.leftHanded ? Gravity.LEFT : Gravity.RIGHT);
        int beside = (int) (((control.strips ? PadInput.STRIP_DP : 0) + 8) * density);
        place.leftMargin = beside;
        place.rightMargin = beside;
        scrollButtons.setLayoutParams(place);
        scrollButtons.setVisibility(control.scrollButtons ? View.VISIBLE : View.GONE);

        int[] sized = {R.id.pocketpcTouchpadLeft, R.id.pocketpcTouchpadMiddle, R.id.pocketpcTouchpadRight,
                R.id.pocketpcTouchpadPanelButton, R.id.pocketpcTouchpadScrollMode, R.id.pocketpcTouchpadPrecision,
                R.id.pocketpcTouchpadText, R.id.pocketpcTouchpadHold, R.id.pocketpcTouchpadRightClick,
                R.id.pocketpcTouchpadKeyboard, R.id.pocketpcTouchpadLock, R.id.pocketpcTouchpadBrightness};
        for (int id : sized) {
            TextView button = findViewById(id);
            button.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13 * control.scale());
            button.setMinHeight((int) (48 * density * control.scale()));
            button.setPadding((int) (6 * density), button.getPaddingTop(), (int) (6 * density), button.getPaddingBottom());
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                // Large buttons on a narrow phone: the text gets as big as fits on one line.
                button.setMaxLines(1);
                button.setAutoSizeTextTypeUniformWithConfiguration(9, Math.round(13 * control.scale()), 1, TypedValue.COMPLEX_UNIT_SP);
            }
        }
        fillPins();
        wideShape = getResources().getConfiguration().screenWidthDp > getResources().getConfiguration().screenHeightDp;
        layOut();
    }

    private void sendKey(String name) {
        TouchpadConnection t = touchpad;
        if (t != null) {
            StickyModifiers.Active with = panel.sticky().take();
            t.key(name, with);
            if (!with.isEmpty()) {
                showSent(PcKeys.labelWith(name, with));
            }
        }
        traceLocal("key " + name);
    }

    private void explainCtrlAltDel() {
        new AlertDialog.Builder(this)
                .setTitle("Ctrl+Alt+Del")
                .setMessage(R.string.pocketpc_touchpad_ctrl_alt_del)
                .setPositiveButton(R.string.pocketpc_touchpad_task_manager, (d, which) -> {
                    sendKey("ctrl+shift+esc");
                    showSent("Ctrl+Shift+Esc");
                })
                .setNegativeButton(android.R.string.ok, null)
                .show();
    }

    private void toggleKeyboard() {
        InputMethodManager imm = getSystemService(InputMethodManager.class);
        if (imm == null) {
            return;
        }
        if (keyboardOpen) {
            hideKeyboard();
            return;
        }
        pad.requestFocus();
        imm.showSoftInput(pad, 0);
        keyboardOpen = true;
    }

    private void hideKeyboard() {
        InputMethodManager imm = getSystemService(InputMethodManager.class);
        if (imm != null) {
            imm.hideSoftInputFromWindow(pad.getWindowToken(), 0);
        }
        keyboardOpen = false;
    }

    private void setHoldChecked(boolean on) {
        holdChanging = true;
        hold.setChecked(on);
        holdChanging = false;
    }

    private void setControlsEnabled(boolean on) {
        pad.setActive(on);
        if (!on) {
            setHoldChecked(false);
        }
        hold.setEnabled(on);
        findViewById(R.id.pocketpcTouchpadRightClick).setEnabled(on);
        findViewById(R.id.pocketpcTouchpadLeft).setEnabled(on);
        findViewById(R.id.pocketpcTouchpadMiddle).setEnabled(on);
        findViewById(R.id.pocketpcTouchpadRight).setEnabled(on);
        findViewById(R.id.pocketpcTouchpadKeyboard).setEnabled(on);
        findViewById(R.id.pocketpcTouchpadLock).setEnabled(on);
        findViewById(R.id.pocketpcTouchpadBrightness).setEnabled(on);
        findViewById(R.id.pocketpcTouchpadPanelButton).setEnabled(on);
        findViewById(R.id.pocketpcTouchpadText).setEnabled(on);
        LinearLayout scrollButtons = findViewById(R.id.pocketpcTouchpadScrollButtons);
        for (int i = 0; i < scrollButtons.getChildCount(); i++) {
            scrollButtons.getChildAt(i).setEnabled(on);
        }
        LinearLayout row = findViewById(R.id.pocketpcTouchpadShortcuts);
        for (int i = 0; i < row.getChildCount(); i++) {
            row.getChildAt(i).setEnabled(on);
        }
    }

    private void showState(int color, String text, String fixLabel, Runnable fixAction) {
        dot.setTextColor(color);
        status.setText(text);
        if (fixLabel != null && fixAction != null) {
            fix.setText(fixLabel);
            fix.setOnClickListener(v -> fixAction.run());
            fix.setVisibility(View.VISIBLE);
        } else {
            fix.setOnClickListener(null);
            fix.setVisibility(View.GONE);
        }
    }

    /** Network · delay · data used · data saver. */
    private void showNetwork() {
        TouchpadConnection t = touchpad;
        if (t == null || host == null) {
            network.setVisibility(View.GONE);
            return;
        }
        StringBuilder text = new StringBuilder(Networks.describe(this, host));
        long latency = t.latencyMs();
        if (latency >= 0) {
            text.append(" · ").append(getString(R.string.pocketpc_remote_latency, (int) latency));
        }
        long used = dataMeter != null ? dataMeter.used() : -1;
        if (used >= 0) {
            text.append(" · ").append(getString(R.string.pocketpc_remote_data_used, Networks.formatBytes(used)));
        }
        if (Networks.saverActive(this)) {
            text.append(" · ").append(getString(R.string.pocketpc_remote_saver_on));
        }
        network.setText(text);
        network.setVisibility(View.VISIBLE);
    }

    // ---- Settings ----

    private void loadSettings() {
        SharedPreferences prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        settings.speed = prefs.getFloat(KEY_SPEED, 1.0f);
        settings.acceleration = prefs.getFloat(KEY_ACCELERATION, 1.0f);
        settings.absolute = prefs.getBoolean(KEY_ABSOLUTE, false);
        settings.longPressRightClick = prefs.getBoolean(KEY_LONG_PRESS, true);
        debug = prefs.getBoolean(KEY_DEBUG, false);
    }

    private void showSettings() {
        float density = getResources().getDisplayMetrics().density;
        int pad16 = (int) (16 * density);
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(pad16 + pad16 / 2, pad16, pad16 + pad16 / 2, 0);

        final TextView speedLabel = new TextView(this);
        final SeekBar speed = new SeekBar(this);
        speed.setMax(48); // 0.2 to 5.0 in steps of 0.1
        speed.setProgress((int) Math.round((settings.speed - 0.2) * 10));
        final TextView accelerationLabel = new TextView(this);
        final SeekBar acceleration = new SeekBar(this);
        acceleration.setMax(30); // 0 to 3.0
        acceleration.setProgress((int) Math.round(settings.acceleration * 10));
        Runnable labels = () -> {
            speedLabel.setText(getString(R.string.pocketpc_touchpad_speed, 0.2 + speed.getProgress() / 10.0));
            accelerationLabel.setText(getString(R.string.pocketpc_touchpad_acceleration, acceleration.getProgress() / 10.0));
        };
        labels.run();
        SeekBar.OnSeekBarChangeListener update = new SeekBar.OnSeekBarChangeListener() {
            @Override
            public void onProgressChanged(SeekBar seekBar, int progress, boolean fromUser) {
                labels.run();
            }

            @Override
            public void onStartTrackingTouch(SeekBar seekBar) {
            }

            @Override
            public void onStopTrackingTouch(SeekBar seekBar) {
            }
        };
        speed.setOnSeekBarChangeListener(update);
        acceleration.setOnSeekBarChangeListener(update);

        final CheckBox absolute = checkBox(R.string.pocketpc_touchpad_absolute, settings.absolute);
        final CheckBox longPress = checkBox(R.string.pocketpc_touchpad_long_press, settings.longPressRightClick);
        final CheckBox debugBox = checkBox(R.string.pocketpc_touchpad_debug, debug);

        box.addView(speedLabel);
        box.addView(speed);
        box.addView(accelerationLabel);
        box.addView(acceleration);
        box.addView(absolute);
        box.addView(longPress);
        int pointerBefore = control.pointerSize;
        ControlSettingsForm form = new ControlSettingsForm(this, control, false, box);
        box.addView(debugBox);
        TextView gestureHelp = new TextView(this);
        gestureHelp.setText(R.string.pocketpc_touchpad_gestures_help);
        gestureHelp.setPadding(0, pad16 / 2, 0, pad16);
        box.addView(gestureHelp);
        ScrollView scroll = new ScrollView(this);
        scroll.addView(box);

        new AlertDialog.Builder(this)
                .setTitle(R.string.pocketpc_touchpad_settings)
                .setView(scroll)
                .setPositiveButton(android.R.string.ok, (d, which) -> {
                    boolean debugChanged = debugBox.isChecked() != debug;
                    settings.speed = 0.2 + speed.getProgress() / 10.0;
                    settings.acceleration = acceleration.getProgress() / 10.0;
                    settings.absolute = absolute.isChecked();
                    settings.longPressRightClick = longPress.isChecked();
                    form.save();
                    panel.rebuild();
                    applyControlSettings();
                    if (control.pointerSize != pointerBefore) {
                        tools.setPointerSize(control.pointerSize);
                    }
                    debug = debugBox.isChecked();
                    getSharedPreferences(PREFS, MODE_PRIVATE).edit()
                            .putFloat(KEY_SPEED, (float) settings.speed)
                            .putFloat(KEY_ACCELERATION, (float) settings.acceleration)
                            .putBoolean(KEY_ABSOLUTE, settings.absolute)
                            .putBoolean(KEY_LONG_PRESS, settings.longPressRightClick)
                            .putBoolean(KEY_DEBUG, debug)
                            .apply();
                    trace.setVisibility(debug ? View.VISIBLE : View.GONE);
                    if (touchpad != null) {
                        showHint();
                    }
                    if (debugChanged && touchpad != null) {
                        // The PC starts tracing when the connection opens: connect again.
                        disconnect();
                        connect();
                    }
                })
                .setNegativeButton(R.string.pocketpc_unlock_cancel, null)
                .show();
    }

    private CheckBox checkBox(int text, boolean checked) {
        CheckBox box = new CheckBox(this);
        box.setText(text);
        box.setChecked(checked);
        return box;
    }

    // ---- Debug trace (off by default): touch → sent → PC received → done → result ----

    private void traceLocal(String what) {
        if (debug) {
            addTrace(clock.format(new Date()) + " sent " + what);
        }
    }

    private void addPcTrace(JSONObject message) {
        long rx = message.optLong("rx");
        long done = message.optLong("done");
        StringBuilder line = new StringBuilder()
                .append('#').append(message.optLong("i")).append(' ').append(message.optString("type"))
                .append(": PC got ").append(clock.format(new Date(rx)))
                .append(", done +").append(Math.max(0, done - rx)).append(" ms → ").append(message.optString("result"));
        if (message.has("roundTripMs")) {
            line.append(" · trip ").append(message.optLong("roundTripMs")).append(" ms");
        }
        if (!message.isNull("window") && !message.optString("window").isEmpty()) {
            line.append(" · ").append(message.optString("window"));
        }
        addTrace(line.toString());
    }

    private void addTrace(String line) {
        if (!debug) {
            return;
        }
        LimeLog.info("PocketPC touchpad trace: " + line);
        traceLines.addLast(line);
        while (traceLines.size() > TRACE_LINES) {
            traceLines.removeFirst();
        }
        trace.setText(String.join("\n", traceLines));
    }
}
