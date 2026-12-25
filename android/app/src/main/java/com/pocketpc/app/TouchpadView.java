package com.pocketpc.app;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Rect;
import android.graphics.RectF;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.InputType;
import android.text.Layout;
import android.text.StaticLayout;
import android.text.TextPaint;
import android.util.AttributeSet;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;

import com.pocketpc.core.PadInput;
import com.pocketpc.core.ScrollEngine;

import java.util.Collections;

/**
 * The touchpad surface: fingers go to {@link PadInput} (which turns them into clicks, drags, scrolling and pointer
 * movement; its scroll strips are drawn along the edges), and the phone's keyboard, when open, types into {@link Keys}.
 * <p>
 * Touch event times are {@link SystemClock#uptimeMillis()}, so the delayed single click and the long press are
 * scheduled on the same clock.
 */
public class TouchpadView extends View {
    /** Where typed text and keys go (the PC). Called on the UI thread. */
    public interface Keys {
        void text(String text);

        /** A key by the PC's name: {@code backspace}, {@code enter}, {@code tab}, {@code esc}, {@code left}… */
        void key(String name);
    }

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Paint fill = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final TextPaint hintPaint = new TextPaint(Paint.ANTI_ALIAS_FLAG);
    private final Paint stripPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF bounds = new RectF();
    /** The bottom strip, as Android was told. */
    private final Rect reserved = new Rect();
    private final Runnable tick = this::tick;

    private PadInput input;
    private Keys keys;
    private CharSequence hint = "";
    private StaticLayout hintLayout;
    private boolean active = true;
    /** Debug trace: each touch is reported here first (the first step of phone → PC → result). */
    private TouchListener touchListener;

    /** Debug trace of raw touches. */
    public interface TouchListener {
        void onTouch(String what, long uptimeMillis);
    }

    public TouchpadView(Context context) {
        this(context, null);
    }

    public TouchpadView(Context context, AttributeSet attrs) {
        super(context, attrs);
        float density = getResources().getDisplayMetrics().density;
        fill.setColor(Color.argb(36, 128, 128, 128));
        stroke.setColor(Color.argb(110, 128, 128, 128));
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeWidth(1.5f * density);
        hintPaint.setColor(Color.argb(170, 128, 128, 128));
        hintPaint.setTextSize(14 * getResources().getDisplayMetrics().scaledDensity);
        setFocusable(true);
        setFocusableInTouchMode(true);
        setClickable(true);
        setHapticFeedbackEnabled(true);
    }

    public void setInput(PadInput input) {
        this.input = input;
    }

    public void setKeys(Keys keys) {
        this.keys = keys;
    }

    public void setTouchListener(TouchListener listener) {
        this.touchListener = listener;
    }

    /** Text in the middle of the pad (how to use it, or why it does nothing right now). */
    public void setHint(CharSequence text) {
        hint = text != null ? text : "";
        hintLayout = null;
        invalidate();
    }

    /** Not connected: touches are ignored (and a held button is let go). */
    public void setActive(boolean value) {
        if (active == value) {
            return;
        }
        active = value;
        if (!value && input != null) {
            input.reset();
            handler.removeCallbacks(tick);
        }
        invalidate();
    }

    @Override
    protected void onSizeChanged(int w, int h, int oldw, int oldh) {
        super.onSizeChanged(w, h, oldw, oldh);
        if (input != null) {
            input.setSize(w, h);
        }
        hintLayout = null;
    }

