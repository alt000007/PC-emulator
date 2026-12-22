package com.pocketpc.core;

import org.json.JSONObject;

/** What the Remote tab can show right now: one JSON section per feature the PC offers. */
public final class RemoteState {
    /** The Remote API version this phone was built for; a PC with a newer one may offer things this app can't show. */
    public static final int SUPPORTED_API = 1;

    public final int apiVersion;
    /** e.g. {@code "display"}, {@code "sound"}. A feature the PC doesn't offer (yet) has no section. */
    public final JSONObject sections;

    public RemoteState(int apiVersion, JSONObject sections) {
        this.apiVersion = apiVersion;
        this.sections = sections;
    }
}
