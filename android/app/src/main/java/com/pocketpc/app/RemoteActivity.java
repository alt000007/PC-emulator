package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.graphics.Color;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import com.limelight.LimeLog;
import com.limelight.R;
import com.limelight.utils.UiHelper;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;
import com.pocketpc.core.LiveEvent;
import com.pocketpc.core.LiveStream;
import com.pocketpc.core.PairedPc;
import com.pocketpc.core.RemoteState;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.security.GeneralSecurityException;
import java.util.ArrayList;
import java.util.Iterator;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * The Remote tab: control the paired PC's screens, sound and power, at home or through Tailscale.
 * <p>
 * While this screen is visible it keeps one live connection to the PC (mutual TLS, like everything
 * else); the PC pushes every change, so nothing is polled. Leaving the screen closes the connection,
 * which also lets the PC stop gathering status. If the connection drops it is re-opened with backoff.
 * <p>
 * Each section the app knows how to draw has a {@link RemotePanel}; the others say whether they are
 * coming later or need a newer app. Commands go out one at a time, and a newer command for the same
 * setting replaces one that hasn't been sent yet, so a slow connection never builds up a queue.
 * <p>
 * Every request carries the session token from the passkey unlock ({@link Sessions}). When the PC wants the passkey
 * (no session yet, it expired, or a risky action needs a fresh unlock) the unlock screen opens and the request is sent
 * again once unlocked; a cancelled unlock sends nothing.
 */
public class RemoteActivity extends Activity {
    private static final String PREFS = "pocketpc_remote";
    private static final String KEY_LAST_PC = "last_pc";
    /** Followed by the PC's id: when this phone last reached it through Tailscale. */
    private static final String KEY_TAILSCALE_OK = "tailscale_ok_";
    private static final int COLOR_OK = Color.rgb(46, 160, 67);
    private static final int COLOR_WAIT = Color.rgb(210, 150, 0);
    private static final int COLOR_ERROR = Color.rgb(200, 60, 50);
    private static final long SAME_TOAST_GAP_MS = 3000;
    private static final int REQUEST_UNLOCK = 7201;
    private static final int REQUEST_FRESH = 7202;
    /** How often the delay to the PC is measured while connected (an unlogged status request). */
    private static final long LATENCY_EVERY_MS = 15000;

    /** Known sections, in screen order, with their titles. */
    private static final String[] SECTION_KEYS = {"privacy", "presets", "display", "sound", "power", "status", "access", "input"};
    private static final int[] SECTION_TITLES = {
            R.string.pocketpc_remote_privacy,
            R.string.pocketpc_remote_presets,
            R.string.pocketpc_remote_display,
            R.string.pocketpc_remote_sound,
            R.string.pocketpc_remote_power,
            R.string.pocketpc_remote_status,
            R.string.pocketpc_remote_access,
            R.string.pocketpc_remote_input,
    };

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService commandThread = Executors.newSingleThreadExecutor();

    /** Commands waiting to be sent, keyed by setting (action + monitor/app…); guarded by itself. */
    private final Map<String, PendingCommand> pending = new LinkedHashMap<>();
    private boolean draining;

    /** Bumped whenever the live connection should stop (screen hidden, PC changed); stale threads check it. */
    private volatile int generation;
    private volatile LiveStream live;
    private volatile CompanionClient client;
    private Thread liveThread;

    private PairedPc pc;
    private JSONObject sections = new JSONObject();
    /** True once the PC sent its first snapshot; until then a missing section just means "not known yet". */
    private boolean haveSnapshot;
    private boolean connected;
    /** Connected on the home network (not through Tailscale): auto-Away counts the phone as home. */
    private boolean connectedAtHome;
    /** Connected through Tailscale right now. */
    private boolean connectedViaTailscale;

    private TextView pcName;
    private Button changePc;
    private TextView dot;
    private TextView connection;
    private Button pairButton;
    private Button testButton;
    private LinearLayout sectionContainer;
    private TextView[] placeholders;
    private LinearLayout[] panelViews;
    private RemotePanel[] panels;
    /** Told when OBS is live, since privacy mode hides the screens from the room but not from the stream. */
    private PrivacyPanel privacyPanel;

    private String lastToast;
    private long lastToastAt;

