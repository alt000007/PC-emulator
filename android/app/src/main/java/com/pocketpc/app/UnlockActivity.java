package com.pocketpc.app;

import android.app.Activity;
import android.app.KeyguardManager;
import android.content.Context;
import android.content.Intent;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.view.View;
import android.widget.Button;
import android.widget.ProgressBar;
import android.widget.TextView;

import com.limelight.LimeLog;
import com.limelight.R;
import com.limelight.utils.UiHelper;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;
import com.pocketpc.core.Passkey;
import com.pocketpc.core.PairedPc;

import java.io.IOException;
import java.security.GeneralSecurityException;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * The passkey screen. Four uses:
 * <ul>
 * <li>{@link #appLock}: the app opened, or came back after the "Lock after" time. Fingerprint, face or screen lock.</li>
 * <li>{@link #forPc}: a PC needs a session (the app just unlocked a while ago, the PC restarted, the session timed
 * out): sign the PC's challenge with this phone's passkey for that PC, asking the person only if needed.</li>
 * <li>{@link #fresh}: a risky action (shut down, restart, Peek, the touchpad, turning safety off…): the PC wants the
 * passkey again, so the person is always asked.</li>
 * <li>{@link #register}: once after pairing (or after the PC reset this phone's passkey): make the passkey and give
 * the PC its public half.</li>
 * </ul>
 * Answers RESULT_OK once the PC (or the app) is unlocked; the session token is then in {@link Sessions}.
 */
public class UnlockActivity extends Activity {
    private static final String EXTRA_MODE = "pocketpc.unlock.mode";
    private static final String EXTRA_PC = "pocketpc.unlock.pc";
    private static final String EXTRA_REASON = "pocketpc.unlock.reason";
    private static final int MODE_APP = 0;
    private static final int MODE_PC = 1;
    private static final int MODE_FRESH = 2;
    private static final int MODE_REGISTER = 3;
    private static final int REQUEST_CREDENTIAL = 7101;
    private static final byte[] PROBE = {0};

    public static Intent appLock(Context context) {
        return new Intent(context, UnlockActivity.class).putExtra(EXTRA_MODE, MODE_APP);
    }

    public static Intent forPc(Context context, String pcId) {
        return new Intent(context, UnlockActivity.class).putExtra(EXTRA_MODE, MODE_PC).putExtra(EXTRA_PC, pcId);
    }

    /** @param reason what the PC is about to do, from the PC's answer ("shut down the PC"), or null */
    public static Intent fresh(Context context, String pcId, String reason) {
        return new Intent(context, UnlockActivity.class).putExtra(EXTRA_MODE, MODE_FRESH).putExtra(EXTRA_PC, pcId)
                .putExtra(EXTRA_REASON, reason);
    }

    public static Intent register(Context context, String pcId) {
        return new Intent(context, UnlockActivity.class).putExtra(EXTRA_MODE, MODE_REGISTER).putExtra(EXTRA_PC, pcId);
    }

    private interface PromptResult {
        /** @param error a message to show, or null when the person just cancelled */
        void done(boolean ok, CharSequence error);
    }

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService worker = Executors.newSingleThreadExecutor();

    private int mode;
    private PairedPc pc;
    private String reason;
    private boolean finishedOk;
    private boolean busy;
    private PromptResult pendingCredential;
    private CharSequence lastPromptError;

    private TextView title;
    private TextView message;
    private ProgressBar progress;
    private Button primary;
    private Button secondary;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        UiHelper.setLocale(this);
        setContentView(R.layout.activity_pocketpc_unlock);
        UiHelper.notifyNewRootView(this);

        title = findViewById(R.id.pocketpcUnlockTitle);
        message = findViewById(R.id.pocketpcUnlockMessage);
        progress = findViewById(R.id.pocketpcUnlockProgress);
        primary = findViewById(R.id.pocketpcUnlockPrimary);
        secondary = findViewById(R.id.pocketpcUnlockSecondary);

        mode = getIntent().getIntExtra(EXTRA_MODE, MODE_APP);
        reason = getIntent().getStringExtra(EXTRA_REASON);
        if (mode != MODE_APP) {
            pc = PairedPcStore.findById(this, getIntent().getStringExtra(EXTRA_PC));
            if (pc == null) {
                setResult(RESULT_CANCELED);
                finish();
                return;
            }
        }

        switch (mode) {
            case MODE_APP:
                title.setText(R.string.pocketpc_unlock_app_title);
                message.setText(R.string.pocketpc_unlock_app_message);
                break;
            case MODE_FRESH:
                title.setText(R.string.pocketpc_unlock_fresh_title);
                message.setText(getString(R.string.pocketpc_unlock_fresh_message, pc.name,
                        reason != null ? reason : getString(R.string.pocketpc_unlock_fresh_default)));
                break;
            case MODE_REGISTER:
                title.setText(R.string.pocketpc_unlock_register_title);
                message.setText(getString(R.string.pocketpc_unlock_register_message, pc.name));
                break;
            default:
                title.setText(getString(R.string.pocketpc_unlock_pc_title, pc.name));
                message.setText(R.string.pocketpc_unlock_app_message);
                break;
        }
        start();
    }

    @Override
    protected void onRestart() {
        super.onRestart();
        // Back from the background with the lock screen still up: ask again right away.
        if (mode == MODE_APP && !finishedOk && !busy && pendingCredential == null) {
            start();
        }
    }

    @Override
    public void onBackPressed() {
        if (mode == MODE_APP) {
            AppLock.promptGone();
            moveTaskToBack(true); // the app stays locked
        } else {
            setResult(RESULT_CANCELED);
            finish();
        }
    }

    @Override
    protected void onDestroy() {
        super.onDestroy();
        worker.shutdownNow();
        if (mode == MODE_APP && !finishedOk) {
            AppLock.promptGone();
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQUEST_CREDENTIAL && pendingCredential != null) {
            PromptResult result = pendingCredential;
            pendingCredential = null;
            result.done(resultCode == RESULT_OK, null);
        }
    }

    // ---- Flow ----

    private void start() {
        if (mode == MODE_APP) {
            if (!PasskeyStore.phoneHasScreenLock(this)) {
                showNoScreenLock(true);
                return;
            }
            showBusy(null);
            promptUser(getString(R.string.pocketpc_unlock_app_title), null, (ok, error) -> {
                if (ok) {
                    Sessions.unlockAllSilently(this);
                    succeed();
                } else {
                    showRetry(error != null ? error.toString() : getString(R.string.pocketpc_unlock_cancelled), false);
                }
            });
            return;
        }
        runPc();
    }

    private void runPc() {
        showBusy(getString(R.string.pocketpc_unlock_connecting, pc.name));
        worker.execute(() -> {
            try {
                boolean register = mode == MODE_REGISTER;
                if ((register || !PasskeyStore.hasKey(pc.pcId)) && !PasskeyStore.phoneHasScreenLock(this)) {
                    ui.post(() -> showNoScreenLock(false));
                    return;
                }
                CompanionClient client = CompanionClient.connectFirstReachable(
                        DeviceIdentity.get(), pc.hostsToTry(Networks.mayBeHome(this)), pc.port, pc.serverFingerprint);
                if (!register && !PasskeyStore.hasKey(pc.pcId)) {
                    if (client.authStatus().registered) {
                        ui.post(() -> showRetry(getString(R.string.pocketpc_unlock_lost, pc.name), true));
                        return;
                    }
                    register = true; // the PC reset it, or it was never set up: make one now
                }
                if (register) {
                    registerWith(client);
                } else {
                    unlockWith(client);
                }
            } catch (PasskeyStore.LostException e) {
                ui.post(() -> showRetry(getString(R.string.pocketpc_unlock_lost, pc.name), true));
            } catch (CompanionException e) {
                ui.post(() -> showRetry(describe(e), true));
            } catch (IOException e) {
                ui.post(() -> showRetry(getString(R.string.pocketpc_unlock_unreachable, pc.name, e.getMessage()), true));
            } catch (GeneralSecurityException e) {
                ui.post(() -> showRetry(getString(R.string.pocketpc_error_keystore, e.getMessage()), true));
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
            }
        });
    }

    /** Runs on the worker. */
    private void unlockWith(CompanionClient client)
            throws IOException, CompanionException, GeneralSecurityException, InterruptedException {
        Passkey.Signer signer = PasskeyStore.signer(pc.pcId);
        CharSequence promptTitle = mode == MODE_FRESH ? getString(R.string.pocketpc_unlock_fresh_title)
                : getString(R.string.pocketpc_unlock_pc_title, pc.name);
        CharSequence promptSubtitle = mode == MODE_FRESH && reason != null ? reason : null;
        if (!makeUsable(signer, mode == MODE_FRESH, promptTitle, promptSubtitle)) {
            ui.post(() -> showRetry(lastPromptError != null ? lastPromptError.toString()
                    : getString(R.string.pocketpc_unlock_cancelled), true));
            return;
        }
        ui.post(() -> showBusy(getString(R.string.pocketpc_unlock_working)));
        try {
            client.unlock(pc.deviceId, signer);
        } catch (CompanionException e) {
            if (e.needsPasskey()) {
                // The PC reset this phone's passkey from its tray menu: set up a new one.
                ui.post(() -> showBusy(getString(R.string.pocketpc_unlock_pc_reset, pc.name)));
                registerWith(client);
                return;
            }
            throw e;
        }
        Sessions.put(pc.pcId, client.sessionToken());
        ui.post(this::succeed);
    }

    /** Runs on the worker. */
    private void registerWith(CompanionClient client)
            throws IOException, CompanionException, GeneralSecurityException, InterruptedException {
        Passkey.Signer signer = PasskeyStore.create(pc.pcId);
        if (!makeUsable(signer, false, getString(R.string.pocketpc_unlock_register_title), pc.name)) {
            PasskeyStore.delete(pc.pcId);
            ui.post(() -> showRetry(lastPromptError != null ? lastPromptError.toString()
                    : getString(R.string.pocketpc_unlock_cancelled), true));
            return;
        }
        ui.post(() -> showBusy(getString(R.string.pocketpc_unlock_registering, pc.name)));
        try {
            client.registerPasskey(pc.deviceId, signer);
        } catch (CompanionException e) {
            PasskeyStore.delete(pc.pcId);
            if ("passkey_already_registered".equals(e.error)) {
                ui.post(() -> showRetry(getString(R.string.pocketpc_unlock_already_registered, pc.name), true));
                return;
            }
            throw e;
        }
        Sessions.put(pc.pcId, client.sessionToken());
        LimeLog.info("PocketPC: passkey registered with " + pc.name);
        ui.post(this::succeed);
    }

    /**
     * Makes the passkey usable for the next few seconds, asking the person if needed (always when {@code forceAsk}).
     * Runs on the worker. False when they cancelled or the prompt failed ({@link #lastPromptError}).
     */
    private boolean makeUsable(Passkey.Signer signer, boolean forceAsk, CharSequence promptTitle, CharSequence subtitle)
            throws GeneralSecurityException, InterruptedException {
        lastPromptError = null;
        if (!forceAsk) {
            try {
                signer.sign(PROBE);
                return true;
            } catch (PasskeyStore.NeedsUserException e) {
                // ask below
            }
        }
        if (!askUser(promptTitle, subtitle, false)) {
            return false;
        }
        try {
            signer.sign(PROBE);
            return true;
        } catch (PasskeyStore.NeedsUserException e) {
            // Some face unlocks are too weak to unlock keys: use the screen lock (PIN, pattern, password) instead.
            if (!askUser(promptTitle, subtitle, true)) {
                return false;
            }
            signer.sign(PROBE);
            return true;
        }
    }

    /** Shows the prompt on the UI thread and waits for the answer (worker thread). */
    private boolean askUser(CharSequence promptTitle, CharSequence subtitle, boolean screenLockOnly) throws InterruptedException {
        CountDownLatch answered = new CountDownLatch(1);
        boolean[] ok = {false};
        ui.post(() -> {
            if (isFinishing() || isDestroyed()) {
                answered.countDown();
                return;
            }
            PromptResult result = (success, error) -> {
                ok[0] = success;
                lastPromptError = error;
                answered.countDown();
            };
            if (screenLockOnly) {
                confirmCredential(promptTitle, subtitle, result);
            } else {
                promptUser(promptTitle, subtitle, result);
            }
        });
        answered.await();
        return ok[0];
    }

    private void succeed() {
        finishedOk = true;
        AppLock.unlocked(); // any fingerprint, face or screen lock check unlocks the app too
        setResult(RESULT_OK);
        finish();
    }

    // ---- The phone's own unlock (UI thread) ----

    /** Fingerprint, face or screen lock: BiometricPrompt where the phone has it, else the screen lock. */
    private void promptUser(CharSequence promptTitle, CharSequence subtitle, PromptResult result) {
        UserCheck.prompt(this, promptTitle, subtitle, new UserCheck.Callback() {
            @Override
            public void done(boolean ok, CharSequence error) {
                result.done(ok, error);
            }

            @Override
            public void useScreenLock() {
                confirmCredential(promptTitle, subtitle, result);
            }
        });
    }

    /** The phone's own PIN, pattern or password screen. */
    @SuppressWarnings("deprecation")
    private void confirmCredential(CharSequence promptTitle, CharSequence subtitle, PromptResult result) {
        KeyguardManager keyguard = getSystemService(KeyguardManager.class);
        Intent intent = keyguard == null ? null : keyguard.createConfirmDeviceCredentialIntent(promptTitle, subtitle);
        if (intent == null) {
            result.done(false, getString(R.string.pocketpc_unlock_no_screen_lock));
            return;
        }
        pendingCredential = result;
        startActivityForResult(intent, REQUEST_CREDENTIAL);
    }

    // ---- Screen states ----

    private void showBusy(String text) {
        busy = true;
        progress.setVisibility(View.VISIBLE);
        if (text != null) {
            message.setText(text);
        }
        primary.setVisibility(View.GONE);
        secondary.setVisibility(View.GONE);
    }

    private void showRetry(String text, boolean cancellable) {
        busy = false;
        progress.setVisibility(View.GONE);
        message.setText(text);
        primary.setVisibility(View.VISIBLE);
        primary.setText(mode == MODE_APP ? R.string.pocketpc_unlock_button : R.string.pocketpc_unlock_try_again);
        primary.setOnClickListener(v -> start());
        secondary.setVisibility(View.VISIBLE);
        secondary.setText(cancellable ? R.string.pocketpc_unlock_cancel : R.string.pocketpc_unlock_close);
        secondary.setOnClickListener(v -> onBackPressed());
    }

    private void showNoScreenLock(boolean appLock) {
        busy = false;
        progress.setVisibility(View.GONE);
        message.setText(appLock ? R.string.pocketpc_unlock_no_screen_lock_app : R.string.pocketpc_unlock_no_screen_lock);
        primary.setVisibility(View.VISIBLE);
        primary.setText(R.string.pocketpc_unlock_open_settings);
        primary.setOnClickListener(v -> {
            try {
                startActivity(new Intent(Settings.ACTION_SECURITY_SETTINGS));
            } catch (RuntimeException e) {
                startActivity(new Intent(Settings.ACTION_SETTINGS));
            }
        });
        secondary.setVisibility(View.VISIBLE);
        if (appLock) {
            // Without a screen lock nothing can prove who holds the phone, and the PCs refuse commands anyway.
            secondary.setText(R.string.pocketpc_unlock_continue_without);
            secondary.setOnClickListener(v -> succeed());
        } else {
            secondary.setText(R.string.pocketpc_unlock_cancel);
            secondary.setOnClickListener(v -> onBackPressed());
        }
    }

    private String describe(CompanionException e) {
        if (e.isNotPaired()) {
            return getString(R.string.pocketpc_error_not_paired);
        }
        switch (e.error == null ? "" : e.error) {
            case "bad_signature":
                return getString(R.string.pocketpc_unlock_bad_signature, pc.name);
            case "invalid_challenge":
                return getString(R.string.pocketpc_unlock_slow);
            case "passkey_already_registered":
                return getString(R.string.pocketpc_unlock_already_registered, pc.name);
            default:
                return getString(R.string.pocketpc_unlock_failed, e.detail != null ? e.error + ": " + e.detail : e.error);
        }
    }
}
