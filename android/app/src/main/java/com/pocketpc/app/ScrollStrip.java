package com.pocketpc.app;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.view.View;

import com.limelight.R;
import com.pocketpc.core.ScrollEngine;

/** The scroll strip over the stream's edge: slide a finger along it to scroll. Off unless switched on. */
final class ScrollStrip extends View {
    private final ScrollEngine engine;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final float density;
    private final Runnable tick = this::tick;
    private int finger = -1;
    private float lastY;

    ScrollStrip(Context context, ScrollEngine engine) {
        super(context);
        this.engine = engine;
        density = getResources().getDisplayMetrics().density;
        setContentDescription(context.getString(R.string.pocketpc_scroll_strip_description));
    }

    /** Draws a strip: a soft band with ▲ and ▼ (or ◀ and ▶) at its ends. */
    static void draw(Canvas canvas, Paint paint, float left, float top, float right, float bottom, boolean vertical, float density) {
        paint.setStyle(Paint.Style.FILL);
        paint.setColor(Color.argb(40, 160, 160, 160));
        canvas.drawRoundRect(left, top, right, bottom, 12 * density, 12 * density, paint);
        paint.setColor(Color.argb(190, 190, 190, 190));
        paint.setTextSize(14 * density);
        paint.setTextAlign(Paint.Align.CENTER);
        float middleX = (left + right) / 2;
        float middleY = (top + bottom) / 2 + 5 * density;
        if (vertical) {
            canvas.drawText("▲", middleX, top + 22 * density, paint);
            canvas.drawText("▼", middleX, bottom - 12 * density, paint);
        } else {
            canvas.drawText("◀", left + 16 * density, middleY, paint);
            canvas.drawText("▶", right - 16 * density, middleY, paint);
        }
    }

    void stop() {
        finger = -1;
        engine.stop();
        handler.removeCallbacks(tick);
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        draw(canvas, paint, density, density, getWidth() - density, getHeight() - density, true, density);
    }

    @Override
    public boolean performClick() {
        return super.performClick();
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        long time = event.getEventTime();
        switch (event.getActionMasked()) {
            case MotionEvent.ACTION_DOWN:
                finger = event.getPointerId(0);
                lastY = event.getY(0);
                engine.begin(time, ScrollEngine.Axis.VERTICAL, 3);
                break;
            case MotionEvent.ACTION_MOVE: {
                int index = event.findPointerIndex(finger);
                if (index >= 0) {
                    for (int h = 0; h < event.getHistorySize(); h++) {
                        drag(event.getHistoricalEventTime(h), event.getHistoricalY(index, h));
                    }
                    drag(time, event.getY(index));
                }
                break;
            }
            case MotionEvent.ACTION_POINTER_UP:
                if (event.getPointerId(event.getActionIndex()) == finger) {
                    finger = -1;
                    engine.end(time);
                }
                break;
            case MotionEvent.ACTION_UP:
                finger = -1;
                engine.end(time);
                performClick();
                break;
            case MotionEvent.ACTION_CANCEL:
                stop();
                break;
            default:
                break;
        }
        schedule();
        return true;
    }

    private void drag(long time, float y) {
        engine.drag(time, 0, (y - lastY) / density);
        lastY = y;
    }

    private void tick() {
        engine.tick(SystemClock.uptimeMillis());
        schedule();
    }

    private void schedule() {
        handler.removeCallbacks(tick);
        if (engine.nextDeadline() >= 0) {
            handler.postAtTime(tick, Math.max(engine.nextDeadline(), SystemClock.uptimeMillis()));
        }
    }
}