    private TextView network;
    private Button touchpadButton;
    private Button unlockButton;
    /** The unlock screen is open for this screen's PC (don't open it twice). */
    private boolean unlockShowing;
    /** The person cancelled the unlock: show the Unlock button instead of opening the screen again by itself. */
    private boolean unlockDeclined;
    /** What to do once a fresh unlock (risky action) succeeds. */
    private Runnable afterFreshUnlock;
    /** A confirmed risky action, sent as soon as the connection is back (the unlock screen covered this one). */
    private Runnable whenConnected;
    private Networks.Meter dataMeter;
    private long latencyMs = -1;
    private final Runnable latencyProbe = new Runnable() {
        @Override
        public void run() {
            measureLatency();
            ui.postDelayed(this, LATENCY_EVERY_MS);
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        UiHelper.setLocale(this);
        setContentView(R.layout.activity_pocketpc_remote);
        UiHelper.notifyNewRootView(this);

        pcName = findViewById(R.id.pocketpcRemotePcName);
        changePc = findViewById(R.id.pocketpcRemoteChangePc);
        dot = findViewById(R.id.pocketpcRemoteDot);
        connection = findViewById(R.id.pocketpcRemoteConnection);
        pairButton = findViewById(R.id.pocketpcRemotePair);
        testButton = findViewById(R.id.pocketpcRemoteTest);
        sectionContainer = findViewById(R.id.pocketpcRemoteSections);
        dot.setText("●");

        network = findViewById(R.id.pocketpcRemoteNetwork);
        touchpadButton = findViewById(R.id.pocketpcRemoteTouchpad);
        unlockButton = findViewById(R.id.pocketpcRemoteUnlock);

        changePc.setOnClickListener(v -> choosePc());
        pairButton.setOnClickListener(v -> startActivity(new Intent(this, PairActivity.class)));
        testButton.setOnClickListener(v -> testConnection());
        touchpadButton.setOnClickListener(v -> {
            if (pc != null) {
                startActivity(TouchpadActivity.intent(this, pc.pcId));
            }
        });
        unlockButton.setOnClickListener(v -> {
            unlockDeclined = false;
            if (pc != null) {
                askToUnlock(pc.pcId);
            }
        });
        findViewById(R.id.pocketpcRemoteLock).setOnClickListener(v -> AppLock.lockNow(this));

        buildSections();
        AutoAway.ensureRegistered(this);
    }

    @Override
    protected void onStart() {
        super.onStart();
        pc = pickPc();
        showPc();
        dataMeter = new Networks.Meter();
        if (pc != null) {
            if (AppLock.isLocked()) {
                // The lock screen opens over this one; this screen connects again once it is unlocked.
                showConnection(COLOR_WAIT, getString(R.string.pocketpc_remote_locked));
                return;
            }
            connect();
        }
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
            unlockButton.setVisibility(unlockDeclined ? View.VISIBLE : View.GONE);
            // Unlocked: onStart connected again already (the unlock screen covered this one).
        } else if (requestCode == REQUEST_FRESH) {
            Runnable retry = afterFreshUnlock;
            afterFreshUnlock = null;
            if (resultCode == RESULT_OK && retry != null) {
                CompanionClient c = client;
                if (c != null && pc != null) {
                    Sessions.apply(c, pc.pcId);
                    retry.run();
                } else {
                    whenConnected = retry; // reconnecting with the new session; sent right after
                }
            } else if (retry != null) {
                toast(getString(R.string.pocketpc_remote_passkey_declined));
                renderSections(); // a switch flipped for the unconfirmed action goes back to what the PC has
            }
        }
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        commandThread.shutdownNow();
    }

    // ---- Which PC ----

    /** The PC used last time, else the first paired one; null when none is paired. */
    private PairedPc pickPc() {
        List<PairedPc> pcs = PairedPcStore.all(this);
        if (pcs.isEmpty()) {
            return null;
        }
        String last = getSharedPreferences(PREFS, MODE_PRIVATE).getString(KEY_LAST_PC, null);
        for (PairedPc candidate : pcs) {
            if (candidate.pcId.equals(last)) {
                return candidate;
            }
        }
        return pcs.get(0);
    }

    private void showPc() {
        boolean hasPc = pc != null;
        pcName.setText(hasPc ? getString(R.string.pocketpc_remote_pc, pc.name) : "");
        changePc.setVisibility(hasPc ? View.VISIBLE : View.GONE);
        pairButton.setVisibility(hasPc ? View.GONE : View.VISIBLE);
        sectionContainer.setVisibility(hasPc ? View.VISIBLE : View.GONE);
        if (!hasPc) {
            showConnection(COLOR_ERROR, getString(R.string.pocketpc_remote_no_pc));
            testButton.setEnabled(false);
        }
    }

