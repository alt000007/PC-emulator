package com.pocketpc.app;

import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.view.View;

import com.pocketpc.core.ScrollHold;

/** Buttons that go on while they are held: the scroll buttons (faster the longer) and the nudge arrows (steadily). */
final class RepeatTouch {
    private static final long NUDGE_HOLD_MS = 350;
    private static final long NUDGE_EVERY_MS = 45;

    private RepeatTouch() {
    }

    /** What a press does. */
    private interface Press {
        void down(long time);

        /** When to be called again, or -1. */
        long tick(long time);

        void up();
    }

    /** ▲ ▼ ◀ ▶: a tap scrolls a little, holding keeps scrolling. {@code settings}: vibrates if on. */
    static void scroll(View view, ScrollHold hold, int vertical, int horizontal, ControlSettings settings) {
        bind(view, settings, new Press() {
            @Override
            public void down(long time) {
                hold.press(time, vertical, horizontal);
            }

            @Override
            public long tick(long time) {
                hold.tick(time);
                return hold.nextDeadline();
            }

            @Override
            public void up() {
                hold.release();
            }
        });
    }

    /** One step at once, then steadily while held. */
    static void nudge(View view, Runnable step, ControlSettings settings) {
        bind(view, settings, new Press() {
            private long next;

            @Override
            public void down(long time) {
                step.run();
                next = time + NUDGE_HOLD_MS;
            }

            @Override
            public long tick(long time) {
                if (time >= next) {
                    step.run();
                    next = time + NUDGE_EVERY_MS;
                }
                return next;
            }

            @Override
            public void up() {
            }
        });
    }

    private static void bind(View view, ControlSettings settings, Press press) {
        final Handler handler = new Handler(Looper.getMainLooper());
        final Runnable[] tick = new Runnable[1];
        tick[0] = () -> {
            long next = press.tick(SystemClock.uptimeMillis());
            // Gone from the screen (panel closed, app in the background): a lift may never come.
            if (next >= 0 && view.isShown() && view.hasWindowFocus()) {
                handler.postAtTime(tick[0], Math.max(next, SystemClock.uptimeMillis() + 1));
            } else {
                press.up();
                view.setPressed(false);
            }
        };
        view.setOnTouchListener((v, event) -> {
            switch (event.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    if (!v.isEnabled()) {
                        return true;
                    }
                    v.setPressed(true);
                    settings.tick(v);
                    press.down(SystemClock.uptimeMillis());
                    handler.removeCallbacks(tick[0]);
                    handler.postDelayed(tick[0], 16);
                    return true;
                case MotionEvent.ACTION_UP:
                case MotionEvent.ACTION_CANCEL:
                    handler.removeCallbacks(tick[0]);
                    press.up();
                    v.setPressed(false);
                    if (event.getActionMasked() == MotionEvent.ACTION_UP) {
                        v.performClick();
                    }
                    return true;
                default:
                    return true;
            }
        });
    }
}
