package com.pocketpc.core;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

/** A PC this phone paired with. Stored on the phone; contains no secrets. */
public final class PairedPc {
    public final String pcId;
    public final String name;
    public final List<String> hosts;
    public final int port;
    public final String serverFingerprint;
    public final String deviceId;
    public final int sunshineHttpPort;
    /** Moonlight's computer uuid (Sunshine's unique id) once streaming pairing finished, else null. */
    public final String moonlightUuid;
    public final long pairedAtMillis;

    /** At most this many addresses are kept for a PC. */
    public static final int MAX_HOSTS = 8;

    public PairedPc(String pcId, String name, List<String> hosts, int port, String serverFingerprint,
                    String deviceId, int sunshineHttpPort, String moonlightUuid, long pairedAtMillis) {
        this.pcId = pcId;
        this.name = name;
        this.hosts = Collections.unmodifiableList(new ArrayList<>(hosts));
        this.port = port;
        this.serverFingerprint = serverFingerprint;
        this.deviceId = deviceId;
        this.sunshineHttpPort = sunshineHttpPort;
        this.moonlightUuid = moonlightUuid;
        this.pairedAtMillis = pairedAtMillis;
    }

    public PairedPc withMoonlightUuid(String uuid) {
        return new PairedPc(pcId, name, hosts, port, serverFingerprint, deviceId, sunshineHttpPort, uuid, pairedAtMillis);
    }

    /**
     * Moves the host that just worked to the front of its kind, so it's tried first next time. Home-network
     * addresses always stay ahead of Tailscale ones: Tailscale works at home too, and connecting through it there
     * would make the phone think it's away.
     */
    public PairedPc withPreferredHost(String host) {
        List<String> reordered = new ArrayList<>();
        reordered.add(host);
        for (String h : hosts) {
            if (!h.equals(host)) {
                reordered.add(h);
            }
        }
        return withHosts(homeFirst(reordered));
    }

    /**
     * Adds the addresses the PC reported that this phone doesn't know yet: its Tailscale address once Tailscale runs
     * on the PC, or a new home-network address. Only home-network (10/8, 172.16/12, 192.168/16) and Tailscale IPv4
     * addresses are taken, at most {@link #MAX_HOSTS} in all. Returns this object when nothing changed.
     */
    public PairedPc withLearnedHosts(List<String> reported) {
        List<String> merged = new ArrayList<>(hosts);
        for (String h : reported) {
            if (merged.size() >= MAX_HOSTS) {
                break;
            }
            if (h != null && isHomeOrTailscaleIpv4(h) && !merged.contains(h)) {
                merged.add(h);
            }
        }
        return merged.size() == hosts.size() ? this : withHosts(homeFirst(merged));
    }

    /**
     * The order to try this PC's addresses in. On Wi-Fi or Ethernet ({@code mayBeHome}) home-network addresses come
     * first, so at home the phone connects directly. On mobile data Tailscale comes first: home addresses can't
     * answer there, and each would cost a connection timeout.
     */
    public List<String> hostsToTry(boolean mayBeHome) {
        List<String> home = new ArrayList<>();
        List<String> tailscale = new ArrayList<>();
        for (String h : hosts) {
            (isTailscaleAddress(h) ? tailscale : home).add(h);
        }
        List<String> order = new ArrayList<>(mayBeHome ? home : tailscale);
        order.addAll(mayBeHome ? tailscale : home);
        return order;
    }

    /** The PC's Tailscale addresses this phone knows (empty until Tailscale runs on the PC). */
    public List<String> tailscaleHosts() {
        List<String> tailscale = new ArrayList<>();
        for (String h : hosts) {
            if (isTailscaleAddress(h)) {
                tailscale.add(h);
            }
        }
        return tailscale;
    }

    private PairedPc withHosts(List<String> newHosts) {
        return new PairedPc(pcId, name, newHosts, port, serverFingerprint, deviceId, sunshineHttpPort, moonlightUuid, pairedAtMillis);
    }

    private static List<String> homeFirst(List<String> list) {
        List<String> home = new ArrayList<>();
        List<String> tailscale = new ArrayList<>();
        for (String h : list) {
            (isTailscaleAddress(h) ? tailscale : home).add(h);
        }
        home.addAll(tailscale);
        return home;
    }

    /** Home-network (RFC 1918) or Tailscale IPv4 address, written as four numbers. */
    static boolean isHomeOrTailscaleIpv4(String host) {
        String[] parts = host.trim().split("\\.");
        if (parts.length != 4) {
            return false;
        }
        int[] b = new int[4];
        try {
            for (int i = 0; i < 4; i++) {
                if (parts[i].isEmpty() || parts[i].length() > 3) {
                    return false;
                }
                b[i] = Integer.parseInt(parts[i]);
                if (b[i] < 0 || b[i] > 255) {
                    return false;
                }
            }
        } catch (NumberFormatException e) {
            return false;
        }
        return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
    }

    /**
     * True for Tailscale addresses (100.64.0.0/10 and fd7a:115c:a1e0::/48): the phone reached the PC
     * through the private Tailscale network rather than the home network.
     */
    public static boolean isTailscaleAddress(String host) {
        if (host == null) {
            return false;
        }
        String h = host.trim().toLowerCase(java.util.Locale.ROOT);
        if (h.startsWith("[") && h.endsWith("]")) {
            h = h.substring(1, h.length() - 1);
        }
        if (h.startsWith("fd7a:115c:a1e0:")) {
            return true;
        }
        String[] parts = h.split("\\.");
        if (parts.length != 4) {
            return false;
        }
        try {
            int first = Integer.parseInt(parts[0]);
            int second = Integer.parseInt(parts[1]);
            return first == 100 && second >= 64 && second <= 127;
        } catch (NumberFormatException e) {
            return false;
        }
    }

    public JSONObject toJson() throws JSONException {
        return new JSONObject()
                .put("pcId", pcId)
                .put("name", name)
                .put("hosts", new JSONArray(hosts))
                .put("port", port)
                .put("serverFingerprint", serverFingerprint)
                .put("deviceId", deviceId)
                .put("sunshineHttpPort", sunshineHttpPort)
                .put("moonlightUuid", moonlightUuid == null ? JSONObject.NULL : moonlightUuid)
                .put("pairedAt", pairedAtMillis);
    }

    public static PairedPc fromJson(JSONObject json) throws JSONException {
        JSONArray hostArray = json.getJSONArray("hosts");
        List<String> hosts = new ArrayList<>();
        for (int i = 0; i < hostArray.length(); i++) {
            hosts.add(hostArray.getString(i));
        }
        return new PairedPc(
                json.getString("pcId"),
                json.getString("name"),
                hosts,
                json.getInt("port"),
                json.getString("serverFingerprint"),
                json.getString("deviceId"),
                json.optInt("sunshineHttpPort", 47989),
                json.isNull("moonlightUuid") ? null : json.optString("moonlightUuid", null),
                json.optLong("pairedAt", 0));
    }
}
