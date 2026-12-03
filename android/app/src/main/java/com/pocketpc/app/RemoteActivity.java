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

import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.security.GeneralSecurityException;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * The Remote tab: control the paired PC's screens, sound and power, at home or through Tailscale.
 * <p>
 * While this screen is visible it keeps one live connection to the PC (mutual TLS, like everything
 * else); the PC pushes every change, so nothing is polled. Leaving the screen closes the connection,
 * which also lets the PC stop gathering status. If the connection drops it is re-opened with backoff.
 * <p>
 * Feature sections (screens, privacy mode, sound, power, status) are filled in by the later steps;
 * a section the PC doesn't offer yet says so.
 */
public class RemoteActivity extends Activity {
    private static final String PREFS = "pocketpc_remote";
    private static final String KEY_LAST_PC = "last_pc";
    private static final int COLOR_OK = Color.rgb(46, 160, 67);
    private static final int COLOR_WAIT = Color.rgb(210, 150, 0);
    private static final int COLOR_ERROR = Color.rgb(200, 60, 50);

    /** Known sections, in screen order, with their titles. */
    private static final String[] SECTION_KEYS = {"display", "privacy", "sound", "power", "status"};
    private static final int[] SECTION_TITLES = {
            R.string.pocketpc_remote_display,
            R.string.pocketpc_remote_privacy,
            R.string.pocketpc_remote_sound,
            R.string.pocketpc_remote_power,
            R.string.pocketpc_remote_status,
    };

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService commands = Executors.newSingleThreadExecutor();

    /** Bumped whenever the live connection should stop (screen hidden, PC changed); stale threads check it. */
    private volatile int generation;
    private volatile LiveStream live;
    private volatile CompanionClient client;
    private Thread liveThread;

    private PairedPc pc;
    private JSONObject sections = new JSONObject();

    private TextView pcName;
    private Button changePc;
    private TextView dot;
    private TextView connection;
    private Button pairButton;
    private Button testButton;
    private LinearLayout sectionContainer;
    private TextView[] sectionBodies;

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

        changePc.setOnClickListener(v -> choosePc());
        pairButton.setOnClickListener(v -> startActivity(new Intent(this, PairActivity.class)));
        testButton.setOnClickListener(v -> testConnection());

        buildSections();
    }

    @Override
    protected void onStart() {
        super.onStart();
        pc = pickPc();
        showPc();
        if (pc != null) {
            connect();
        }
    }

    @Override
    protected void onStop() {
        super.onStop();
        disconnect();
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        commands.shutdownNow();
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
        changePc.setVisibility(PairedPcStore.all(this).size() > 1 ? View.VISIBLE : View.GONE);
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
        new AlertDialog.Builder(this)
                .setTitle(R.string.pocketpc_remote_choose_pc)
                .setItems(names, (d, which) -> {
                    disconnect();
                    pc = pcs.get(which);
                    getSharedPreferences(PREFS, MODE_PRIVATE).edit().putString(KEY_LAST_PC, pc.pcId).apply();
                    sections = new JSONObject();
                    renderSections();
                    showPc();
                    connect();
                })
                .show();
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
    }

    private boolean isCurrent(int gen) {
        return gen == generation;
    }

    /** Runs on the live thread until the screen is hidden or the PC no longer trusts this phone. */
    private void runLive(int gen, PairedPc target) {
        long backoffMs = 2000;
        while (isCurrent(gen)) {
            long retryInMs = backoffMs;
            try {
                CompanionClient c = CompanionClient.connectFirstReachable(
                        DeviceIdentity.get(), target.hosts, target.port, target.serverFingerprint);
                if (!c.host().equals(target.hosts.get(0))) {
                    PairedPcStore.save(this, target.withPreferredHost(c.host()));
                }

                LiveStream stream = c.openLive();
                live = stream;
                if (!isCurrent(gen)) {
                    stream.close();
                    return;
                }
                client = c;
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
    }

    private void onLiveEvent(LiveEvent event) {
        if (LiveEvent.SNAPSHOT.equals(event.name)) {
            sections = event.sections();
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
        }
        renderSections();
    }

    private void onNotPaired() {
        showProblem(getString(R.string.pocketpc_error_not_paired));
        pairButton.setVisibility(View.VISIBLE);
        sections = new JSONObject();
        renderSections();
    }

    private void showProblem(String message) {
        showConnection(COLOR_ERROR, message);
        testButton.setEnabled(false);
    }

    private void showConnection(int color, String text) {
        dot.setTextColor(color);
        connection.setText(text);
    }

    // ---- Sections ----

    private void buildSections() {
        sectionBodies = new TextView[SECTION_KEYS.length];
        float density = getResources().getDisplayMetrics().density;
        for (int i = 0; i < SECTION_KEYS.length; i++) {
            TextView title = new TextView(this);
            title.setText(SECTION_TITLES[i]);
            title.setTextAppearance(android.R.style.TextAppearance_Medium);
            title.setPadding(0, (int) (20 * density), 0, (int) (4 * density));
            sectionContainer.addView(title);

            TextView body = new TextView(this);
            sectionContainer.addView(body);
            sectionBodies[i] = body;
        }
        renderSections();
    }

    /** Step 1: every section is a placeholder; the following steps replace them with real controls. */
    private void renderSections() {
        for (int i = 0; i < SECTION_KEYS.length; i++) {
            sectionBodies[i].setText(sections.has(SECTION_KEYS[i])
                    ? R.string.pocketpc_remote_available_on_pc
                    : R.string.pocketpc_remote_coming);
        }
    }

    // ---- Commands ----

    /** Sends "ping" (logged on the PC like every command) and shows the round trip. */
    private void testConnection() {
        final CompanionClient c = client;
        if (c == null) {
            return;
        }
        testButton.setEnabled(false);
        commands.execute(() -> {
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
