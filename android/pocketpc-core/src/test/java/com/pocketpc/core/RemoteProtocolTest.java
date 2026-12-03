package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.util.ArrayList;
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
