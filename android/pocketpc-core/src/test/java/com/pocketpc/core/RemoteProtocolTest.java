package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collections;
import java.util.List;

import org.json.JSONObject;
import org.junit.jupiter.api.Test;

/** Parsing of the Remote tab's live connection and its error codes; no network needed. */
class RemoteProtocolTest {
    private static List<SseParser.Event> parse(String... lines) {
        SseParser parser = new SseParser();
        List<SseParser.Event> events = new ArrayList<>();
        for (String line : lines) {
            SseParser.Event event = parser.feed(line);
            if (event != null) {
                events.add(event);
            }
        }
        return events;
    }

    @Test
    void parsesNamedEvents() {
        List<SseParser.Event> events = parse(
                "event: snapshot", "data: {\"remoteApi\":1,\"sections\":{}}", "",
                "event: state", "data: {\"section\":\"sound\",\"value\":{\"volume\":30}}", "");
        assertEquals(2, events.size());
        assertEquals("snapshot", events.get(0).name);
        assertEquals("{\"remoteApi\":1,\"sections\":{}}", events.get(0).data);
        assertEquals("state", events.get(1).name);
    }

    @Test
    void keepAlivesAndUnknownFieldsAreIgnored() {
        List<SseParser.Event> events = parse(": ping", "", ": ping", "", "id: 7", "retry: 100", "data: {}", "");
        assertEquals(1, events.size());
        assertEquals("message", events.get(0).name);
    }

    @Test
    void multiLineDataIsJoined() {
        List<SseParser.Event> events = parse("data:{\"a\":", "data: 1}", "");
        assertEquals("{\"a\":\n1}", events.get(0).data);
    }

    @Test
    void eventNameDoesNotLeakIntoTheNextEvent() {
        List<SseParser.Event> events = parse("event: bye", "", "data: {}", "");
        assertEquals(1, events.size());
        assertEquals("message", events.get(0).name);
    }

    @Test
    void liveEventAccessors() throws Exception {
        LiveEvent state = new LiveEvent("state", new JSONObject("{\"section\":\"sound\",\"value\":{\"volume\":30}}"));
        assertEquals("sound", state.section());
        assertEquals(30, state.value().getInt("volume"));

        LiveEvent removed = new LiveEvent("state", new JSONObject("{\"section\":\"sound\",\"value\":null}"));
        assertNull(removed.value());

        LiveEvent bye = new LiveEvent("bye", new JSONObject("{\"reason\":\"revoked\"}"));
        assertEquals("revoked", bye.reason());
        assertNull(new LiveEvent("bye", new JSONObject("{\"reason\":null}")).reason());

        LiveEvent snapshot = new LiveEvent("snapshot", new JSONObject("{\"remoteApi\":1,\"sections\":{\"display\":{}}}"));
        assertEquals(1, snapshot.remoteApi());
        assertTrue(snapshot.sections().has("display"));
    }

    @Test
    void recognisesTailscaleAddresses() {
        assertTrue(PairedPc.isTailscaleAddress("100.101.102.103"));
        assertTrue(PairedPc.isTailscaleAddress("100.64.0.1"));
        assertTrue(PairedPc.isTailscaleAddress("100.127.255.254"));
        assertTrue(PairedPc.isTailscaleAddress("fd7a:115c:a1e0::1234"));
        assertTrue(PairedPc.isTailscaleAddress("[fd7a:115c:a1e0::1234]"));
        assertFalse(PairedPc.isTailscaleAddress("100.128.0.1"));
        assertFalse(PairedPc.isTailscaleAddress("100.63.0.1"));
        assertFalse(PairedPc.isTailscaleAddress("192.168.1.20"));
        assertFalse(PairedPc.isTailscaleAddress("my-pc"));
        assertFalse(PairedPc.isTailscaleAddress(null));
    }

