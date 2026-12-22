package com.pocketpc.app;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.TrafficStats;
import android.os.Process;
import android.preference.PreferenceManager;

import com.limelight.R;
import com.pocketpc.core.PairedPc;

import java.util.Locale;

/**
 * Which network the phone uses to reach the PC (home Wi-Fi, or Tailscale over mobile data or another Wi-Fi), and how
 * much data PocketPC used, for the badge on the Remote and touchpad screens and the mobile-data saver.
 */
public final class Networks {
    /** Setting: on mobile data, cap streams and send touchpad updates less often (on by default). */
    public static final String PREF_MOBILE_SAVER = "pocketpc_mobile_saver";
    /** Stream limits while the saver applies. */
    public static final int SAVER_MAX_BITRATE_KBPS = 4000;
    public static final int SAVER_MAX_FPS = 30;

    private Networks() {
    }

    /**
     * True when the phone is on Wi-Fi or Ethernet, so it may be home: home addresses are tried first. On mobile data
     * only, Tailscale is tried first. Tailscale's own VPN network is left out of the question.
     */
    public static boolean mayBeHome(Context context) {
        try {
            ConnectivityManager cm = context.getSystemService(ConnectivityManager.class);
            if (cm == null) {
                return true;
            }
            boolean anyNetwork = false;
            for (Network network : cm.getAllNetworks()) {
                NetworkCapabilities caps = cm.getNetworkCapabilities(network);
                if (caps == null || caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
                    continue;
                }
                anyNetwork = true;
                if (caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                        || caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)) {
                    return true;
                }
            }
            return !anyNetwork;
        } catch (RuntimeException e) {
            return true; // can't tell: home first, as before
        }
    }

    /** True when the phone's internet goes over mobile data (or another metered network) right now. */
    public static boolean onMobileData(Context context) {
        try {
            ConnectivityManager cm = context.getSystemService(ConnectivityManager.class);
            if (cm == null) {
                return false;
            }
            for (Network network : cm.getAllNetworks()) {
                NetworkCapabilities caps = cm.getNetworkCapabilities(network);
                if (caps == null || caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
                    continue;
                }
                if (caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                        || caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)) {
                    return false;
                }
                if (caps.hasTransport(NetworkCapabilities.TRANSPORT_CELLULAR)) {
                    return true;
                }
            }
            return cm.isActiveNetworkMetered();
        } catch (RuntimeException e) {
            return false;
        }
    }

    /** The mobile-data saver applies now: on mobile data and not switched off in the settings. */
    public static boolean saverActive(Context context) {
        return onMobileData(context)
                && PreferenceManager.getDefaultSharedPreferences(context).getBoolean(PREF_MOBILE_SAVER, true);
    }

    /** "Home network", "Tailscale (mobile data)", "Tailscale (Wi-Fi)". */
    public static String describe(Context context, String host) {
        boolean tailscale = PairedPc.isTailscaleAddress(host);
        boolean mobile = onMobileData(context);
        if (!tailscale) {
            return context.getString(R.string.pocketpc_net_home);
        }
        return context.getString(mobile ? R.string.pocketpc_net_tailscale_mobile : R.string.pocketpc_net_tailscale_wifi);
    }

    /** Bytes this app sent and received since the phone started (all of PocketPC and the stream), or -1. */
    public static long appBytes() {
        long rx = TrafficStats.getUidRxBytes(Process.myUid());
        long tx = TrafficStats.getUidTxBytes(Process.myUid());
        if (rx == TrafficStats.UNSUPPORTED || tx == TrafficStats.UNSUPPORTED) {
            return -1;
        }
        return rx + tx;
    }

    /** 850 KB, 12.4 MB, 1.2 GB. */
    public static String formatBytes(long bytes) {
        if (bytes < 0) {
            return "?";
        }
        if (bytes < 1024 * 1024) {
            return String.format(Locale.getDefault(), "%d KB", Math.max(1, bytes / 1024));
        }
        if (bytes < 1024L * 1024 * 1024) {
            return String.format(Locale.getDefault(), "%.1f MB", bytes / (1024.0 * 1024));
        }
        return String.format(Locale.getDefault(), "%.2f GB", bytes / (1024.0 * 1024 * 1024));
    }

    /** Counts this app's data from now on (all of it: commands, the touchpad, Peek, the stream). */
    public static final class Meter {
        private final long start = appBytes();

        public long used() {
            long now = appBytes();
            return start < 0 || now < 0 ? -1 : now - start;
        }
    }
}