    /**
     * Android's own swipe from the screen's edge (Back) would take a sideways scroll that starts there: the bottom strip
     * is kept free of it. Up and down don't need it, and the rest of the pad's edges keep Back.
     */
    private void reserveStrip() {
        int size = input != null ? (int) input.stripSize() : 0;
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q || (reserved.height() == size && reserved.bottom == getHeight()
                && reserved.right == getWidth())) {
            return;
        }
        reserved.set(0, getHeight() - size, getWidth(), getHeight());
        setSystemGestureExclusionRects(size > 0 ? Collections.singletonList(new Rect(reserved)) : Collections.emptyList());
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        float inset = stroke.getStrokeWidth();
        float radius = 16 * getResources().getDisplayMetrics().density;
        bounds.set(inset, inset, getWidth() - inset, getHeight() - inset);
        fill.setAlpha(active ? 36 : 14);
        canvas.drawRoundRect(bounds, radius, radius, fill);
        canvas.drawRoundRect(bounds, radius, radius, stroke);
        drawStrips(canvas, inset);
        reserveStrip();
        if (hint.length() == 0 || getWidth() <= 0) {
            return;
        }
        float strips = input != null ? 2 * input.stripSize() : 0; // on both sides, so the text stays in the middle
        int textWidth = (int) Math.max(1, getWidth() - strips - 48 * getResources().getDisplayMetrics().density);
        if (hintLayout == null || hintLayout.getWidth() != textWidth) {
            hintLayout = StaticLayout.Builder.obtain(hint, 0, hint.length(), hintPaint, textWidth)
                    .setAlignment(Layout.Alignment.ALIGN_CENTER)
                    .build();
        }
        canvas.save();
        canvas.translate((getWidth() - textWidth) / 2f, Math.max(0, (getHeight() - hintLayout.getHeight()) / 2f));
        hintLayout.draw(canvas);
        canvas.restore();
    }

    private void drawStrips(Canvas canvas, float inset) {
        float size = input != null && active ? input.stripSize() : 0;
        if (size == 0) {
            return;
        }
        float density = getResources().getDisplayMetrics().density;
        boolean left = input.stripAt(0, 0) == ScrollEngine.Axis.VERTICAL;
        float w = getWidth();
        float h = getHeight();
        ScrollStrip.draw(canvas, stripPaint, left ? inset : w - size, inset, left ? size : w - inset, h - inset, true, density);
        ScrollStrip.draw(canvas, stripPaint, left ? size + inset : inset, h - size, left ? w - inset : w - size - inset,
                h - inset, false, density);
    }

    @Override
    public boolean onTouchEvent(MotionEvent event) {
        if (input == null) {
            return super.onTouchEvent(event);
        }
        if (!active) {
            return true; // swallow: nothing to control
        }
        long time = event.getEventTime();
        int action = event.getActionMasked();
        switch (action) {
            case MotionEvent.ACTION_DOWN:
            case MotionEvent.ACTION_POINTER_DOWN: {
                int index = event.getActionIndex();
                trace("down #" + event.getPointerId(index), time);
                input.down(time, event.getPointerId(index), event.getX(index), event.getY(index));
                break;
            }
            case MotionEvent.ACTION_MOVE:
                // Older positions first, so fast swipes keep their shape (and speed for acceleration).
                for (int h = 0; h < event.getHistorySize(); h++) {
                    long historical = event.getHistoricalEventTime(h);
                    for (int i = 0; i < event.getPointerCount(); i++) {
                        input.move(historical, event.getPointerId(i), event.getHistoricalX(i, h), event.getHistoricalY(i, h));
                    }
                }
                for (int i = 0; i < event.getPointerCount(); i++) {
                    input.move(time, event.getPointerId(i), event.getX(i), event.getY(i));
                }
                break;
            case MotionEvent.ACTION_POINTER_UP:
            case MotionEvent.ACTION_UP: {
                int index = event.getActionIndex();
                trace("up #" + event.getPointerId(index), time);
                input.up(time, event.getPointerId(index));
                if (action == MotionEvent.ACTION_UP) {
                    performClick(); // accessibility: the pad is "clicked"; the gesture engine decides what that means
                }
                break;
            }
            case MotionEvent.ACTION_CANCEL:
                trace("cancel", time);
                input.cancel();
                break;
            default:
                break;
        }
        scheduleTick();
        return true;
    }

    @Override
    public boolean performClick() {
        return super.performClick();
    }

    @Override
    protected void onDetachedFromWindow() {
        super.onDetachedFromWindow();
        handler.removeCallbacks(tick);
    }

    private void trace(String what, long time) {
        TouchListener listener = touchListener;
        if (listener != null) {
            listener.onTouch(what, time);
        }
    }

    /** Calls the gesture engine back when its delayed click or long press is due. */
    void scheduleTick() {
        handler.removeCallbacks(tick);
        long next = input != null ? input.nextDeadline() : -1;
        if (next >= 0) {
            handler.postAtTime(tick, Math.max(next, SystemClock.uptimeMillis()));
        }
    }

    private void tick() {
        if (input != null) {
            input.tick(SystemClock.uptimeMillis());
            scheduleTick();
        }
    }

    // ---- The phone's keyboard, typing on the PC ----

    @Override
    public boolean onCheckIsTextEditor() {
        return true;
    }

    @Override
    public InputConnection onCreateInputConnection(EditorInfo outAttrs) {
        // A "visible password" field: keyboards send each letter right away, with no suggestions or autocorrect
        // (which would otherwise rewrite words already typed on the PC).
        outAttrs.inputType = InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
                | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS;
        outAttrs.imeOptions = EditorInfo.IME_ACTION_NONE | EditorInfo.IME_FLAG_NO_EXTRACT_UI
                | EditorInfo.IME_FLAG_NO_FULLSCREEN | EditorInfo.IME_FLAG_NO_PERSONALIZED_LEARNING;
        return new PcInput(this);
    }

    @Override
    public boolean onKeyDown(int keyCode, KeyEvent event) {
        String name = keyName(keyCode);
        if (name != null && keys != null) {
            keys.key(name);
            return true;
        }
        int unicode = event.getUnicodeChar();
        if (unicode > 0 && keys != null) {
            keys.text(new String(Character.toChars(unicode)));
            return true;
        }
        return super.onKeyDown(keyCode, event);
    }

    static String keyName(int keyCode) {
        switch (keyCode) {
            case KeyEvent.KEYCODE_DEL:
                return "backspace";
            case KeyEvent.KEYCODE_FORWARD_DEL:
                return "delete";
            case KeyEvent.KEYCODE_ENTER:
            case KeyEvent.KEYCODE_NUMPAD_ENTER:
                return "enter";
            case KeyEvent.KEYCODE_TAB:
                return "tab";
            case KeyEvent.KEYCODE_ESCAPE:
                return "esc";
            case KeyEvent.KEYCODE_DPAD_LEFT:
                return "left";
            case KeyEvent.KEYCODE_DPAD_RIGHT:
                return "right";
            case KeyEvent.KEYCODE_DPAD_UP:
                return "up";
            case KeyEvent.KEYCODE_DPAD_DOWN:
                return "down";
            case KeyEvent.KEYCODE_MOVE_HOME:
                return "home";
            case KeyEvent.KEYCODE_MOVE_END:
                return "end";
            case KeyEvent.KEYCODE_PAGE_UP:
                return "pageup";
            case KeyEvent.KEYCODE_PAGE_DOWN:
                return "pagedown";
            default:
                return null;
        }
    }

    /**
     * What the keyboard types. Text goes to the PC as it is committed; a keyboard that still "composes" a word sends
     * the difference each time (backspaces for what changed, then the new letters), so the PC shows the same thing.
     */
    private final class PcInput extends BaseInputConnection {
        private String composing = "";

        PcInput(View view) {
            super(view, false);
        }

        @Override
        public boolean commitText(CharSequence text, int newCursorPosition) {
            replaceComposing(text.toString());
            composing = "";
            return true;
        }

        @Override
        public boolean setComposingText(CharSequence text, int newCursorPosition) {
            replaceComposing(text.toString());
            composing = text.toString();
            return true;
        }

        @Override
        public boolean finishComposingText() {
            composing = "";
            return true;
        }

        @Override
        public boolean deleteSurroundingText(int beforeLength, int afterLength) {
            if (keys != null) {
                for (int i = 0; i < Math.min(beforeLength, 200); i++) {
                    keys.key("backspace");
                }
                for (int i = 0; i < Math.min(afterLength, 200); i++) {
                    keys.key("delete");
                }
            }
            return true;
        }

        @Override
        public boolean sendKeyEvent(KeyEvent event) {
            if (event.getAction() == KeyEvent.ACTION_DOWN) {
                onKeyDown(event.getKeyCode(), event);
            }
            return true;
        }

        @Override
        public boolean performEditorAction(int actionCode) {
            if (keys != null) {
                keys.key("enter");
            }
            return true;
        }

        private void replaceComposing(String now) {
            if (keys == null) {
                return;
            }
            int same = 0;
            while (same < composing.length() && same < now.length() && composing.charAt(same) == now.charAt(same)) {
                same++;
            }
            for (int i = same; i < composing.length(); i++) {
                keys.key("backspace");
            }
            if (same < now.length()) {
                keys.text(now.substring(same));
            }
        }
    }
}
