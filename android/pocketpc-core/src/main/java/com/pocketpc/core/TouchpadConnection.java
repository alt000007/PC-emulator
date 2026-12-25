package com.pocketpc.core;

import java.io.Closeable;
import java.io.IOException;
import java.util.ArrayDeque;
import java.util.EnumSet;
import java.util.Locale;
import java.util.Set;

import org.json.JSONException;
import org.json.JSONObject;

/**
 * The touchpad: the phone's mouse and keyboard, sent to PocketPC on the PC (which types and clicks there) over a
 * WebSocket (docs/REMOTE-API.md, "Touchpad"). The PC answers whether the input reaches the PC and, if not, why.
 * <ul>
 * <li>Pointer movement is merged and sent at most every {@link #SEND_INTERVAL_MS} ms; clicks, buttons and keys go in
 * order right after the movement before them.</li>
 * <li>A ping every {@link #PING_INTERVAL_MS} ms measures the delay and tells the PC the phone is still there: if
 * pings stop, the PC lets go of a held button by itself after 2 seconds.</li>
 * <li>{@link #close()} lets go of held buttons first. The PC also lets go of everything when the connection ends.</li>
 * </ul>
 * Listener calls come on the connection's own threads.
 */
public final class TouchpadConnection implements Closeable {
    public static final int SEND_INTERVAL_MS = 8;
    public static final int PING_INTERVAL_MS = 500;
    /** Data saver (mobile data): movement merged over this long, and a ping this often (the PC waits 2 s). */
    public static final int SAVER_SEND_INTERVAL_MS = 24;
    public static final int SAVER_PING_INTERVAL_MS = 1000;
    public static final int READ_TIMEOUT_MS = 5000;

    /** Mouse buttons. */
    public enum Button {
        LEFT, RIGHT, MIDDLE;

        String wire() {
            return name().toLowerCase(Locale.ROOT);
        }
    }

    /** What the PC tells the phone. All optional. */
    public interface Listener {
        /** The PC's screen in pixels, and whether PocketPC runs as administrator there. */
        default void onHello(int screenWidth, int screenHeight, boolean elevated) {
        }

        /**
         * Whether input reaches the PC now. {@code reason} when blocked: {@code admin_window} ({@code window} names it),
         * {@code secure_desktop}, {@code local_input}, {@code phone_input_off}, {@code safe_mode}.
         * {@code injected}: events the PC sent on so far.
         */
        default void onStatus(boolean reaching, String reason, String window, long injected) {
        }

        /** Round trip of a ping, in milliseconds. */
        default void onLatency(long millis) {
        }

        /**
         * Debug trace of one event (debug mode only): {@code i} its number, {@code type}, {@code rx} and {@code done}
         * when the PC received and finished it (the PC's clock, ms), {@code result} ({@code ok}, or why not), the
         * {@code window} under the pointer, and {@code roundTripMs} from the phone queuing it to this answer.
         */
        default void onTrace(JSONObject trace) {
        }

        /** The PC refused one message: {@code ctrl_alt_del}, {@code unknown_key}, {@code invalid}… */
        default void onError(String error, String detail) {
        }

        /** The PC let go of held buttons by itself (it heard nothing for a while, or someone used the PC's mouse). */
        default void onReleased(String why) {
        }

        /**
         * The program in front on the PC changed: its process name in lower case ({@code chrome}) and its own name, both
         * null when the PC can't tell.
         */
        default void onApp(String app, String name) {
        }

        /** The connection ended. {@code reason}: {@code session_expired}, or a network error, or null when closed here. */
        default void onClosed(String reason) {
        }
    }

    private final WebSocketClient socket;
    private final Listener listener;
    private final boolean debug;
    private final Object lock = new Object();
    private final ArrayDeque<String> queue = new ArrayDeque<>();
    private final Set<Button> held = EnumSet.noneOf(Button.class);
    /** Debug mode: when each numbered message was queued here (nanoTime), until the PC's trace for it comes back. */
    private final java.util.Map<Long, Long> traceQueued = new java.util.HashMap<>();
    private final Thread reader;
    private final Thread writer;
    private int pendingDx;
    private int pendingDy;
    private long sequence;
    private long pingSentAt;
    private long lastPingId = -1;
    private volatile boolean closing;
    private volatile int sendIntervalMs = SEND_INTERVAL_MS;
    private volatile int pingIntervalMs = PING_INTERVAL_MS;
    private volatile long latencyMs = -1;
    private volatile boolean reaching;
    private volatile String blockedReason;
    private volatile Set<String> features = java.util.Collections.emptySet();

