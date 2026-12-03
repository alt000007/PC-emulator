package com.pocketpc.core;

import org.json.JSONObject;

/** One message on the Remote tab's live connection (see docs/REMOTE-API.md). */
public final class LiveEvent {
    /** First message: every section. Read it with {@link #sections()}. */
    public static final String SNAPSHOT = "snapshot";
    /** One section changed: {@link #section()} and {@link #value()}. */
    public static final String STATE = "state";
    /** The PC is ending the connection: {@link #reason()}. */
    public static final String BYE = "bye";

    public final String name;
    public final JSONObject data;

    LiveEvent(String name, JSONObject data) {
        this.name = name;
        this.data = data;
    }

    /** For {@link #SNAPSHOT}: every section the PC offers (a feature it doesn't offer has none). */
    public JSONObject sections() {
        JSONObject sections = data.optJSONObject("sections");
        return sections != null ? sections : new JSONObject();
    }

    /** For {@link #SNAPSHOT}: the PC's Remote API version. */
    public int remoteApi() {
        return data.optInt("remoteApi", 0);
    }

    /** For {@link #STATE}: which section changed. */
    public String section() {
        return stringOrNull("section");
    }

    /** For {@link #STATE}: the section's new value, or null when the PC no longer offers it. */
    public JSONObject value() {
        return data.optJSONObject("value");
    }

    /** For {@link #BYE}: {@code revoked}, {@code remote_not_allowed} or {@code shutting_down}. */
    public String reason() {
        return stringOrNull("reason");
    }

    // Android's org.json returns "null" from optString for JSON null, so check explicitly.
    private String stringOrNull(String key) {
        return data.has(key) && !data.isNull(key) ? data.optString(key) : null;
    }
}
