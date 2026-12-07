package com.pocketpc.app;

import android.app.Application;

/** Installs the passkey app lock before any screen opens. */
public final class PocketPcApplication extends Application {
    @Override
    public void onCreate() {
        super.onCreate();
        AppLock.install(this);
    }
}
