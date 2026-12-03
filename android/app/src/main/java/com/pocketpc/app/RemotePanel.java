package com.pocketpc.app;

import org.json.JSONObject;

/** One section of the Remote screen (screens, sound, power…), drawn from the section the PC publishes. */
interface RemotePanel {
    /** Sends a Remote command; the Remote screen coalesces repeats and shows errors. */
    interface Commands {
        void send(String action, JSONObject args);
    }

    /**
     * Sends a Remote command whose answer the panel shows itself (Peek). Not coalesced, and errors aren't shown
     * for the panel: they come back to it as a message.
     */
    interface Requests {
        void request(String action, JSONObject args, Reply reply);
    }

    /** The answer to a {@link Requests#request}, on the UI thread. Dropped if the Remote screen was left meanwhile. */
    interface Reply {
        /** @param result the command's result (an empty object if it had none) */
        void onResult(JSONObject result);

        /** @param message what went wrong, ready to show */
        void onError(String message);
    }

    /** Draws the PC's current section; called again (with the whole section) on every change. */
    void render(JSONObject section);

    /** Controls are greyed out while the phone isn't connected to the PC; the last known values stay visible. */
    void setEnabled(boolean enabled);
}
