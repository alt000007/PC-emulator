package com.pocketpc.core;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import java.io.IOException;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.util.Arrays;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;

/** The check from outside tells an open port (something answers) from a closed one, and looks nothing up. */
class OutsideCheckTest {
    @Test
    void anOpenPortIsFoundAndAClosedOneIsNot() throws IOException {
        int closedPort;
        try (ServerSocket probeForFreePort = new ServerSocket(0, 1, InetAddress.getLoopbackAddress())) {
            closedPort = probeForFreePort.getLocalPort();
        }
        try (ServerSocket open = new ServerSocket(0, 1, InetAddress.getLoopbackAddress())) {
            Map<Integer, OutsideCheck.Result> results =
                    OutsideCheck.probe("127.0.0.1", Arrays.asList(open.getLocalPort(), closedPort), 2000);

            assertEquals(List.of(open.getLocalPort(), closedPort), List.copyOf(results.keySet()), "in the order given");
            assertEquals(OutsideCheck.Result.OPEN, results.get(open.getLocalPort()));
            assertEquals(OutsideCheck.Result.CLOSED, results.get(closedPort));
            assertTrue(OutsideCheck.anyOpen(results));
        }
    }

    @Test
    void allClosedIsNotOpen() throws IOException {
        int closedPort;
        try (ServerSocket probeForFreePort = new ServerSocket(0, 1, InetAddress.getLoopbackAddress())) {
            closedPort = probeForFreePort.getLocalPort();
        }
        assertFalse(OutsideCheck.anyOpen(OutsideCheck.probe("127.0.0.1", List.of(closedPort), 2000)));
    }

    @Test
    void onlyAnAddressIsAcceptedNeverANameToLookUp() {
        assertThrows(IOException.class, () -> OutsideCheck.probe("router.example", List.of(47880), 1000));
        assertThrows(IOException.class, () -> OutsideCheck.probe("300.1.1.1", List.of(47880), 1000));
        assertThrows(IOException.class, () -> OutsideCheck.probe(null, List.of(47880), 1000));
    }
}
