package com.pocketpc.app;

import android.app.job.JobParameters;
import android.app.job.JobService;

/** The delayed auto-Away check; network calls run on their own thread. */
public class AutoAwayJob extends JobService {
    @Override
    public boolean onStartJob(final JobParameters params) {
        new Thread(() -> {
            try {
                AutoAway.check(getApplicationContext());
            } finally {
                jobFinished(params, false);
            }
        }, "PocketPC-auto-away").start();
        return true;
    }

    @Override
    public boolean onStopJob(JobParameters params) {
        return false; // the next network change schedules a new check
    }
}
