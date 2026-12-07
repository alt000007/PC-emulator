package com.pocketpc.core;

import java.io.IOException;
import java.net.ConnectException;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.SocketTimeoutException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;

/**
 * "No ports open on the router", checked from outside: on mobile data the phone is on the internet like any stranger,
 * so it tries to open a connection to the PC's ports at the home router's internet address. Every port should be
 * closed (refused, or no answer at all). Only a connection is opened and closed again: nothing is sent.
 */
public final class OutsideCheck {
    /** What one port did. */
    public enum Result {
        /** A connection was accepted: the router forwards this port to something at home. */
        OPEN,
        /** Refused straight away: nothing listens there from the internet. */
        CLOSED,
        /** No answer (dropped): closed too, from the internet's point of view. */
        NO_ANSWER
    }

    private static final Pattern IPV4 = Pattern.compile("^(25[0-5]|2[0-4]\\d|1?\\d?\\d)(\\.(25[0-5]|2[0-4]\\d|1?\\d?\\d)){3}$");

    private OutsideCheck() {
    }

    /**
     * Tries each port at once (in parallel), waiting at most {@code timeoutMs} for each.
     *
     * @param address an IPv4 address (no name: nothing is looked up)
     * @return each port's result, in the order given
     */
    public static Map<Integer, Result> probe(String address, List<Integer> ports, int timeoutMs) throws IOException {
        if (address == null || !IPV4.matcher(address).matches()) {
            throw new IOException("not an IPv4 address: " + address);
        }
        final InetAddress target = InetAddress.getByName(address); // a literal: no DNS lookup
        final Map<Integer, Result> results = Collections.synchronizedMap(new LinkedHashMap<>());
        for (int port : ports) {
            results.put(port, Result.NO_ANSWER); // keeps the order
        }
        List<Thread> threads = new ArrayList<>();
        for (final int port : ports) {
            Thread thread = new Thread(() -> results.put(port, tryPort(target, port, timeoutMs)), "PocketPC-outside-" + port);
            thread.setDaemon(true);
            thread.start();
            threads.add(thread);
        }
        for (Thread thread : threads) {
            try {
                thread.join(timeoutMs + 2000L);
            } catch (InterruptedException e) {
                Thread.currentThread().interrupt();
                throw new IOException("interrupted");
            }
        }
        synchronized (results) {
            return new LinkedHashMap<>(results);
        }
    }

    public static boolean anyOpen(Map<Integer, Result> results) {
        return results.containsValue(Result.OPEN);
    }

    private static Result tryPort(InetAddress target, int port, int timeoutMs) {
        try (Socket socket = new Socket()) {
            socket.connect(new InetSocketAddress(target, port), timeoutMs);
            return Result.OPEN;
        } catch (ConnectException e) {
            return Result.CLOSED;
        } catch (SocketTimeoutException e) {
            return Result.NO_ANSWER;
        } catch (IOException e) {
            return Result.NO_ANSWER; // no route, network unreachable: nothing gets in either
        }
    }
}
