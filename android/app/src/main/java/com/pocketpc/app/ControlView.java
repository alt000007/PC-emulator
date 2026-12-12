package com.pocketpc.app;

import android.annotation.SuppressLint;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.RectF;
import android.os.SystemClock;
import android.view.HapticFeedbackConstants;
import android.view.MotionEvent;
import android.view.View;

import com.pocketpc.core.GameControls;
import com.pocketpc.core.GameLayout;

/**
 * One game control on the stream (a joystick, a mouse-look area or a button). Each control is its own view, so
 * several fingers work at once (Android gives every view its own fingers): one on the joystick, one looking around,
 * one on a button. A control follows the first finger that lands on it; touches where there is no control go to the
 * stream as before.
 */
@SuppressLint("ViewConstructor")
final class ControlView extends View {

    private static final int FILL = 0xB0181818;
    private static final int FILL_LIT = 0xE8F2F2F2;
    private static final int TEXT = 0xFFFFFFFF;
    private static final int TEXT_LIT = 0xFF101010;
    private static final int STROKE = 0xE6FFFFFF;
    private static final int ACCENT = 0xFF4FC3F7;

    final GameLayout.Control control;
    private final GameControls engine;
    private final ControlsLayer layer;
    private final float density;
    private final Paint fill = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint text = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint dashed = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF rect = new RectF();

    /** The finger this control follows, or -1. */
    private int pointerId = -1;
    private float lastX;
    private float lastY;
    /** What was drawn last, to redraw only on a change. */
    private boolean drawnLit;
    private float drawnKnobX;
    private float drawnKnobY;
    private boolean drawnSprint;

    ControlView(Context context, GameLayout.Control control, GameControls engine, ControlsLayer layer) {
        super(context);
        this.control = control;
        this.engine = engine;
        this.layer = layer;
        this.density = context.getResources().getDisplayMetrics().density;
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeWidth(2 * density);
        dashed.setStyle(Paint.Style.STROKE);
        dashed.setStrokeWidth(1.5f * density);
        dashed.setPathEffect(new DashPathEffect(new float[]{6 * density, 5 * density}, 0));
        text.setTextAlign(Paint.Align.CENTER);
        text.setFakeBoldText(true);
        setFocusable(false);
        setContentDescription(control.face());
    }

    // ---- Touch (playing) ----

    @SuppressLint("ClickableViewAccessibility")
    @Override
    public boolean onTouchEvent(MotionEvent event) {
        if (layer.isEditing()) {
            return false; // the layer handles editing
        }
        long now = SystemClock.uptimeMillis();
        int action = event.getActionMasked();
        switch (action) {
            case MotionEvent.ACTION_DOWN:
            case MotionEvent.ACTION_POINTER_DOWN: {
                if (pointerId != -1) {
                    return true; // another finger on a control that already has one: ignored
                }
                int index = event.getActionIndex();
                pointerId = event.getPointerId(index);
                start(event.getX(index), event.getY(index), now);
                break;
            }
            case MotionEvent.ACTION_MOVE: {
                int index = pointerId == -1 ? -1 : event.findPointerIndex(pointerId);
                if (index >= 0) {
                    move(event.getX(index), event.getY(index), now);
                }
                break;
            }
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_POINTER_UP: {
                int index = event.getActionIndex();
                if (pointerId != -1 && event.getPointerId(index) == pointerId) {
                    end(now);
                }
                break;
            }
            case MotionEvent.ACTION_CANCEL:
                end(now);
                break;
            default:
                break;
        }
        layer.refresh();
        return true;
    }