    private static PairedPc pcWith(String... hosts) {
        return new PairedPc("id", "PC", Arrays.asList(hosts), 47880, "a".repeat(64), "dev", 47989, null, 1L);
    }

    @Test
    void homeAddressesStayAheadOfTailscale() {
        PairedPc pc = pcWith("192.168.1.20", "192.168.1.21", "100.64.0.9");

        // Connected through Tailscale while away: it must not jump ahead, or the phone would use it at home too.
        assertEquals(Arrays.asList("192.168.1.20", "192.168.1.21", "100.64.0.9"), pc.withPreferredHost("100.64.0.9").hosts);
        assertEquals(Arrays.asList("192.168.1.21", "192.168.1.20", "100.64.0.9"), pc.withPreferredHost("192.168.1.21").hosts);

        // A list saved by an older version, with Tailscale first, is put right.
        assertEquals(Arrays.asList("10.0.0.2", "100.64.0.9", "100.64.0.10"),
                pcWith("100.64.0.9", "10.0.0.2", "100.64.0.10").withPreferredHost("10.0.0.2").hosts);
    }

    @Test
    void triesTailscaleFirstOnMobileData() {
        PairedPc pc = pcWith("100.64.0.9", "192.168.1.20", "my-pc");

        assertEquals(Arrays.asList("192.168.1.20", "my-pc", "100.64.0.9"), pc.hostsToTry(true));
        assertEquals(Arrays.asList("100.64.0.9", "192.168.1.20", "my-pc"), pc.hostsToTry(false));
        assertEquals(Collections.singletonList("100.64.0.9"), pc.tailscaleHosts());
        assertTrue(pcWith("192.168.1.20").tailscaleHosts().isEmpty());
    }

    @Test
    void learnsTheAddressesThePcReports() {
        PairedPc pc = pcWith("192.168.1.20");

        // Tailscale installed after pairing, and the PC got a second home address.
        PairedPc learned = pc.withLearnedHosts(Arrays.asList("192.168.1.20", "10.0.0.5", "100.101.102.103"));
        assertEquals(Arrays.asList("192.168.1.20", "10.0.0.5", "100.101.102.103"), learned.hosts);
        assertEquals(pc.pcId, learned.pcId);
        assertEquals(pc.serverFingerprint, learned.serverFingerprint);

        // Nothing new: the same object, so nothing is saved.
        assertTrue(learned == learned.withLearnedHosts(Arrays.asList("10.0.0.5", "100.101.102.103")));

        // Only home-network and Tailscale IPv4 addresses are taken.
        assertTrue(pc == pc.withLearnedHosts(Arrays.asList(
                "8.8.8.8", "example.com", "172.32.0.1", "100.128.0.1", "fd7a:115c:a1e0::1", "192.168.1.256", "192.168.01", null)));
        assertEquals(Arrays.asList("192.168.1.20", "172.16.0.1", "172.31.255.254"),
                pc.withLearnedHosts(Arrays.asList("172.16.0.1", "172.31.255.254")).hosts);

        // At most MAX_HOSTS.
        List<String> many = new ArrayList<>();
        for (int i = 1; i <= 20; i++) {
            many.add("10.0.0." + i);
        }
        assertEquals(PairedPc.MAX_HOSTS, pc.withLearnedHosts(many).hosts.size());
    }

    @Test
    void errorKinds() {
        assertTrue(new CompanionException(403, "not_paired").isNotPaired());
        assertTrue(new CompanionException(403, "http_403").isNotPaired());
        assertFalse(new CompanionException(403, "remote_not_allowed").isNotPaired());
        assertTrue(new CompanionException(403, "remote_not_allowed").isRemoteNotAllowed());
        assertTrue(new CompanionException(404, "http_404").isRemoteUnsupported());
        assertFalse(new CompanionException(404, "unknown_action").isRemoteUnsupported());
        assertEquals("value", new CompanionException(400, "invalid_args", "value").detail);
    }
}
