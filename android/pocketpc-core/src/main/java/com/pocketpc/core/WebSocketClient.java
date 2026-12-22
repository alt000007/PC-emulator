package com.pocketpc.core;

import java.io.ByteArrayOutputStream;
import java.io.Closeable;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.security.SecureRandom;
import java.util.LinkedHashMap;
import java.util.Locale;
import java.util.Map;

import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;

/**
 * A small WebSocket client (RFC 6455) over the companion's pinned mutual-TLS connection, for the touchpad. Text frames
 * only; pings are answered; fragmented messages are put back together. Sending is thread-safe; receive from one thread.
 */
final class WebSocketClient implements Closeable {
    private static final String GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private static final int MAX_MESSAGE = 64 * 1024;
    private static final SecureRandom RANDOM = new SecureRandom();

    private final SSLSocket socket;
    private final InputStream in;
    private final OutputStream out;
    private final Object writeLock = new Object();
    private volatile boolean closed;
    private volatile long bytesSent;
    private volatile long bytesReceived;

    private WebSocketClient(SSLSocket socket, InputStream in, OutputStream out) {
        this.socket = socket;
        this.in = in;
        this.out = out;
    }

    /**
     * Connects and upgrades. A refusal (401 session, 403 fresh unlock needed, 501 not offered) is thrown as a
     * {@link CompanionException} with the PC's error code, like any other request.
     */
    static WebSocketClient connect(SSLSocketFactory factory, String host, int port, String path, Map<String, String> headers,
                                   int connectTimeoutMs, int readTimeoutMs) throws IOException, CompanionException {
        SSLSocket socket = (SSLSocket) factory.createSocket();
        boolean ok = false;
        try {
            socket.setTcpNoDelay(true); // small messages, sent at once: the pointer must not lag
            socket.connect(new InetSocketAddress(host, port), connectTimeoutMs);
            socket.setSoTimeout(readTimeoutMs);
            socket.startHandshake();
            InputStream in = new java.io.BufferedInputStream(socket.getInputStream());
            OutputStream out = new java.io.BufferedOutputStream(socket.getOutputStream());

            byte[] nonce = new byte[16];
            RANDOM.nextBytes(nonce);
            String key = Base64Codec.encode(nonce);
            String hostHeader = host.contains(":") ? "[" + host + "]:" + port : host + ":" + port;
            StringBuilder request = new StringBuilder()
                    .append("GET ").append(path).append(" HTTP/1.1\r\n")
                    .append("Host: ").append(hostHeader).append("\r\n")
                    .append("Upgrade: websocket\r\n")
                    .append("Connection: Upgrade\r\n")
                    .append("Sec-WebSocket-Key: ").append(key).append("\r\n")
                    .append("Sec-WebSocket-Version: 13\r\n");
            for (Map.Entry<String, String> header : headers.entrySet()) {
                request.append(header.getKey()).append(": ").append(header.getValue()).append("\r\n");
            }
            request.append("\r\n");
            out.write(request.toString().getBytes(StandardCharsets.ISO_8859_1));
            out.flush();

            String statusLine = readLine(in);
            String[] parts = statusLine.split(" ", 3);
            int status = parts.length >= 2 ? parseInt(parts[1]) : 0;
            Map<String, String> response = new LinkedHashMap<>();
            for (String line = readLine(in); !line.isEmpty(); line = readLine(in)) {
                int colon = line.indexOf(':');
                if (colon > 0) {
                    response.put(line.substring(0, colon).trim().toLowerCase(Locale.ROOT), line.substring(colon + 1).trim());
                }
            }

            if (status != 101) {
                throw CompanionClient.errorFrom(status, readBody(in, response));
            }
            if (!accept(key).equals(response.get("sec-websocket-accept"))) {
                throw new IOException("The PC answered the touchpad connection wrongly");
            }

            ok = true;
            return new WebSocketClient(socket, in, out);
        } finally {
            if (!ok) {
                socket.close();
            }
        }
    }

    long bytesSent() {
        return bytesSent;
    }

    long bytesReceived() {
        return bytesReceived;
    }

    boolean isClosed() {
        return closed;
    }

    void sendText(String text) throws IOException {
        sendFrame(0x1, text.getBytes(StandardCharsets.UTF_8));
    }

    /** The next text message; null when the PC closed the connection. */
    String receiveText() throws IOException {
        ByteArrayOutputStream message = new ByteArrayOutputStream();
        while (true) {
            int b0 = readByte();
            int b1 = readByte();
            boolean fin = (b0 & 0x80) != 0;
            int opcode = b0 & 0x0f;
            boolean masked = (b1 & 0x80) != 0;
            long length = b1 & 0x7f;
            if (length == 126) {
                length = ((long) readByte() << 8) | readByte();
            } else if (length == 127) {
                length = 0;
                for (int i = 0; i < 8; i++) {
                    length = (length << 8) | readByte();
                }
            }
            if (length > MAX_MESSAGE) {
                throw new IOException("Message from the PC too large");
            }
            byte[] mask = masked ? readFully(4) : null;
            byte[] payload = readFully((int) length);
            if (mask != null) {
                for (int i = 0; i < payload.length; i++) {
                    payload[i] ^= mask[i % 4];
                }
            }
            bytesReceived += 2 + length + (masked ? 4 : 0);

            switch (opcode) {
                case 0x8: // close
                    if (!closed) {
                        closed = true;
                        try {
                            sendFrame(0x8, payload.length >= 2 ? new byte[] {payload[0], payload[1]} : new byte[0]);
                        } catch (IOException ignored) {
                            // The PC is going away anyway.
                        }
                    }
                    return null;
                case 0x9: // ping
                    sendFrame(0xA, payload);
                    continue;
                case 0xA: // pong
                    continue;
                case 0x0: // continuation
                case 0x1: // text
                case 0x2: // binary (not used; read and dropped)
                    message.write(payload, 0, payload.length);
                    if (message.size() > MAX_MESSAGE) {
                        throw new IOException("Message from the PC too large");
                    }
                    if (fin) {
                        if (opcode == 0x2) {
                            message.reset();
                            continue;
                        }
                        return new String(message.toByteArray(), StandardCharsets.UTF_8);
                    }
                    continue;
                default:
                    throw new IOException("Unexpected WebSocket frame " + opcode);
            }
        }
    }

