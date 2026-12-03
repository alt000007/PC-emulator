package com.pocketpc.core;

/**
 * Server-Sent Events parser (the subset the PC uses): feed it lines, it returns an event when a
 * blank line completes one. Comment lines (": ping", the PC's keep-alive) and unknown fields are
 * ignored, as the SSE spec requires.
 */
final class SseParser {
    static final class Event {
        final String name;
        final String data;

        Event(String name, String data) {
            this.name = name;
            this.data = data;
        }
    }

    private String eventName;
    private final StringBuilder data = new StringBuilder();
    private boolean hasData;

    /**
     * @param line one line without its line terminator
     * @return the completed event, or null if the line didn't complete one
     */
    Event feed(String line) {
        if (line.isEmpty()) {
            Event event = hasData ? new Event(eventName == null ? "message" : eventName, data.toString()) : null;
            eventName = null;
            data.setLength(0);
            hasData = false;
            return event;
        }

        if (line.charAt(0) == ':') {
            return null; // comment / keep-alive
        }

        int colon = line.indexOf(':');
        String field = colon < 0 ? line : line.substring(0, colon);
        String value = colon < 0 ? "" : line.substring(colon + 1);
        if (value.startsWith(" ")) {
            value = value.substring(1);
        }

        if ("event".equals(field)) {
            eventName = value;
        } else if ("data".equals(field)) {
            if (hasData) {
                data.append('\n');
            }
            data.append(value);
            hasData = true;
        }
        return null;
    }
}
