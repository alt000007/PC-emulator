package com.pocketpc.app;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** Android's "a network came up" for auto-Away (sent through this app's own PendingIntent, so not exported). */
public class AutoAwayReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        if (AutoAway.ACTION_NETWORK.equals(intent.getAction())) {
            AutoAway.scheduleCheck(context);
        }
    }
}