    TouchpadConnection(WebSocketClient socket, Listener listener, boolean debug) {
        this.socket = socket;
        this.listener = listener != null ? listener : new Listener() { };
        this.debug = debug;
        reader = new Thread(this::readLoop, "PocketPC-touchpad-read");
        writer = new Thread(this::writeLoop, "PocketPC-touchpad-write");
        reader.setDaemon(true);
        writer.setDaemon(true);
        if (debug) {
            enqueue(new JSONObject().put("t", "hello").put("debug", true));
        }
        reader.start();
        writer.start();
    }

    /** Round trip of the last ping (ms), or -1 before the first answer. */
    public long latencyMs() {
        return latencyMs;
    }

    /** Whether the PC said its input reaches the PC (last status). */
    public boolean reaching() {
        return reaching;
    }

    /** Why input doesn't reach the PC (last status), or null. */
    public String blockedReason() {
        return blockedReason;
    }

    /** Bytes sent and received on this connection (for the data-usage indicator). */
    public long bytesSent() {
        return socket.bytesSent();
    }

    public long bytesReceived() {
        return socket.bytesReceived();
    }

    /**
     * Whether PocketPC on the PC knows this: {@code modifiers} (sticky keys on clicks and scrolling), {@code char},
     * {@code nudge}, {@code app}. False until the PC has said hello, and for one that needs an update.
     */
    public boolean supports(String feature) {
        return features.contains(feature);
    }

    public boolean isOpen() {
        return !closing && !socket.isClosed();
    }

    /**
     * Data saver (on mobile data): pointer movement is merged over {@link #SAVER_SEND_INTERVAL_MS} instead of
     * {@link #SEND_INTERVAL_MS} and the ping goes every {@link #SAVER_PING_INTERVAL_MS}, about a third of the
     * messages for the same movement. Clicks and keys still go right away.
     */
    public void setDataSaver(boolean on) {
        sendIntervalMs = on ? SAVER_SEND_INTERVAL_MS : SEND_INTERVAL_MS;
        pingIntervalMs = on ? SAVER_PING_INTERVAL_MS : PING_INTERVAL_MS;
    }

    /** Moves the pointer by pixels on the PC (already scaled by the phone's speed and acceleration). */
    public void move(int dx, int dy) {
        if (dx == 0 && dy == 0) {
            return;
        }
        synchronized (lock) {
            pendingDx += dx;
            pendingDy += dy;
            lock.notifyAll();
        }
    }

    /** Absolute mode: puts the pointer at a point of the PC's screen, 0..1 on each axis. */
    public void moveTo(double x, double y) {
        enqueue(new JSONObject().put("t", "abs").put("x", clamp(x)).put("y", clamp(y)));
    }

    /** Presses and lets go ({@code count} 2 = double click). Pressed and let go of in one go on the PC. */
    public void click(Button button, int count) {
        click(button, count, StickyModifiers.Active.NONE);
    }

    /** A click with modifiers held around it (Ctrl+click). */
    public void click(Button button, int count, StickyModifiers.Active with) {
        enqueue(modified(new JSONObject().put("t", "click").put("b", button.wire()).put("n", Math.max(1, Math.min(3, count))), with));
    }

    /** Holds or lets go of a button (dragging, or the Hold toggle). */
    public void button(Button button, boolean down) {
        button(button, down, StickyModifiers.Active.NONE);
    }

    /** With modifiers, which the PC holds until the button is let go of (Shift+drag). */
    public void button(Button button, boolean down, StickyModifiers.Active with) {
        synchronized (lock) {
            if (down ? !held.add(button) : !held.remove(button)) {
                return;
            }
        }
        enqueue(modified(new JSONObject().put("t", "button").put("b", button.wire()).put("down", down), with));
    }

    public boolean isHeld(Button button) {
        synchronized (lock) {
            return held.contains(button);
        }
    }

    /** Wheel units, 120 per notch: positive {@code vertical} scrolls up, positive {@code horizontal} right. */
    public void scroll(int vertical, int horizontal) {
        scroll(vertical, horizontal, StickyModifiers.Active.NONE);
    }

    /** With modifiers (Ctrl+scroll zooms). */
    public void scroll(int vertical, int horizontal, StickyModifiers.Active with) {
        if (vertical != 0 || horizontal != 0) {
            enqueue(modified(new JSONObject().put("t", "scroll").put("v", vertical).put("h", horizontal), with));
        }
    }

    /** Moves the pointer by exactly this many pixels, whatever Windows' mouse speed is. */
    public void nudge(int dx, int dy) {
        if (dx == 0 && dy == 0) {
            return;
        }
        if (supports("nudge")) {
            enqueue(new JSONObject().put("t", "nudge").put("dx", dx).put("dy", dy));
        } else {
            move(dx, dy);
        }
    }

    /** A key or shortcut by name: {@code enter}, {@code alt+tab}, {@code ctrl+c}, {@code win}… */
    public void key(String name) {
        key(name, StickyModifiers.Active.NONE);
    }

