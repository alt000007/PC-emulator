package com.pocketpc.app;

import org.json.JSONObject;

/** One section of the Remote screen (screens, sound, power…), drawn from the section the PC publishes. */
interface RemotePanel {
    /** Sends a Remote command; the Remote screen coalesces repeats and shows errors. */
    interface Commands {
        void send(String action, JSONObject args);
    }

    /** Draws the PC's current section; called again (with the whole section) on every change. */
    void render(JSONObject section);

    /** Controls are greyed out while the phone isn't connected to the PC; the last known values stay visible. */
    void setEnabled(boolean enabled);
}