    private void start(float x, float y, long now) {
        switch (control.type) {
            case BUTTON:
                engine.buttonDown(control.id, now);
                if (layer.vibrate()) {
                    performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);
                }
                break;
            case JOYSTICK:
                engine.stick(control.id, stickX(x), stickY(y), now);
                break;
            case LOOK:
                lastX = x;
                lastY = y;
                engine.lookDown(control.id, now);
                break;
        }
    }

    private void move(float x, float y, long now) {
        switch (control.type) {
            case JOYSTICK:
                engine.stick(control.id, stickX(x), stickY(y), now);
                break;
            case LOOK:
                float dx = (x - lastX) / density;
                float dy = (y - lastY) / density;
                lastX = x;
                lastY = y;
                if (dx != 0 || dy != 0) {
                    engine.lookMove(control.id, dx, dy, now);
                }
                break;
            default:
                break;
        }
    }

    /** The finger left (or the touch was cancelled): the control lets go. */
    void end(long now) {
        if (pointerId == -1) {
            return;
        }
        pointerId = -1;
        switch (control.type) {
            case BUTTON:
                engine.buttonUp(control.id, now);
                break;
            case JOYSTICK:
                engine.stickUp(control.id, now);
                break;
            case LOOK:
                engine.lookUp(control.id, now);
                break;
        }
    }

    /** Forgets the finger without telling the engine (it already let go of everything). */
    void forgetFinger() {
        pointerId = -1;
    }

    private float stickX(float x) {
        return (x - getWidth() / 2f) / radius();
    }

    private float stickY(float y) {
        return (y - getHeight() / 2f) / radius();
    }

    private float radius() {
        return Math.max(1f, Math.min(getWidth(), getHeight()) / 2f - stroke.getStrokeWidth());
    }

    /** Redraws if what the control shows changed (pressed, knob, sprint). */
    void refreshIfChanged() {
        boolean lit = engine.isLit(control.id);
        boolean changed = lit != drawnLit;
        if (control.type == GameLayout.Type.JOYSTICK) {
            float[] knob = engine.knob(control.id);
            boolean sprint = engine.isSprinting(control.id);
            changed |= knob[0] != drawnKnobX || knob[1] != drawnKnobY || sprint != drawnSprint;
        }
        if (changed) {
            invalidate();
        }
    }

    // ---- Drawing ----

    @Override
    protected void onDraw(Canvas canvas) {
        boolean lit = !layer.isEditing() && engine.isLit(control.id);
        drawnLit = lit;
        switch (control.type) {
            case BUTTON:
                drawButton(canvas, lit);
                break;
            case JOYSTICK:
                drawJoystick(canvas);
                break;
            case LOOK:
                drawLook(canvas, lit);
                break;
        }
    }

    private void drawButton(Canvas canvas, boolean lit) {
        float cx = getWidth() / 2f;
        float cy = getHeight() / 2f;
        float r = radius();
        boolean toggled = !layer.isEditing() && engine.isToggled(control.id);
        fill.setColor(lit ? FILL_LIT : FILL);
        canvas.drawCircle(cx, cy, r, fill);
        stroke.setColor(toggled ? ACCENT : STROKE);
        stroke.setStrokeWidth((toggled ? 4 : 2) * density);
        canvas.drawCircle(cx, cy, r, stroke);
        stroke.setStrokeWidth(2 * density);
        if (control.behavior == GameLayout.Behavior.TOGGLE && !layer.isEditing()) {
            // A small dot says "this one stays on".
            fill.setColor(toggled ? ACCENT : 0x99FFFFFF);
            canvas.drawCircle(cx, cy + r * 0.68f, Math.max(2 * density, r * 0.07f), fill);
        }
        drawFace(canvas, control.face(), cx, cy, r * 1.55f, r * 0.75f, lit ? TEXT_LIT : TEXT);
    }

    private void drawJoystick(Canvas canvas) {
        float cx = getWidth() / 2f;
        float cy = getHeight() / 2f;
        float r = radius();
        fill.setColor(FILL);
        canvas.drawCircle(cx, cy, r, fill);
        stroke.setColor(STROKE);
        canvas.drawCircle(cx, cy, r, stroke);

        boolean sprinting = !layer.isEditing() && engine.isSprinting(control.id);
        drawnSprint = sprinting;
        if (control.sprint) {
            dashed.setColor(sprinting ? ACCENT : 0x99FFFFFF);
            dashed.setStrokeWidth((sprinting ? 3f : 1.5f) * density);
            canvas.drawCircle(cx, cy, r * control.sprintAt, dashed);
        }
        // The dead zone, faint.
        dashed.setColor(0x44FFFFFF);
        dashed.setStrokeWidth(1f * density);
        canvas.drawCircle(cx, cy, r * control.deadZone, dashed);

        // Direction letters at the edge.
        boolean arrows = control.directions == GameLayout.Directions.ARROWS;
        float small = r * 0.22f;
        float edge = r * 0.78f;
        drawFace(canvas, arrows ? "▲" : "W", cx, cy - edge, small * 2, small, 0xCCFFFFFF);
        drawFace(canvas, arrows ? "▼" : "S", cx, cy + edge, small * 2, small, 0xCCFFFFFF);
        drawFace(canvas, arrows ? "◀" : "A", cx - edge, cy, small * 2, small, 0xCCFFFFFF);
        drawFace(canvas, arrows ? "▶" : "D", cx + edge, cy, small * 2, small, 0xCCFFFFFF);

        float[] knob = layer.isEditing() ? new float[]{0, 0} : engine.knob(control.id);
        drawnKnobX = knob[0];
        drawnKnobY = knob[1];
        float knobR = r * 0.36f;
        float travel = r - knobR;
        float kx = cx + knob[0] * travel;
        float ky = cy + knob[1] * travel;
        boolean active = knob[0] != 0 || knob[1] != 0;
        fill.setColor(active ? FILL_LIT : 0xD0505050);
        canvas.drawCircle(kx, ky, knobR, fill);
        stroke.setColor(sprinting ? ACCENT : STROKE);
        canvas.drawCircle(kx, ky, knobR, stroke);
        if (!control.label.isEmpty() && !active) {
            drawFace(canvas, control.label, cx, cy, knobR * 1.7f, knobR * 0.6f, TEXT);
        }
    }

    private void drawLook(Canvas canvas, boolean lit) {
        float inset = dashed.getStrokeWidth();
        rect.set(inset, inset, getWidth() - inset, getHeight() - inset);
        float corner = 18 * density;
        fill.setColor(lit ? 0x40FFFFFF : 0x22000000);
        canvas.drawRoundRect(rect, corner, corner, fill);
        dashed.setColor(lit ? 0xCCFFFFFF : 0x77FFFFFF);
        dashed.setStrokeWidth(1.5f * density);
        canvas.drawRoundRect(rect, corner, corner, dashed);
        String face = control.label.isEmpty() ? "👁" : control.label;
        float size = Math.min(getHeight() * 0.12f, 22 * density);
        drawFace(canvas, face, getWidth() / 2f, getHeight() / 2f, getWidth() * 0.8f, size, lit ? 0xFFFFFFFF : 0xAAFFFFFF);
    }

    /** Text centred on (cx, cy), made smaller until it fits {@code maxWidth}. */
    private void drawFace(Canvas canvas, String face, float cx, float cy, float maxWidth, float maxSize, int color) {
        if (face == null || face.isEmpty()) {
            return;
        }
        text.setColor(color);
        float size = maxSize;
        text.setTextSize(size);
        float width = text.measureText(face);
        if (width > maxWidth && width > 0) {
            size = Math.max(8 * density, size * maxWidth / width);
            text.setTextSize(size);
        }
        Paint.FontMetrics fm = text.getFontMetrics();
        canvas.drawText(face, cx, cy - (fm.ascent + fm.descent) / 2f, text);
    }
}
