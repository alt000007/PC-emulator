package com.pocketpc.app;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** After a phone restart or an app update, listens for network changes again (only while auto-Away is on). */
public class AutoAwayBootReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        String action = intent.getAction();
        if (Intent.ACTION_BOOT_COMPLETED.equals(action) || Intent.ACTION_MY_PACKAGE_REPLACED.equals(action)) {
            AutoAway.ensureRegistered(context);
            AutoAway.scheduleCheck(context);
        }
    }
}
