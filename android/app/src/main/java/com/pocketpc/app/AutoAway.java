package com.pocketpc.app;

import android.app.PendingIntent;
import android.app.job.JobInfo;
import android.app.job.JobScheduler;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.ConnectivityManager;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.os.Build;

import com.limelight.LimeLog;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;
import com.pocketpc.core.PairedPc;

import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.security.GeneralSecurityException;
import java.util.ArrayList;
import java.util.List;

/**
 * Auto-Away (off by default): when the phone leaves home, the PC switches to the Away preset.
 * <p>
 * "Home" means the phone reaches the PC on its home network address. Android tells the app when the phone joins a
 * network (no polling, no location). Five minutes later a check runs: if the PC is no longer reachable at home but is
 * through Tailscale, and the phone was home before, it sends Away once. Coming home only notes that the phone is
 * home again; it never turns privacy mode off.
 */
final class AutoAway {
    private static final String PREFS = "pocketpc_auto_away";
    private static final String KEY_PC = "pc";
    private static final String KEY_HOME = "home";
    private static final String KEY_LAST_AWAY = "last_away";
    private static final int JOB_ID = 0x50435241; // "PCRA"
    private static final long CHECK_DELAY_MS = 5 * 60 * 1000L;
    static final String ACTION_NETWORK = "com.pocketpc.app.AUTO_AWAY_NETWORK";

    private AutoAway() {
    }

    private static SharedPreferences prefs(Context context) {
        return context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
    }

    /** The PC auto-Away is on for, or null when it's off. */
    static String pcId(Context context) {
        return prefs(context).getString(KEY_PC, null);
    }

    static boolean hasTailscale(PairedPc pc) {
        for (String host : pc.hosts) {
            if (PairedPc.isTailscaleAddress(host)) {
                return true;
            }
        }
        return false;
    }

    /**
     * Switches auto-Away on for {@code pc} (off for any other PC) or off.
     *
     * @param atHome whether the phone is reaching the PC on the home network right now
     */
    static void set(Context context, PairedPc pc, boolean on, boolean atHome) {
        if (on) {
            prefs(context).edit().putString(KEY_PC, pc.pcId).putBoolean(KEY_HOME, atHome).apply();
            register(context);
        } else {
            prefs(context).edit().remove(KEY_PC).remove(KEY_HOME).apply();
            unregister(context);
        }
    }

    /** The Remote screen connected on the home network: the phone is home (privacy mode is left as it is). */
    static void markHome(Context context, String pcId) {
        if (pcId.equals(pcId(context))) {
            prefs(context).edit().putBoolean(KEY_HOME, true).apply();
        }
    }

    /** After a restart or an app update Android forgets the network listener: ask again (only when on). */
    static void ensureRegistered(Context context) {
        if (pcId(context) != null) {
            register(context);
        }
    }

    private static PendingIntent networkIntent(Context context) {
        Intent intent = new Intent(context, AutoAwayReceiver.class).setAction(ACTION_NETWORK);
        // Android adds the network to the intent, so it must be mutable from Android 12 on; it's explicit (our receiver).
        int flags = PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0);
        return PendingIntent.getBroadcast(context, 0, intent, flags);
    }

    private static void register(Context context) {
        try {
            ConnectivityManager cm = context.getSystemService(ConnectivityManager.class);
            NetworkRequest request = new NetworkRequest.Builder()
                    .addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)
                    .build();
            cm.registerNetworkCallback(request, networkIntent(context));
        } catch (RuntimeException e) {
            LimeLog.warning("PocketPC auto-Away: couldn't listen for network changes: " + e.getMessage());
        }
    }

    private static void unregister(Context context) {
        try {
            context.getSystemService(ConnectivityManager.class).unregisterNetworkCallback(networkIntent(context));
        } catch (RuntimeException e) {
            // wasn't registered
        }
        context.getSystemService(JobScheduler.class).cancel(JOB_ID);
    }

    /** A network came up: check in 5 minutes (a newer change replaces the waiting check). */
    static void scheduleCheck(Context context) {
        if (pcId(context) == null) {
            return;
        }
        JobInfo job = new JobInfo.Builder(JOB_ID, new ComponentName(context, AutoAwayJob.class))
                .setMinimumLatency(CHECK_DELAY_MS)
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY)
                .build();
        context.getSystemService(JobScheduler.class).schedule(job);
    }

    /** Runs on a background thread: home → nothing; away through Tailscale after being home → Away, once. */
    static void check(Context context) {
        SharedPreferences prefs = prefs(context);
        String pcId = prefs.getString(KEY_PC, null);
        if (pcId == null) {
            return;
        }
        PairedPc pc = PairedPcStore.findById(context, pcId);
        if (pc == null) {
            set(context, null, false, false); // the PC was forgotten
            return;
        }

        List<String> home = new ArrayList<>();
        List<String> tailscale = new ArrayList<>();
        for (String host : pc.hosts) {
            (PairedPc.isTailscaleAddress(host) ? tailscale : home).add(host);
        }

        try {
            DeviceIdentity identity = DeviceIdentity.get();
            if (!home.isEmpty()) {
                try {
                    CompanionClient.connectFirstReachable(identity, home, pc.port, pc.serverFingerprint);
                    prefs.edit().putBoolean(KEY_HOME, true).apply();
                    return;
                } catch (IOException notHome) {
                    // not on the home network (or the PC is off): see below
                }
            }
            if (!prefs.getBoolean(KEY_HOME, false) || tailscale.isEmpty()) {
                return; // Away was sent already, or the phone hasn't been home since
            }

            CompanionClient client = CompanionClient.connectFirstReachable(identity, tailscale, pc.port, pc.serverFingerprint);
            client.remoteCommand("presets.apply", new JSONObject().put("preset", "away").put("auto", true));
            prefs.edit().putBoolean(KEY_HOME, false).putLong(KEY_LAST_AWAY, System.currentTimeMillis()).apply();
            LimeLog.info("PocketPC auto-Away: left home, Away applied on " + pc.name);
        } catch (IOException e) {
            LimeLog.info("PocketPC auto-Away: PC not reachable (" + e.getMessage() + "); trying again at the next network change");
        } catch (CompanionException e) {
            LimeLog.warning("PocketPC auto-Away: the PC refused (" + e.error + ")");
        } catch (GeneralSecurityException | JSONException e) {
            LimeLog.warning("PocketPC auto-Away: " + e.getMessage());
        }
    }
}
