package com.pocketpc.core;

import java.net.Inet4Address;
import java.net.Inet6Address;
import java.net.InetAddress;
import java.net.UnknownHostException;
import java.util.ArrayList;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Locale;
import java.util.Set;
import java.util.regex.Pattern;

/**
 * Checks before pairing from a QR code, a photo, a link or a typed address.
 * <ul>
 *   <li>Only addresses on the home network or Tailscale: the PC drops every other connection before TLS
 *       (pc/src/PocketPC.Core/Security/NetworkPolicy.cs, mirrored here), so a link to a public address can only lead
 *       to someone else's server. Names are resolved first and must lead to such an address too.</li>
 *   <li>A PC this phone already paired with is never replaced by one with a different certificate (a link can claim
 *       any PC id, which is readable from {@code /v1/hello}): the user removes the old one first.</li>
 * </ul>
 */
public final class PairingSafety {
    /** How a host from a pairing link or the address field is treated. */
    public enum HostKind { LOCAL, PUBLIC, NAME }

    /** Looks a name up (the system's DNS in the app; a fake in tests). */
    public interface Resolver {
        InetAddress[] resolve(String name) throws UnknownHostException;
    }

    public static final Resolver SYSTEM_RESOLVER = InetAddress::getAllByName;

    private static final Pattern IPV4 = Pattern.compile("^(25[0-5]|2[0-4]\\d|1?\\d?\\d)(\\.(25[0-5]|2[0-4]\\d|1?\\d?\\d)){3}$");
    private static final Pattern IPV6 = Pattern.compile("^[0-9a-fA-F:.]+(%[0-9A-Za-z_.\\-]+)?$");

    private PairingSafety() {
    }

    /** The ranges the PC accepts: loopback, private LANs, link-local, Tailscale's 100.64.0.0/10, IPv6 unique local. */
    public static boolean isLocal(InetAddress address) {
        if (address == null) {
            return false;
        }
        byte[] b = address.getAddress();
        if (address instanceof Inet6Address) {
            if (isIpv4Mapped(b)) {
                return isLocalIpv4(b[12] & 0xff, b[13] & 0xff);
            }
            return address.isLoopbackAddress()
                    || ((b[0] & 0xff) == 0xfe && (b[1] & 0xc0) == 0x80) // fe80::/10 link-local
                    || (b[0] & 0xfe) == 0xfc;                            // fc00::/7 unique local
        }
        if (address instanceof Inet4Address) {
            return isLocalIpv4(b[0] & 0xff, b[1] & 0xff);
        }
        return false;
    }

    private static boolean isLocalIpv4(int a, int b) {
        return a == 127                                // loopback
                || a == 10                             // private LAN
                || (a == 172 && b >= 16 && b <= 31)    // private LAN
                || (a == 192 && b == 168)              // private LAN
                || (a == 169 && b == 254)              // link-local
                || (a == 100 && b >= 64 && b <= 127);  // CGNAT, used by Tailscale
    }

    private static boolean isIpv4Mapped(byte[] b) {
        if (b.length != 16) {
            return false;
        }
        for (int i = 0; i < 10; i++) {
            if (b[i] != 0) {
                return false;
            }
        }
        return (b[10] & 0xff) == 0xff && (b[11] & 0xff) == 0xff;
    }

    /** The address in {@code host} when it's an IP address ("192.168.1.5", "fd7a::1", "[fe80::1%wlan0]"), else null. */
    public static InetAddress literal(String host) {
        if (host == null) {
            return null;
        }
        String h = host.trim();
        if (h.startsWith("[") && h.endsWith("]")) {
            h = h.substring(1, h.length() - 1);
        }
        boolean v4 = IPV4.matcher(h).matches();
        boolean v6 = !v4 && h.indexOf(':') >= 0 && IPV6.matcher(h).matches();
        if (!v4 && !v6) {
            return null;
        }
        try {
            // A literal: parsed, never looked up. The zone (%wlan0) doesn't matter for the range.
            int zone = h.indexOf('%');
            return InetAddress.getByName(zone >= 0 ? h.substring(0, zone) : h);
        } catch (UnknownHostException e) {
            return null;
        }
    }

    public static HostKind classify(String host) {
        InetAddress address = literal(host);
        if (address == null) {
            return HostKind.NAME;
        }
        return isLocal(address) ? HostKind.LOCAL : HostKind.PUBLIC;
    }

    /**
     * The addresses to connect to for pairing, in order: local IP addresses as given, names replaced by the local
     * addresses they resolve to. Public addresses (given, or what a name resolves to) and names that don't resolve
     * are left out. Empty when nothing local is left: don't pair.
     */
    public static List<String> localAddresses(List<String> hosts, Resolver resolver) {
        Set<String> result = new LinkedHashSet<>();
        for (String host : hosts) {
            switch (classify(host)) {
                case LOCAL:
                    result.add(strip(host));
                    break;
                case NAME:
                    try {
                        for (InetAddress address : resolver.resolve(host.trim())) {
                            if (isLocal(address)) {
                                result.add(address.getHostAddress());
                            }
                        }
                    } catch (UnknownHostException e) {
                        // Not reachable by that name; the other hosts may work.
                    }
                    break;
                default:
                    break;
            }
        }
        return new ArrayList<>(result);
    }

    /** The hosts of a link as shown to the user before pairing: "192.168.1.20, 100.101.102.103 (port 47880)". */
    public static String describe(List<String> hosts, int port) {
        return String.join(", ", hosts) + " (port " + port + ")";
    }

    /**
     * A PC this phone already paired with under {@code pcId} but with another certificate, or null. Pairing must not
     * go ahead then: it would replace that PC and its passkey with whoever answered.
     */
    public static PairedPc conflictingPc(List<PairedPc> saved, String pcId, String serverFingerprint) {
        if (pcId == null || serverFingerprint == null) {
            return null;
        }
        for (PairedPc pc : saved) {
            if (pcId.equals(pc.pcId) && !serverFingerprint.toLowerCase(Locale.ROOT).equals(pc.serverFingerprint.toLowerCase(Locale.ROOT))) {
                return pc;
            }
        }
        return null;
    }

    private static String strip(String host) {
        String h = host.trim();
        return h.startsWith("[") && h.endsWith("]") ? h.substring(1, h.length() - 1) : h;
    }
}