    @Override
    public void close() {
        if (!closed) {
            closed = true;
            try {
                sendFrame(0x8, new byte[] {0x03, (byte) 0xe8}); // 1000 normal closure
            } catch (IOException ignored) {
                // Already gone.
            }
        }
        try {
            socket.close();
        } catch (IOException ignored) {
            // Nothing more to do.
        }
    }

    /** Drops the connection without a goodbye (tests: a phone that loses its network). */
    void abort() {
        closed = true;
        try {
            socket.setSoLinger(true, 0);
            socket.close();
        } catch (IOException ignored) {
            // Gone.
        }
    }

    private void sendFrame(int opcode, byte[] payload) throws IOException {
        byte[] mask = new byte[4];
        RANDOM.nextBytes(mask);
        synchronized (writeLock) {
            if (closed && opcode != 0x8) {
                throw new IOException("Touchpad connection closed");
            }
            out.write(0x80 | opcode);
            int length = payload.length;
            if (length < 126) {
                out.write(0x80 | length);
            } else if (length < 65536) {
                out.write(0x80 | 126);
                out.write(length >> 8);
                out.write(length);
            } else {
                out.write(0x80 | 127);
                for (int i = 7; i >= 0; i--) {
                    out.write(i >= 4 ? 0 : (length >>> (8 * i)) & 0xff);
                }
            }
            out.write(mask);
            byte[] masked = new byte[length];
            for (int i = 0; i < length; i++) {
                masked[i] = (byte) (payload[i] ^ mask[i % 4]);
            }
            out.write(masked);
            out.flush();
            bytesSent += 2 + 4 + length + (length < 126 ? 0 : length < 65536 ? 2 : 8);
        }
    }

    private int readByte() throws IOException {
        int b = in.read();
        if (b < 0) {
            throw new EOFException("The PC closed the touchpad connection");
        }
        return b;
    }

    private byte[] readFully(int length) throws IOException {
        byte[] data = new byte[length];
        int read = 0;
        while (read < length) {
            int n = in.read(data, read, length - read);
            if (n < 0) {
                throw new EOFException("The PC closed the touchpad connection");
            }
            read += n;
        }
        return data;
    }

    private static String accept(String key) {
        try {
            MessageDigest sha1 = MessageDigest.getInstance("SHA-1");
            return Base64Codec.encode(sha1.digest((key + GUID).getBytes(StandardCharsets.ISO_8859_1)));
        } catch (NoSuchAlgorithmException e) {
            throw new IllegalStateException(e);
        }
    }

    private static String readLine(InputStream in) throws IOException {
        ByteArrayOutputStream line = new ByteArrayOutputStream();
        while (true) {
            int b = in.read();
            if (b < 0) {
                throw new EOFException("The PC closed the connection");
            }
            if (b == '\n') {
                break;
            }
            if (b != '\r') {
                line.write(b);
            }
            if (line.size() > 8192) {
                throw new IOException("Header line too long");
            }
        }
        return line.toString("ISO-8859-1");
    }

    /** The body of a refusal: Content-Length, chunked, or until the PC closes (at most 64 KB). */
    private static String readBody(InputStream in, Map<String, String> headers) throws IOException {
        ByteArrayOutputStream body = new ByteArrayOutputStream();
        String length = headers.get("content-length");
        if (length != null) {
            body.write(readExactly(in, Math.min(parseInt(length), MAX_MESSAGE)));
        } else if ("chunked".equalsIgnoreCase(headers.get("transfer-encoding"))) {
            while (true) {
                String size = readLine(in);
                int semicolon = size.indexOf(';');
                int chunk = Integer.parseInt((semicolon >= 0 ? size.substring(0, semicolon) : size).trim(), 16);
                if (chunk == 0 || body.size() + chunk > MAX_MESSAGE) {
                    break;
                }
                body.write(readExactly(in, chunk));
                readLine(in);
            }
        } else {
            byte[] buffer = new byte[4096];
            int n;
            while (body.size() < MAX_MESSAGE && (n = in.read(buffer)) > 0) {
                body.write(buffer, 0, n);
            }
        }
        return body.toString("UTF-8");
    }

    private static byte[] readExactly(InputStream in, int length) throws IOException {
        byte[] data = new byte[length];
        int read = 0;
        while (read < length) {
            int n = in.read(data, read, length - read);
            if (n < 0) {
                break;
            }
            read += n;
        }
        return read == length ? data : java.util.Arrays.copyOf(data, read);
    }

    private static int parseInt(String text) {
        try {
            return Integer.parseInt(text.trim());
        } catch (NumberFormatException e) {
            return 0;
        }
    }
}