    private void choosePc() {
        final List<PairedPc> pcs = PairedPcStore.all(this);
        String[] names = new String[pcs.size()];
        for (int i = 0; i < pcs.size(); i++) {
            names[i] = pcs.get(i).name;
        }
        AlertDialog.Builder builder = new AlertDialog.Builder(this)
                .setTitle(R.string.pocketpc_remote_choose_pc)
                .setItems(names, (d, which) -> {
                    disconnect();
                    pc = pcs.get(which);
                    getSharedPreferences(PREFS, MODE_PRIVATE).edit().putString(KEY_LAST_PC, pc.pcId).apply();
                    forgetState();
                    showPc();
                    connect();
                })
                .setPositiveButton(R.string.pocketpc_remote_pair_another, (d, w) -> startActivity(new Intent(this, PairActivity.class)));
        if (pc != null) {
            final PairedPc current = pc;
            builder.setNeutralButton(R.string.pocketpc_remote_remove_pc, (d, w) -> confirmRemovePc(current));
        }
        builder.show();
    }

    /**
     * Removes a PC from this phone only (its passkey and session too). Needed before pairing again with a PC whose
     * certificate changed (PocketPC reinstalled): pairing never replaces a saved PC by itself. The PC keeps this phone
     * in its list until it's revoked there.
     */
    private void confirmRemovePc(PairedPc target) {
        new AlertDialog.Builder(this)
                .setTitle(getString(R.string.pocketpc_remote_remove_pc_title, target.name))
                .setMessage(R.string.pocketpc_remote_remove_pc_message)
                .setPositiveButton(R.string.pocketpc_remote_remove_pc, (d, w) -> {
                    PairedPcStore.remove(this, target.pcId);
                    PasskeyStore.delete(target.pcId);
                    Sessions.forget(target.pcId);
                    onPairingForgottenFor(target);
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private void onPairingForgottenFor(PairedPc removed) {
        if (pc != null && pc.pcId.equals(removed.pcId)) {
            disconnect();
            pc = pickPc();
            forgetState();
            showPc();
            if (pc != null) {
                connect();
            }
        } else {
            showPc();
        }
    }

    // ---- Live connection ----

    private void connect() {
        final int gen = ++generation;
        final PairedPc target = pc;
        showConnection(COLOR_WAIT, getString(R.string.pocketpc_remote_connecting, target.name));
        testButton.setEnabled(false);
        liveThread = new Thread(() -> runLive(gen, target), "PocketPC-remote-live");
        liveThread.start();
    }

    private void disconnect() {
        generation++;
        ui.removeCallbacks(latencyProbe);
        LiveStream stream = live;
        if (stream != null) {
            // Closing a TLS socket writes to the network, which Android forbids on the UI thread.
            new Thread(stream::close, "PocketPC-remote-close").start();
        }
        if (liveThread != null) {
            liveThread.interrupt();
            liveThread = null;
        }
        client = null;
        synchronized (pending) {
            pending.clear();
        }
        setConnected(false);
    }

    private boolean isCurrent(int gen) {
        return gen == generation;
    }

    /** Runs on the live thread until the screen is hidden or the PC no longer trusts this phone. */
    private void runLive(int gen, PairedPc target) {
        long backoffMs = 2000;
        boolean retriedSilently = false;
        while (isCurrent(gen)) {
            long retryInMs = backoffMs;
            // Read again each time: the phone may have learned new addresses for the PC meanwhile.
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
                    post(gen, () -> askToUnlock(target.pcId));
                    return;
                }
                LiveStream stream = c.openLive();
                live = stream;
                if (!isCurrent(gen)) {
                    stream.close();
                    return;
                }
                client = c;
                retriedSilently = false;
                final boolean viaTailscale = PairedPc.isTailscaleAddress(c.host());
                post(gen, () -> onConnected(viaTailscale));
                backoffMs = 2000;

                LiveEvent event;
                String byeReason = null;
                while ((event = stream.next()) != null) {
                    final LiveEvent e = event;
                    post(gen, () -> onLiveEvent(e));
                    if (LiveEvent.BYE.equals(e.name)) {
                        byeReason = e.reason();
                        break;
                    }
                }
                stream.close();

                if ("revoked".equals(byeReason)) {
                    post(gen, () -> onNotPaired());
                    return;
                }
                if ("locked".equals(byeReason) || "session_expired".equals(byeReason)) {
                    // The app locked, the session ran out, or the PC reset this phone's passkey: unlock again.
                    Sessions.forget(target.pcId);
                    if (!retriedSilently) {
                        retriedSilently = true;
                        continue;
                    }
                    post(gen, () -> askToUnlock(target.pcId));
                    return;
                }
                if ("remote_not_allowed".equals(byeReason)) {
                    post(gen, () -> showProblem(getString(R.string.pocketpc_remote_not_allowed)));
                    retryInMs = 30000;
                } else if ("shutting_down".equals(byeReason)) {
                    post(gen, () -> showProblem(getString(R.string.pocketpc_remote_pc_restarting)));
                } else {
                    post(gen, () -> showProblem(getString(R.string.pocketpc_remote_unreachable, target.name)));
                }
            } catch (CompanionException e) {
                if (e.isNotPaired()) {
                    post(gen, () -> onNotPaired());
                    return;
                }
                if (e.needsUnlock() || e.needsPasskey()) {
                    // The token in memory is no longer good (the PC restarted, or ended an idle session).
                    Sessions.forget(target.pcId);
                    if (e.needsUnlock() && !retriedSilently) {
                        retriedSilently = true;
                        continue;
                    }
                    post(gen, () -> askToUnlock(target.pcId));
                    return;
                }
                if (e.isRemoteUnsupported()) {
                    post(gen, () -> showProblem(getString(R.string.pocketpc_remote_update_pc, target.name)));
                    return;
                }
                if (e.isRemoteNotAllowed()) {
                    post(gen, () -> showProblem(getString(R.string.pocketpc_remote_not_allowed)));
                    retryInMs = 30000;
                } else {
                    post(gen, () -> showProblem(getString(R.string.pocketpc_remote_error, e.error)));
                }
            } catch (IOException e) {
                if (!isCurrent(gen)) {
                    return; // closed because the screen was hidden
                }
                LimeLog.info("PocketPC Remote: connection to " + target.name + " lost: " + e.getMessage());
                post(gen, () -> showProblem(getString(R.string.pocketpc_remote_unreachable, target.name)));
            } catch (GeneralSecurityException e) {
                post(gen, () -> showProblem(getString(R.string.pocketpc_error_keystore, e.getMessage())));
                return;
            } finally {
                live = null;
                client = null;
            }

            try {
                Thread.sleep(retryInMs);
            } catch (InterruptedException e) {
                return;
            }
            backoffMs = Math.min(backoffMs * 2, 30000);
        }
    }

    /** Runs on the UI thread, unless the connection it belongs to was replaced or stopped meanwhile. */
    private void post(int gen, Runnable action) {
        ui.post(() -> {
            if (isCurrent(gen) && !isFinishing()) {
                action.run();
            }
        });
    }

    private void onConnected(boolean viaTailscale) {
        showConnection(COLOR_OK, getString(viaTailscale
                ? R.string.pocketpc_remote_connected_tailscale
                : R.string.pocketpc_remote_connected_home));
        testButton.setEnabled(true);
        touchpadButton.setEnabled(true);
        unlockButton.setVisibility(View.GONE);
        unlockDeclined = false;
        latencyMs = -1;
        ui.removeCallbacks(latencyProbe);
        ui.post(latencyProbe);
        Runnable confirmed = whenConnected;
        whenConnected = null;
        if (confirmed != null) {
            confirmed.run();
        }
        connectedAtHome = !viaTailscale;
        connectedViaTailscale = viaTailscale;
        if (connectedAtHome) {
            AutoAway.markHome(this, pc.pcId);
        } else {
            recordTailscaleOk(pc.pcId);
        }
        setConnected(true);
    }

    private void onLiveEvent(LiveEvent event) {
        if (LiveEvent.SNAPSHOT.equals(event.name)) {
            sections = event.sections();
            haveSnapshot = true;
            if (event.remoteApi() > RemoteState.SUPPORTED_API) {
                Toast.makeText(this, R.string.pocketpc_remote_pc_newer, Toast.LENGTH_LONG).show();
            }
        } else if (LiveEvent.STATE.equals(event.name) && event.section() != null) {
            try {
                if (event.value() == null) {
                    sections.remove(event.section());
                } else {
                    sections.put(event.section(), event.value());
                }
            } catch (JSONException e) {
                LimeLog.warning("PocketPC Remote: bad section update: " + e.getMessage());
            }
        } else {
            return;
        }
        learnAddresses();
        renderSections();
    }

    /**
     * Saves addresses the PC reports that this phone doesn't know yet (its Tailscale address once Tailscale runs
     * there, or a new home address), so away-from-home works without pairing again. They come over the pinned,
     * mutually authenticated connection, and only home-network and Tailscale addresses are taken.
     */
    private void learnAddresses() {
        JSONObject access = sections.optJSONObject("access");
        if (access == null || pc == null) {
            return;
        }
        List<String> reported = new ArrayList<>();
        JSONArray list = access.optJSONArray("addresses");
        if (list != null) {
            for (int i = 0; i < list.length(); i++) {
                reported.add(list.optString(i));
            }
        }
        if (!access.isNull("address")) {
            reported.add(access.optString("address"));
        }
        PairedPc stored = PairedPcStore.findById(this, pc.pcId);
        PairedPc base = stored != null ? stored : pc;
        PairedPc learned = base.withLearnedHosts(reported);
        if (learned != base) {
            PairedPcStore.save(this, learned);
            LimeLog.info("PocketPC Remote: learned addresses for " + learned.name + ": " + learned.hosts);
        }
        pc = learned;
    }

    private void onNotPaired() {
        showProblem(getString(R.string.pocketpc_error_not_paired));
        pairButton.setVisibility(View.VISIBLE);
        forgetState();
    }

    private void showProblem(String message) {
        showConnection(COLOR_ERROR, message);
        testButton.setEnabled(false);
        setConnected(false);
    }

    // ---- Passkey ----

    /** This PC needs the passkey: open the unlock screen (once), or show the Unlock button if it was cancelled. */
    private void askToUnlock(String pcId) {
        if (AppLock.isLocked()) {
            showConnection(COLOR_WAIT, getString(R.string.pocketpc_remote_locked));
            return; // the app's own lock screen is showing; this screen connects again after it
        }
        showConnection(COLOR_WAIT, getString(R.string.pocketpc_remote_needs_unlock));
        testButton.setEnabled(false);
        setConnected(false);
        unlockButton.setVisibility(View.VISIBLE);
        if (unlockShowing || unlockDeclined) {
            return;
        }
        unlockShowing = true;
        startActivityForResult(UnlockActivity.forPc(this, pcId), REQUEST_UNLOCK);
    }

    /**
     * A risky action: the PC wants the passkey right before it (shut down, Peek, turning a safety setting off…).
     * Opens the unlock screen, which always asks, and runs {@code retry} once confirmed.
     */
    private void askFreshUnlock(String risk, Runnable retry) {
        if (pc == null || afterFreshUnlock != null) {
            return;
        }
        afterFreshUnlock = retry;
        startActivityForResult(UnlockActivity.fresh(this, pc.pcId, risk), REQUEST_FRESH);
    }

    /** The delay to the PC, measured with the unlogged status request; also shows the network and data used. */
    private void measureLatency() {
        final CompanionClient c = client;
        final int gen = generation;
        if (c == null) {
            return;
        }
        new Thread(() -> {
            long start = SystemClock.elapsedRealtime();
            boolean ok;
            try {
                ok = c.authStatus().sessionValid;
            } catch (IOException | CompanionException e) {
                ok = false;
            }
            final long ms = SystemClock.elapsedRealtime() - start;
            final boolean valid = ok;
            post(gen, () -> {
                latencyMs = valid ? ms : -1;
                showNetwork(c.host());
            });
        }, "PocketPC-latency").start();
    }

    private void showNetwork(String host) {
        if (!connected || host == null) {
            network.setVisibility(View.GONE);
            return;
        }
        StringBuilder text = new StringBuilder(Networks.describe(this, host));
        if (latencyMs >= 0) {
            text.append(" · ").append(getString(R.string.pocketpc_remote_latency, (int) latencyMs));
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

    private void showConnection(int color, String text) {
        dot.setTextColor(color);
        connection.setText(text);
    }

    /** Greys the controls out (keeping the last values visible) while there is no connection. */
    private void setConnected(boolean value) {
        connected = value;
        if (!value) {
            connectedAtHome = false;
            connectedViaTailscale = false;
            touchpadButton.setEnabled(false);
            network.setVisibility(View.GONE);
            ui.removeCallbacks(latencyProbe);
        }
        for (RemotePanel panel : panels) {
            if (panel != null) {
                panel.setEnabled(value);
            }
        }
    }

    /** Another PC, or this one forgot the phone: nothing shown so far applies any more. */
    private void forgetState() {
        sections = new JSONObject();
        haveSnapshot = false;
        buildSections();
    }

    // ---- Sections ----

    private void buildSections() {
        sectionContainer.removeAllViews();
        placeholders = new TextView[SECTION_KEYS.length];
        panelViews = new LinearLayout[SECTION_KEYS.length];
        panels = new RemotePanel[SECTION_KEYS.length];
        float density = getResources().getDisplayMetrics().density;
        RemotePanel.Commands sender = this::sendCommand;

        for (int i = 0; i < SECTION_KEYS.length; i++) {
            TextView title = new TextView(this);
            title.setText(SECTION_TITLES[i]);
            title.setTextAppearance(android.R.style.TextAppearance_Medium);
            title.setPadding(0, (int) (20 * density), 0, (int) (4 * density));
            sectionContainer.addView(title);

            TextView placeholder = new TextView(this);
            sectionContainer.addView(placeholder);
            placeholders[i] = placeholder;

            LinearLayout panelView = new LinearLayout(this);
            panelView.setOrientation(LinearLayout.VERTICAL);
            panelView.setVisibility(View.GONE);
            sectionContainer.addView(panelView);
            panelViews[i] = panelView;
            panels[i] = createPanel(SECTION_KEYS[i], panelView, sender);
            if (panels[i] != null) {
                panels[i].setEnabled(connected);
            }
        }
        renderSections();
    }

    /** The panels this version of the app can draw; null for sections that come in later steps. */
    private RemotePanel createPanel(String key, LinearLayout view, RemotePanel.Commands sender) {
        if ("display".equals(key)) {
            return new DisplayPanel(this, view, sender);
        }
        if ("privacy".equals(key)) {
            privacyPanel = new PrivacyPanel(this, view, sender);
            return privacyPanel;
        }
        if ("presets".equals(key)) {
            return new PresetsPanel(this, view, sender, new PresetsPanel.AutoAwayHost() {
                @Override
                public PairedPc pc() {
                    return pc;
                }

                @Override
                public boolean atHome() {
                    return connectedAtHome;
                }
            });
        }
        if ("sound".equals(key)) {
            return new SoundPanel(this, view, sender);
        }
        if ("power".equals(key)) {
            return new PowerPanel(this, view, sender);
        }
        if ("status".equals(key)) {
            return new StatusPanel(this, view, this::request);
        }
        if ("access".equals(key)) {
            return new AccessPanel(this, view, sender, new AccessPanel.Host() {
                @Override
                public PairedPc pc() {
                    return pc;
                }

                @Override
                public boolean viaTailscale() {
                    return connectedViaTailscale;
                }

                @Override
                public long tailscaleOkAt() {
                    return pc == null ? 0 : getSharedPreferences(PREFS, MODE_PRIVATE).getLong(KEY_TAILSCALE_OK + pc.pcId, 0);
                }

                @Override
                public void testTailscale(RemotePanel.Reply reply) {
                    RemoteActivity.this.testTailscale(reply);
                }
            });
        }
        if ("input".equals(key)) {
            return new SafetyPanel(this, view, this::request, this::onPairingForgotten);
        }
        return null;
    }

    /** A reset from this phone forgot every phone on the PC: forget the PC here too and move on. */
    private void onPairingForgotten() {
        if (pc != null) {
            PairedPcStore.remove(this, pc.pcId);
        }
        disconnect();
        pc = pickPc();
        forgetState();
        showPc();
        if (pc != null) {
            connect();
        }
    }

    private void renderSections() {
        for (int i = 0; i < SECTION_KEYS.length; i++) {
            JSONObject section = sections.optJSONObject(SECTION_KEYS[i]);
            RemotePanel panel = panels[i];
            if (panel != null && section != null) {
                placeholders[i].setVisibility(View.GONE);
                panelViews[i].setVisibility(View.VISIBLE);
                panel.render(section);
                continue;
            }

            panelViews[i].setVisibility(View.GONE);
            placeholders[i].setVisibility(View.VISIBLE);
            int text;
            if (panel != null) {
                // This app can draw it; the PC either hasn't answered yet or is an older PocketPC.
                text = haveSnapshot ? R.string.pocketpc_remote_needs_newer_pc : R.string.pocketpc_remote_waiting;
            } else {
                text = sections.has(SECTION_KEYS[i])
                        ? R.string.pocketpc_remote_available_on_pc
                        : R.string.pocketpc_remote_coming;
            }
            placeholders[i].setText(text);
        }

        if (privacyPanel != null) {
            JSONObject status = sections.optJSONObject("status");
            JSONObject obs = status == null ? null : status.optJSONObject("obs");
            boolean obsConnected = obs != null && "connected".equals(obs.optString("state"));
            privacyPanel.setCaptureLive(obsConnected && obs.optBoolean("streaming"), obsConnected && obs.optBoolean("recording"));
        }
    }

    // ---- Away from home ----

    private void recordTailscaleOk(String pcId) {
        getSharedPreferences(PREFS, MODE_PRIVATE).edit().putLong(KEY_TAILSCALE_OK + pcId, System.currentTimeMillis()).apply();
    }

    /**
     * Connects to the PC through its Tailscale address only (on its own connection, even while connected at home)
     * and pings it. The ping is logged on the PC with the Tailscale address it came from.
     */
    private void testTailscale(final RemotePanel.Reply reply) {
        final PairedPc target = pc;
        final List<String> hosts = target == null ? new ArrayList<>() : target.tailscaleHosts();
        if (hosts.isEmpty()) {
            reply.onError(getString(R.string.pocketpc_access_no_address));
            return;
        }
        new Thread(() -> {
            String failure = null;
            for (String host : hosts) {
                try {
                    CompanionClient c = new CompanionClient(DeviceIdentity.get(), host, target.port, target.serverFingerprint);
                    c.setTimeouts(6000, 10000);
                    Sessions.apply(c, target.pcId);
                    long start = SystemClock.elapsedRealtime();
                    c.remoteCommand("ping", null);
                    long ms = SystemClock.elapsedRealtime() - start;
                    recordTailscaleOk(target.pcId);
                    final JSONObject result = new JSONObject().put("host", host).put("ms", ms);
                    // Answered even if the screen was hidden meanwhile, so the panel's Test button comes back.
                    ui.post(() -> {
                        if (!isFinishing()) {
                            reply.onResult(result);
                        }
                    });
                    return;
                } catch (CompanionException e) {
                    failure = commandError("ping", e);
                } catch (IOException e) {
                    failure = e.getMessage() == null ? e.getClass().getSimpleName() : e.getMessage();
                } catch (GeneralSecurityException | JSONException e) {
                    failure = e.getMessage();
                }
            }
            final String message = failure;
            ui.post(() -> {
                if (!isFinishing()) {
                    reply.onError(message);
                }
            });
        }, "PocketPC-tailscale-test").start();
    }

    // ---- Commands ----

    private static final class PendingCommand {
        final String action;
        final JSONObject args;

        PendingCommand(String action, JSONObject args) {
            this.action = action;
            this.args = args;
        }
    }

    /**
     * Queues a command for the PC. A command for the same setting that is still waiting is replaced, so
     * dragging a slider over a slow connection sends the latest value next instead of every step in between.
     */
    private void sendCommand(String action, JSONObject args) {
        if (client == null) {
            toast(getString(R.string.pocketpc_remote_err_offline));
            return;
        }
        String key = action + "|" + (args == null ? "" : args.optString("monitor") + "|" + args.optString("app")
                + "|" + args.optString("output") + "|" + args.optString("channel") + "|" + args.optString("mix")
                + "|" + args.optString("preset") + "|" + args.optString("id"));
        synchronized (pending) {
            pending.remove(key); // re-inserting moves it behind the others, keeping the order commands were made in
            pending.put(key, new PendingCommand(action, args));
            if (draining) {
                return;
            }
            draining = true;
        }
        commandThread.execute(this::drainCommands);
    }

    /** Runs on the command thread: sends waiting commands one by one until none are left. */
    private void drainCommands() {
        while (true) {
            PendingCommand next;
            synchronized (pending) {
                Iterator<PendingCommand> it = pending.values().iterator();
                if (!it.hasNext()) {
                    draining = false;
                    return;
                }
                next = it.next();
                it.remove();
            }

            CompanionClient c = client;
            if (c == null) {
                continue; // disconnected meanwhile; disconnect() clears the rest
            }
            try {
                c.remoteCommand(next.action, next.args);
            } catch (CompanionException e) {
                final PendingCommand failed = next;
                if (e.needsFreshUnlock()) {
                    ui.post(() -> askFreshUnlock(e.detail, () -> sendCommand(failed.action, failed.args)));
                    continue;
                }
                if (e.needsUnlock() || e.needsPasskey()) {
                    ui.post(() -> {
                        if (pc != null) {
                            Sessions.forget(pc.pcId);
                            askToUnlock(pc.pcId);
                        }
                    });
                    continue;
                }
                final String message = commandError(next.action, e);
                ui.post(() -> toast(message));
            } catch (IOException e) {
                LimeLog.info("PocketPC Remote: " + next.action + " failed: " + e.getMessage());
                ui.post(() -> toast(getString(R.string.pocketpc_remote_err_offline)));
            }
        }
    }

    /**
     * Sends a command whose answer a panel shows itself (Peek). It waits behind commands already queued, isn't
     * coalesced, and an answer for a connection that has since been closed is dropped.
     */
    private void request(final String action, final JSONObject args, final RemotePanel.Reply reply) {
        final CompanionClient c = client;
        if (c == null) {
            reply.onError(getString(R.string.pocketpc_remote_err_offline));
            return;
        }
        final int gen = generation;
        commandThread.execute(() -> {
            try {
                JSONObject result = c.remoteCommand(action, args);
                final JSONObject answer = result == null ? new JSONObject() : result;
                post(gen, () -> reply.onResult(answer));
            } catch (CompanionException e) {
                if (e.needsFreshUnlock()) {
                    // Peek, shut down…: confirm with the passkey, then ask again (the panel waits for its answer).
                    post(gen, () -> askFreshUnlock(e.detail, () -> request(action, args, reply)));
                    return;
                }
                if (e.needsUnlock() || e.needsPasskey()) {
                    post(gen, () -> {
                        if (pc != null) {
                            Sessions.forget(pc.pcId);
                            askToUnlock(pc.pcId);
                        }
                        reply.onError(getString(R.string.pocketpc_remote_needs_unlock));
                    });
                    return;
                }
                final String message = commandError(action, e);
                post(gen, () -> reply.onError(message));
            } catch (IOException e) {
                LimeLog.info("PocketPC Remote: " + action + " failed: " + e.getMessage());
                post(gen, () -> reply.onError(getString(R.string.pocketpc_remote_err_offline)));
            }
        });
    }

    private String commandError(String action, CompanionException e) {
        String error = e.error == null ? "" : e.error;
        if ("privacy_on".equals(error) && action.startsWith("sound.")) {
            return getString(R.string.pocketpc_remote_err_privacy_sound);
        }
        if ("not_supported".equals(error) && action.startsWith("power.")) {
            return getString(R.string.pocketpc_remote_err_setting_not_supported);
        }
        if ("privacy_on".equals(error) && action.startsWith("presets.")) {
            return getString(R.string.pocketpc_remote_err_presets_privacy_on);
        }
        switch (error) {
            case "no_ddc":
                return getString(R.string.pocketpc_remote_err_no_ddc);
            case "not_supported":
                return getString(R.string.pocketpc_remote_err_not_supported);
            case "unknown_monitor":
                return getString(R.string.pocketpc_remote_err_unknown_monitor);
            case "rate_limited":
                return getString(R.string.pocketpc_remote_err_rate_limited);
            case "privacy_on":
                return getString(R.string.pocketpc_remote_err_privacy_on);
            case "remote_not_allowed":
                return getString(R.string.pocketpc_remote_not_allowed);
            case "unknown_output":
                return getString(R.string.pocketpc_remote_err_unknown_output);
            case "unknown_app":
                return getString(R.string.pocketpc_remote_err_unknown_app);
            case "no_sonar":
                return getString(R.string.pocketpc_remote_err_no_sonar);
            case "needs_update":
                return getString(R.string.pocketpc_remote_err_sonar_needs_update);
            case "no_media":
                return getString(R.string.pocketpc_remote_err_no_media);
            case "device_error":
                return getString(R.string.pocketpc_remote_err_device_error);
            case "confirm_required":
                return getString(R.string.pocketpc_remote_err_confirm_required);
            case "already_pending":
                return getString(R.string.pocketpc_remote_err_already_pending);
            case "nothing_pending":
                return getString(R.string.pocketpc_remote_err_nothing_pending);
            case "not_applied":
                // The PC says why when it knows (e.g. "Windows refused PocketPC's power request (error 5).").
                return e.detail == null ? getString(R.string.pocketpc_remote_err_not_applied) : e.detail;
            case "partly_applied":
                return getString(R.string.pocketpc_remote_err_partly_applied, e.detail == null ? "" : e.detail);
            case "unknown_schedule":
                return getString(R.string.pocketpc_remote_err_unknown_schedule);
            case "too_many_schedules":
                return getString(R.string.pocketpc_remote_err_too_many_schedules);
            case "safe_mode":
                return getString(R.string.pocketpc_remote_err_safe_mode);
            case "unknown_backup":
                return getString(R.string.pocketpc_remote_err_unknown_backup);
            case "not_pending":
                return getString(R.string.pocketpc_remote_err_not_pending);
            case "peek_off":
                return getString(R.string.pocketpc_remote_err_peek_off);
            case "capture_failed":
                return getString(R.string.pocketpc_remote_err_capture_failed);
            default:
                return getString(R.string.pocketpc_remote_err_failed, e.detail == null ? error : error + ": " + e.detail);
        }
    }

    /** Shows a short message, skipping an identical one shown moments ago (e.g. while a slider is dragged). */
    private void toast(String message) {
        if (isFinishing()) {
            return;
        }
        long now = SystemClock.elapsedRealtime();
        if (message.equals(lastToast) && now - lastToastAt < SAME_TOAST_GAP_MS) {
            return;
        }
        lastToast = message;
        lastToastAt = now;
        Toast.makeText(this, message, Toast.LENGTH_SHORT).show();
    }

    /** Sends "ping" (logged on the PC like every command) and shows the round trip. */
    private void testConnection() {
        final CompanionClient c = client;
        if (c == null) {
            return;
        }
        testButton.setEnabled(false);
        commandThread.execute(() -> {
            long start = SystemClock.elapsedRealtime();
            String failure = null;
            try {
                c.remoteCommand("ping", null);
            } catch (CompanionException e) {
                failure = e.error;
            } catch (IOException e) {
                failure = e.getMessage();
            }
            final long ms = SystemClock.elapsedRealtime() - start;
            final String error = failure;
            ui.post(() -> {
                if (isFinishing()) {
                    return;
                }
                testButton.setEnabled(client != null);
                Toast.makeText(this, error == null
                        ? getString(R.string.pocketpc_remote_test_ok, (int) ms)
                        : getString(R.string.pocketpc_remote_test_failed, error), Toast.LENGTH_SHORT).show();
            });
        });
    }
}
