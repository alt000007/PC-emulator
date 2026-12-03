package com.pocketpc.core;

import java.io.BufferedReader;
import java.io.Closeable;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;

import javax.net.ssl.HttpsURLConnection;

import org.json.JSONException;
import org.json.JSONObject;

/**
 * The Remote tab's live connection to the PC (Server-Sent Events over the paired, mutual-TLS link).
 * Read it with {@link #next()} on a background thread; {@link #close()} from any thread ends it.
 * Keep it open only while the Remote tab is on screen: the PC gathers status only while someone watches.
 */
public final class LiveStream implements Closeable {
    private final HttpsURLConnection connection;
    private final BufferedReader reader;
    private final SseParser parser = new SseParser();
    private volatile boolean closed;

    LiveStream(HttpsURLConnection connection, InputStream body) {
        this.connection = connection;
        this.reader = new BufferedReader(new InputStreamReader(body, StandardCharsets.UTF_8));
    }

    /**
     * Blocks until the next event (keep-alive lines are skipped).
     *
     * @return the event, or null when the PC ended the connection
     * @throws IOException when the connection broke, timed out, or {@link #close()} was called
     */
    public LiveEvent next() throws IOException {
        String line;
        while ((line = reader.readLine()) != null) {
            SseParser.Event event = parser.feed(line);
            if (event != null) {
                try {
                    return new LiveEvent(event.name, new JSONObject(event.data));
                } catch (JSONException e) {
                    throw new IOException("Unexpected live message from the PC", e);
                }
            }
        }
        return null;
    }

    /** True once {@link #close()} was called (so an IOException from {@link #next()} is expected). */
    public boolean isClosed() {
        return closed;
    }

    /** Ends the connection; a thread blocked in {@link #next()} gets an IOException. */
    @Override
    public void close() {
        closed = true;
        // Not reader.close(): it would wait for the lock held by a thread blocked in readLine().
        connection.disconnect();
    }
}