    /** With the sticky modifiers added ({@code c} with Ctrl on is Ctrl+C). */
    public void key(String name, StickyModifiers.Active with) {
        if (!with.isEmpty() && !supports("modifiers")) {
            // An older PocketPC on the PC: the same as one shortcut.
            StringBuilder full = new StringBuilder();
            for (StickyModifiers.Modifier m : with.modifiers) {
                if (!("+" + name).contains("+" + m.wire + "+")) {
                    full.append(m.wire).append('+');
                }
            }
            enqueue(new JSONObject().put("t", "key").put("k", full + name));
            return;
        }
        enqueue(modified(new JSONObject().put("t", "key").put("k", name), with));
    }

    /** A letter typed on the phone's keyboard while a modifier is on: the PC finds its key on its own keyboard layout. */
    public void character(String character, StickyModifiers.Active with) {
        if (supports("char")) {
            enqueue(modified(new JSONObject().put("t", "char").put("c", character), with));
        } else if (PcKeys.parse(character) != null) {
            key(PcKeys.parse(character).name, with);
        } else {
            text(character);
        }
    }

    /** Types text on the PC (any language; the PC's keyboard layout doesn't matter). */
    public void text(String text) {
        for (int i = 0; i < text.length(); i += 400) {
            enqueue(new JSONObject().put("t", "text").put("s", text.substring(i, Math.min(text.length(), i + 400))));
        }
    }

    /** Lets go of every held button, here and on the PC. */
    public void releaseAll() {
        synchronized (lock) {
            held.clear();
        }
        enqueue(new JSONObject().put("t", "release"));
    }

    /**
     * Sends what's still queued and lets go of held buttons, then closes (it writes to the network, so not on Android's
     * UI thread). The PC lets go of everything too when the connection ends.
     */
    @Override
    public void close() {
        if (closing) {
            return;
        }
        boolean anyHeld;
        synchronized (lock) {
            anyHeld = !held.isEmpty();
        }
        if (anyHeld) {
            releaseAll();
        }
        flushNow(); // what's still queued (a click, a let-go) goes out before the connection closes
        closing = true;
        synchronized (lock) {
            lock.notifyAll();
        }
        socket.close();
    }

    /** Drops the connection without letting go first (tests: a phone that loses its network mid-drag). */
    void abort() {
        closing = true;
        synchronized (lock) {
            lock.notifyAll();
        }
        socket.abort();
    }

    private static JSONObject modified(JSONObject message, StickyModifiers.Active with) {
        if (!with.isEmpty()) {
            org.json.JSONArray names = new org.json.JSONArray();
            for (StickyModifiers.Modifier m : with.modifiers) {
                names.put(m.wire);
            }
            message.put("m", names);
            if (with.keep) {
                message.put("keep", true);
            }
        }
        return message;
    }

    private void enqueue(JSONObject message) {
        synchronized (lock) {
            flushMoveLocked();
            if (debug) {
                message.put("i", ++sequence);
                noteQueuedLocked(sequence);
            }
            queue.add(message.toString());
            lock.notifyAll();
        }
    }

    private void flushMoveLocked() {
        if (pendingDx != 0 || pendingDy != 0) {
            JSONObject move = new JSONObject().put("t", "move").put("dx", pendingDx).put("dy", pendingDy);
            if (debug) {
                move.put("i", ++sequence);
                noteQueuedLocked(sequence);
            }
            queue.add(move.toString());
            pendingDx = 0;
            pendingDy = 0;
        }
    }

    private void noteQueuedLocked(long id) {
        if (traceQueued.size() > 500) {
            traceQueued.clear(); // the PC stopped tracing (it never should): don't grow forever
        }
        traceQueued.put(id, System.nanoTime());
    }

    /** Sends what's queued right away, on the calling thread (closing). */
    private void flushNow() {
        while (true) {
            String next;
            synchronized (lock) {
                flushMoveLocked();
                next = queue.poll();
            }
            if (next == null) {
                return;
            }
            try {
                socket.sendText(next);
            } catch (IOException e) {
                return;
            }
        }
    }

