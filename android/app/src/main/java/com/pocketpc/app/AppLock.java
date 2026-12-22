package com.pocketpc.app;

import android.app.Activity;
import android.app.Application;
import android.content.Context;
import android.content.Intent;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.preference.PreferenceManager;

/**
 * The app's passkey lock. Once this phone has a passkey for any PC, opening the app, or coming back to it after it was
 * in the background for longer than the "Lock after" setting, shows {@link UnlockActivity} (fingerprint, face or
 * screen lock) over whatever screen it was on. Locking also forgets every PC session and tells the PCs, so a stolen
 * phone with PocketPC open in the background still has to unlock again; the PC on its side ends sessions that went
 * quiet for 10 minutes.
 */
public final class AppLock implements Application.ActivityLifecycleCallbacks {
    /** Setting: seconds in the background before the app locks ("0" = as soon as it leaves the screen). */
    public static final String PREF_LOCK_AFTER = "pocketpc_lock_after";
    public static final int DEFAULT_LOCK_AFTER_SECONDS = 300;
    /** How often open sessions are kept alive while the app is on screen (the PC's idle limit is 10 minutes). */
    private static final long KEEP_ALIVE_MS = 4 * 60 * 1000;

    private static AppLock instance;

    private final Application app;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Runnable keepAlive = new Runnable() {
        @Override
        public void run() {
            Thread thread = new Thread(() -> Sessions.keepAlive(app), "PocketPC-keepalive");
            thread.setDaemon(true);
            thread.start();
            main.postDelayed(this, KEEP_ALIVE_MS);
        }
    };
    private int started;
    private long backgroundSince = -1;
    /** Locked until the person unlocks; true when the app process starts. */
    private boolean locked = true;
    private boolean prompting;

    private AppLock(Application app) {
        this.app = app;
    }

    /** Called once by the application. */
    public static synchronized void install(Application app) {
        if (instance == null) {
            instance = new AppLock(app);
            app.registerActivityLifecycleCallbacks(instance);
        }
    }

    /** Whether the lock applies (this phone registered a passkey with a PC) and the app is locked right now. */
    public static boolean isLocked() {
        return instance != null && instance.locked && PasskeyStore.anyKey();
    }

    /** The person unlocked (fingerprint, face or screen lock in {@link UnlockActivity}). */
    static void unlocked() {
        if (instance != null) {
            instance.locked = false;
            instance.prompting = false;
            instance.main.removeCallbacks(instance.keepAlive);
            instance.main.postDelayed(instance.keepAlive, KEEP_ALIVE_MS);
        }
    }

    /** The lock screen went away without unlocking (the person left the app): ask again when it comes back. */
    static void promptGone() {
        if (instance != null) {
            instance.prompting = false;
        }
    }

    /** "Lock now" (Remote screen): ends every session and shows the lock screen. */
    public static void lockNow(Activity from) {
        if (instance != null) {
            instance.lock();
            instance.showPrompt(from);
        }
    }

    /** The "Lock after" setting in milliseconds. */
    public static long lockAfterMillis(Context context) {
        String value = PreferenceManager.getDefaultSharedPreferences(context)
                .getString(PREF_LOCK_AFTER, Integer.toString(DEFAULT_LOCK_AFTER_SECONDS));
        try {
            return Math.max(0, Integer.parseInt(value)) * 1000L;
        } catch (NumberFormatException e) {
            return DEFAULT_LOCK_AFTER_SECONDS * 1000L;
        }
    }

    private void lock() {
        locked = true;
        main.removeCallbacks(keepAlive);
        Sessions.lockAll(app);
    }

    private void showPrompt(Activity over) {
        if (prompting || over instanceof UnlockActivity || !PasskeyStore.anyKey()) {
            return;
        }
        prompting = true;
        Intent intent = UnlockActivity.appLock(over);
        intent.addFlags(Intent.FLAG_ACTIVITY_NO_ANIMATION);
        over.startActivity(intent);
    }

    @Override
    public void onActivityStarted(Activity activity) {
        started++;
        if (started == 1 && backgroundSince >= 0) {
            long away = SystemClock.elapsedRealtime() - backgroundSince;
            backgroundSince = -1;
            if (!locked && away >= lockAfterMillis(app)) {
                lock();
            } else if (!locked) {
                main.removeCallbacks(keepAlive);
                main.post(keepAlive);
            }
        }
    }

    @Override
    public void onActivityResumed(Activity activity) {
        if (locked) {
            showPrompt(activity);
        }
    }

    @Override
    public void onActivityStopped(Activity activity) {
        started = Math.max(0, started - 1);
        if (started == 0) {
            backgroundSince = SystemClock.elapsedRealtime();
            main.removeCallbacks(keepAlive);
            if (!locked && lockAfterMillis(app) == 0) {
                lock();
            }
        }
    }

    @Override
    public void onActivityCreated(Activity activity, Bundle savedInstanceState) {
    }

    @Override
    public void onActivityPaused(Activity activity) {
    }

    @Override
    public void onActivitySaveInstanceState(Activity activity, Bundle outState) {
    }

    @Override
    public void onActivityDestroyed(Activity activity) {
    }
}
