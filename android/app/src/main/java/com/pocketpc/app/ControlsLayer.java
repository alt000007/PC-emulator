package com.pocketpc.app;

import android.annotation.SuppressLint;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.DashPathEffect;
import android.graphics.Paint;
import android.graphics.Rect;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewConfiguration;
import android.widget.FrameLayout;

import com.pocketpc.core.GameControls;
import com.pocketpc.core.GameLayout;

import java.util.ArrayList;
import java.util.List;

/**
 * The game controls on top of the stream: one {@link ControlView} per control, placed from the layout's fractions of
 * the screen. Where there is no control, touches go through to the stream.
 * <p>
 * While editing, this layer takes every touch instead: drag a control to move it, pinch to resize it, tap it to
 * change what it does.
 */
@SuppressLint("ViewConstructor")
final class ControlsLayer extends FrameLayout {

    /** What the editor does with a tap on a control. */
    interface EditListener {
        void onControlTapped(GameLayout.Control control);

        /** A control was moved or resized. */
        void onEdited();
    }

    private final GameControls engine;
    private final float density;
    private final int touchSlop;
    private final Paint outline = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint selectedOutline = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Rect frame = new Rect();
    private GameLayout layout = new GameLayout();
    private boolean editing;
    private boolean vibrate = true;
    private EditListener editListener;

    // Editing gesture
    private GameLayout.Control selected;
    private float downX;
    private float downY;
    private float startX;
    private float startY;
    private boolean moved;
    private boolean pinched;
    private boolean pinching;
    private float startSpan;
    private float startSpanX;
    private float startSpanY;
    private float startSize;
    private float startWidth;
    private float startHeight;

    ControlsLayer(Context context, GameControls engine) {
        super(context);
        this.engine = engine;
        this.density = context.getResources().getDisplayMetrics().density;
        this.touchSlop = ViewConfiguration.get(context).getScaledTouchSlop();
        outline.setStyle(Paint.Style.STROKE);
        outline.setStrokeWidth(1.5f * density);
        outline.setColor(0xAAFFFFFF);
        outline.setPathEffect(new DashPathEffect(new float[]{5 * density, 4 * density}, 0));
        selectedOutline.setStyle(Paint.Style.STROKE);
        selectedOutline.setStrokeWidth(3 * density);
        selectedOutline.setColor(0xFF4FC3F7);
        setWillNotDraw(false);
        setClipChildren(false);
        setFocusable(false);
        setMotionEventSplittingEnabled(true);
    }

    /** Shows these controls (the look areas at the back, then joysticks, buttons on top). */
    void setLayout(GameLayout newLayout) {
        layout = newLayout;
        removeAllViews();
        List<GameLayout.Control> ordered = new ArrayList<>();
        for (GameLayout.Type type : new GameLayout.Type[]{GameLayout.Type.LOOK, GameLayout.Type.JOYSTICK, GameLayout.Type.BUTTON}) {
            for (GameLayout.Control c : newLayout.controls) {
                if (c.type == type) {
                    ordered.add(c);
                }
            }
        }
        for (GameLayout.Control c : ordered) {
            addView(new ControlView(getContext(), c, engine, this));
        }
        if (selected != null && !newLayout.controls.contains(selected)) {
            selected = null;
        }
        applyOpacity();
        requestLayout();
        invalidate();
    }

    GameLayout layout() {
        return layout;
    }

    void setEditing(boolean on, EditListener listener) {
        editing = on;
        editListener = on ? listener : null;
        selected = null;
        pinching = false;
        if (on) {
            releaseFingers();
        }
        applyOpacity();
        for (int i = 0; i < getChildCount(); i++) {
            getChildAt(i).invalidate();
        }
        invalidate();
    }

    boolean isEditing() {
        return editing;
    }

    void setVibrate(boolean on) {
        vibrate = on;
    }

    boolean vibrate() {
        return vibrate;
    }

    GameLayout.Control selected() {
        return selected;
    }

    void select(GameLayout.Control control) {
        selected = control;
        invalidate();
    }