    private void writeLoop() {
        long nextPing = System.nanoTime();
        java.util.List<String> batch = new java.util.ArrayList<>();
        try {
            while (!closing) {
                String ping = null;
                long now;
                synchronized (lock) {
                    now = System.nanoTime();
                    boolean pingDue = now >= nextPing;
                    if (!pingDue && queue.isEmpty() && pendingDx == 0 && pendingDy == 0) {
                        lock.wait(Math.max(1, (nextPing - now) / 1_000_000L));
                        continue;
                    }
                    if (pingDue) {
                        lastPingId++;
                        pingSentAt = now;
                        ping = new JSONObject().put("t", "ping").put("i", lastPingId).toString();
                    }
                    flushMoveLocked();
                    batch.addAll(queue);
                    queue.clear();
                }
                if (ping != null) {
                    nextPing = now + pingIntervalMs * 1_000_000L;
                    socket.sendText(ping);
                }
                for (String message : batch) {
                    socket.sendText(message);
                }
                batch.clear();
                // A short pause merges the movement of the next few touch events into one message.
                Thread.sleep(sendIntervalMs);
            }
        } catch (InterruptedException e) {
            Thread.currentThread().interrupt();
        } catch (IOException e) {
            // The reader usually learns why first (the PC's "bye" comes before it closes); give it a moment to say so.
            String why = closing ? null : (e.getMessage() != null ? e.getMessage() : "connection lost");
            long deadline = System.nanoTime() + 1_000_000_000L;
            try {
                while (!isFinished() && System.nanoTime() < deadline) {
                    Thread.sleep(20);
                }
            } catch (InterruptedException interrupted) {
                Thread.currentThread().interrupt();
            }
            finish(why);
        }
    }

    private void readLoop() {
        String reason = null;
        try {
            while (true) {
                String text = socket.receiveText();
                if (text == null) {
                    break;
                }
                JSONObject message;
                try {
                    message = new JSONObject(text);
                } catch (JSONException e) {
                    continue;
                }
                String type = message.optString("t");
                switch (type) {
                    case "hello":
                        JSONObject screen = message.optJSONObject("screen");
                        org.json.JSONArray known = message.optJSONArray("features");
                        Set<String> names = new java.util.HashSet<>();
                        for (int i = 0; known != null && i < known.length(); i++) {
                            names.add(known.optString(i));
                        }
                        features = names;
                        listener.onHello(screen != null ? screen.optInt("w") : 0, screen != null ? screen.optInt("h") : 0,
                                message.optBoolean("elevated"));
                        break;
                    case "status":
                        status(message);
                        break;
                    case "pong":
                        long id = message.optLong("i", -2);
                        synchronized (lock) {
                            if (id == lastPingId) {
                                latencyMs = (System.nanoTime() - pingSentAt) / 1_000_000L;
                            }
                        }
                        listener.onLatency(latencyMs);
                        status(message);
                        break;
                    case "trace":
                        Long queuedAt;
                        synchronized (lock) {
                            queuedAt = traceQueued.remove(message.optLong("i", -1));
                        }
                        if (queuedAt != null) {
                            // From the phone queuing it to the PC's answer arriving: the whole trip, both ways.
                            message.put("roundTripMs", (System.nanoTime() - queuedAt) / 1_000_000L);
                        }
                        listener.onTrace(message);
                        break;
                    case "app":
                        listener.onApp(message.isNull("app") ? null : message.optString("app", null),
                                message.isNull("name") ? null : message.optString("name", null));
                        break;
                    case "error":
                        listener.onError(message.optString("error"), message.isNull("detail") ? null : message.optString("detail"));
                        break;
                    case "released":
                        synchronized (lock) {
                            held.clear();
                        }
                        listener.onReleased(message.optString("why"));
                        break;
                    case "bye":
                        reason = message.optString("reason", null);
                        break;
                    default:
                        break;
                }
            }
        } catch (IOException e) {
            if (reason == null) { // the PC's own reason ("bye") wins over the broken connection that follows it
                reason = closing ? null : (e.getMessage() != null ? e.getMessage() : "connection lost");
            }
        }
        finish(reason);
    }

    private void status(JSONObject message) {
        boolean ok = "ok".equals(message.optString("state"));
        String reason = message.isNull("reason") ? null : message.optString("reason", null);
        boolean changed = ok != reaching || (reason == null ? blockedReason != null : !reason.equals(blockedReason));
        reaching = ok;
        blockedReason = ok ? null : reason;
        if (!ok) {
            synchronized (lock) {
                held.clear(); // the PC let go of what it held for this phone
            }
        }
        if (changed || "status".equals(message.optString("t"))) {
            listener.onStatus(ok, blockedReason, message.isNull("window") ? null : message.optString("window", null), message.optLong("injected"));
        }
    }

    private final Object finishLock = new Object();
    private boolean finished;

    private boolean isFinished() {
        synchronized (finishLock) {
            return finished;
        }
    }

    private void finish(String reason) {
        synchronized (finishLock) {
            if (finished) {
                return;
            }
            finished = true;
        }
        boolean wasClosing = closing;
        closing = true;
        synchronized (lock) {
            held.clear();
            lock.notifyAll();
        }
        socket.close();
        listener.onClosed(wasClosing && reason == null ? null : reason);
    }

    private static double clamp(double value) {
        return Double.isNaN(value) ? 0 : Math.max(0, Math.min(1, value));
    }
}
