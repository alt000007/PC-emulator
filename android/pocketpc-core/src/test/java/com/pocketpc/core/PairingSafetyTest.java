package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.net.InetAddress;
import java.net.UnknownHostException;
import java.util.Arrays;
import java.util.Collections;
import java.util.List;

import org.junit.jupiter.api.Test;

/** Pairing from links, photos and typed addresses: local addresses only, and a saved PC is never replaced. */
class PairingSafetyTest {
    private static final String FP = "b".repeat(64);
    private static final String OTHER_FP = "c".repeat(64);

    @Test
    void the_same_ranges_as_the_pc_are_local() {
        for (String host : Arrays.asList("192.168.1.20", "10.0.0.5", "172.16.0.1", "172.31.255.254", "127.0.0.1",
                "169.254.10.1", "100.64.0.1", "100.101.102.103", "100.127.255.255", "::1", "fe80::1", "[fe80::1%wlan0]",
                "fd7a:115c:a1e0::1", "fc00::1", "::ffff:192.168.1.20")) {
            assertEquals(PairingSafety.HostKind.LOCAL, PairingSafety.classify(host), host);
        }
    }

    @Test
    void public_addresses_are_not() {
        for (String host : Arrays.asList("8.8.8.8", "172.32.0.1", "172.15.0.1", "100.128.0.1", "100.63.255.255",
                "192.169.0.1", "1.1.1.1", "2001:4860:4860::8888", "[2606:4700::1111]", "::ffff:8.8.8.8", "0.0.0.0")) {
            assertEquals(PairingSafety.HostKind.PUBLIC, PairingSafety.classify(host), host);
        }
        for (String host : Arrays.asList("DESKTOP-ABC", "pc.local", "evil.example.com", "my-pc.tail1234.ts.net")) {
            assertEquals(PairingSafety.HostKind.NAME, PairingSafety.classify(host), host);
        }
    }

    private static PairingSafety.Resolver fakeDns() {
        return name -> {
            switch (name) {
                case "pc.local":
                    return new InetAddress[] {InetAddress.getByName("192.168.1.20")};
                case "evil.example.com":
                    return new InetAddress[] {InetAddress.getByName("203.0.113.7")};
                case "dual.example":
                    return new InetAddress[] {InetAddress.getByName("2001:db8::1"), InetAddress.getByName("10.0.0.9")};
                default:
                    throw new UnknownHostException(name);
            }
        };
    }

    @Test
    void only_local_addresses_are_used_and_names_must_resolve_to_one() {
        assertEquals(Arrays.asList("192.168.1.20", "100.101.102.103"),
                PairingSafety.localAddresses(Arrays.asList("192.168.1.20", "8.8.8.8", "100.101.102.103"), fakeDns()));
        assertEquals(Collections.singletonList("192.168.1.20"),
                PairingSafety.localAddresses(Arrays.asList("pc.local", "192.168.1.20"), fakeDns()));
        assertEquals(Collections.singletonList("10.0.0.9"),
                PairingSafety.localAddresses(Collections.singletonList("dual.example"), fakeDns()));
        assertEquals(Collections.singletonList("fe80::1%wlan0"),
                PairingSafety.localAddresses(Collections.singletonList("[fe80::1%wlan0]"), fakeDns()));

        // A link that only leads to the internet: nothing to pair with.
        assertTrue(PairingSafety.localAddresses(Arrays.asList("203.0.113.7", "evil.example.com", "nowhere"), fakeDns()).isEmpty());
    }

    @Test
    void the_address_is_shown_before_pairing() {
        assertEquals("192.168.1.20, 100.101.102.103 (port 47880)",
                PairingSafety.describe(Arrays.asList("192.168.1.20", "100.101.102.103"), 47880));
    }

    private static PairedPc pc(String id, String fingerprint) {
        return new PairedPc(id, "Gaming PC", Collections.singletonList("192.168.1.20"), 47880, fingerprint,
                "device-1", 47989, null, 0L);
    }

    @Test
    void a_saved_pc_is_never_replaced_by_one_with_another_certificate() {
        List<PairedPc> saved = Arrays.asList(pc("pc-1", FP), pc("pc-2", OTHER_FP));
        PairedPc mine = saved.get(0);

        // Someone's link claims "pc-1" (readable from /v1/hello) with their own certificate: refused.
        assertSame(mine, PairingSafety.conflictingPc(saved, "pc-1", OTHER_FP));

        // The same PC again (same certificate, any case), or a new PC: fine.
        assertNull(PairingSafety.conflictingPc(saved, "pc-1", FP.toUpperCase()));
        assertNull(PairingSafety.conflictingPc(saved, "pc-3", OTHER_FP));
        assertNull(PairingSafety.conflictingPc(saved, null, OTHER_FP));
        assertFalse(PairingSafety.conflictingPc(Collections.emptyList(), "pc-1", OTHER_FP) != null);
    }
}