    /** See-through as the layout (or the control) says; while editing never fainter than half, to find them. */
    void applyOpacity() {
        for (int i = 0; i < getChildCount(); i++) {
            ControlView view = (ControlView) getChildAt(i);
            float alpha = view.control.effectiveOpacity(layout);
            view.setAlpha(editing ? Math.max(alpha, 0.55f) : alpha);
        }
    }

    /** Redraws the controls whose look changed (pressed, knob moved). */
    void refresh() {
        for (int i = 0; i < getChildCount(); i++) {
            ((ControlView) getChildAt(i)).refreshIfChanged();
        }
    }

    /** Every control forgets its finger (the engine already let go of everything). */
    void releaseFingers() {
        for (int i = 0; i < getChildCount(); i++) {
            ((ControlView) getChildAt(i)).forgetFinger();
        }
    }

    // ---- Placement ----

    /** Where a control goes on a screen this size. */
    private void frameOf(GameLayout.Control c, int width, int height, Rect out) {
        int w;
        int h;
        if (c.type == GameLayout.Type.LOOK) {
            w = Math.round(c.width * width);
            h = Math.round(c.height * height);
        } else {
            w = h = Math.round(c.size * height);
        }
        w = Math.max(w, (int) (24 * density));
        h = Math.max(h, (int) (24 * density));
        int cx = Math.round(c.x * width);
        int cy = Math.round(c.y * height);
        out.set(cx - w / 2, cy - h / 2, cx - w / 2 + w, cy - h / 2 + h);
    }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        int width = MeasureSpec.getSize(widthMeasureSpec);
        int height = MeasureSpec.getSize(heightMeasureSpec);
        setMeasuredDimension(width, height);
        for (int i = 0; i < getChildCount(); i++) {
            ControlView view = (ControlView) getChildAt(i);
            frameOf(view.control, width, height, frame);
            view.measure(MeasureSpec.makeMeasureSpec(frame.width(), MeasureSpec.EXACTLY),
                    MeasureSpec.makeMeasureSpec(frame.height(), MeasureSpec.EXACTLY));
        }
    }

    @Override
    protected void onLayout(boolean changed, int left, int top, int right, int bottom) {
        int width = right - left;
        int height = bottom - top;
        for (int i = 0; i < getChildCount(); i++) {
            ControlView view = (ControlView) getChildAt(i);
            frameOf(view.control, width, height, frame);
            view.layout(frame.left, frame.top, frame.right, frame.bottom);
        }
    }

    // ---- Drawing while editing ----

    @Override
    protected void onDraw(Canvas canvas) {
        if (editing) {
            canvas.drawColor(0x40000000);
        }
    }

    @Override
    protected void dispatchDraw(Canvas canvas) {
        super.dispatchDraw(canvas);
        if (!editing) {
            return;
        }
        for (int i = 0; i < getChildCount(); i++) {
            ControlView view = (ControlView) getChildAt(i);
            canvas.drawRect(view.getLeft(), view.getTop(), view.getRight(), view.getBottom(),
                    view.control == selected ? selectedOutline : outline);
        }
    }

    // ---- Touch ----

    @Override
    public boolean onInterceptTouchEvent(MotionEvent event) {
        return editing; // while editing, every touch is the editor's (the controls don't press anything)
    }

    @SuppressLint("ClickableViewAccessibility")
    @Override
    public boolean onTouchEvent(MotionEvent event) {
        if (!editing) {
            return false; // no control here: the touch goes to the stream
        }
        switch (event.getActionMasked()) {
            case MotionEvent.ACTION_DOWN: {
                selected = hit(event.getX(), event.getY());
                downX = event.getX();
                downY = event.getY();
                moved = false;
                pinched = false;
                pinching = false;
                if (selected != null) {
                    startX = selected.x;
                    startY = selected.y;
                }
                invalidate();
                break;
            }
            case MotionEvent.ACTION_POINTER_DOWN: {
                if (selected == null) {
                    selected = hit(event.getX(event.getActionIndex()), event.getY(event.getActionIndex()));
                }
                if (selected != null && event.getPointerCount() >= 2) {
                    pinching = true;
                    pinched = true;
                    startSpan = span(event);
                    startSpanX = Math.abs(event.getX(0) - event.getX(1));
                    startSpanY = Math.abs(event.getY(0) - event.getY(1));
                    startSize = selected.size;
                    startWidth = selected.width;
                    startHeight = selected.height;
                }
                break;
            }
            case MotionEvent.ACTION_MOVE: {
                if (selected == null) {
                    break;
                }
                if (pinching && event.getPointerCount() >= 2) {
                    resize(event);
                } else if (!pinched) {
                    float dx = event.getX() - downX;
                    float dy = event.getY() - downY;
                    if (!moved && Math.hypot(dx, dy) > touchSlop) {
                        moved = true;
                    }
                    if (moved && getWidth() > 0 && getHeight() > 0) {
                        selected.x = startX + dx / getWidth();
                        selected.y = startY + dy / getHeight();
                        keepOnScreen(selected);
                        requestLayout();
                        invalidate();
                        if (editListener != null) {
                            editListener.onEdited();
                        }
                    }
                }
                break;
            }
            case MotionEvent.ACTION_POINTER_UP:
                pinching = false; // the rest of this touch moves nothing (no jump when one finger stays)
                break;
            case MotionEvent.ACTION_UP: {
                if (selected != null && !moved && !pinched && editListener != null) {
                    editListener.onControlTapped(selected);
                }
                pinching = false;
                break;
            }
            case MotionEvent.ACTION_CANCEL:
                pinching = false;
                break;
            default:
                break;
        }
        return true;
    }

    private void resize(MotionEvent event) {
        float span = span(event);
        if (startSpan < 1) {
            return;
        }
        float minSpan = 48 * density;
        if (selected.type == GameLayout.Type.LOOK) {
            // Each direction follows the fingers' spread in that direction, when the fingers are spread that way.
            float sx = startSpanX >= minSpan ? Math.abs(event.getX(0) - event.getX(1)) / startSpanX : span / startSpan;
            float sy = startSpanY >= minSpan ? Math.abs(event.getY(0) - event.getY(1)) / startSpanY : span / startSpan;
            selected.width = clamp(startWidth * sx, 0.12f, 1f);
            selected.height = clamp(startHeight * sy, 0.12f, 1f);
        } else {
            selected.size = clamp(startSize * span / startSpan, GameLayout.MIN_SIZE, GameLayout.MAX_SIZE);
        }
        keepOnScreen(selected);
        requestLayout();
        invalidate();
        if (editListener != null) {
            editListener.onEdited();
        }
    }

    /** The control's centre moves so all of it stays on the screen. */
    void keepOnScreen(GameLayout.Control c) {
        int width = getWidth();
        int height = getHeight();
        if (width == 0 || height == 0) {
            c.x = clamp(c.x, 0f, 1f);
            c.y = clamp(c.y, 0f, 1f);
            return;
        }
        float halfW;
        float halfH;
        if (c.type == GameLayout.Type.LOOK) {
            halfW = c.width / 2f;
            halfH = c.height / 2f;
        } else {
            halfH = c.size / 2f;
            halfW = c.size * height / width / 2f;
        }
        c.x = halfW >= 0.5f ? 0.5f : clamp(c.x, halfW, 1f - halfW);
        c.y = halfH >= 0.5f ? 0.5f : clamp(c.y, halfH, 1f - halfH);
    }

    private static float span(MotionEvent event) {
        return (float) Math.hypot(event.getX(0) - event.getX(1), event.getY(0) - event.getY(1));
    }

    /** The top control under this point (a little extra room around small ones), or null. */
    private GameLayout.Control hit(float x, float y) {
        int slack = (int) (6 * density);
        for (int i = getChildCount() - 1; i >= 0; i--) {
            View view = getChildAt(i);
            if (x >= view.getLeft() - slack && x <= view.getRight() + slack
                    && y >= view.getTop() - slack && y <= view.getBottom() + slack) {
                return ((ControlView) view).control;
            }
        }
        return null;
    }

    private static float clamp(float v, float min, float max) {
        return Math.max(min, Math.min(max, v));
    }
}
