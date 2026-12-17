package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.graphics.Color;
import android.graphics.drawable.GradientDrawable;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.preference.PreferenceManager;
import android.util.DisplayMetrics;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.Toast;

import com.limelight.LimeLog;
import com.limelight.R;
import com.limelight.nvstream.NvConnection;
import com.limelight.nvstream.input.KeyboardPacket;
import com.pocketpc.core.GameControls;
import com.pocketpc.core.GameLayout;
import com.pocketpc.core.InputGuard;

/**
 * The game controls on the stream (see README, "Game controls"): the views, the engine that turns touches into keys
 * and mouse input, and the layout editor. Everything goes through the stream's input guard, so the PC's own mouse and
 * keyboard win, pauses and the idle release apply, and letting go always reaches the PC.
 * <p>
 * The Xbox-style gamepad isn't here: that is Moonlight's own on-screen controller (the Gamepad layout).
 * <p>
 * Upright (portrait) the layout's portrait version shows, or, without one, its controls fitted into the bottom part of
 * the screen; editing upright saves the portrait version and leaves the landscape one alone (see README,
 * "Orientation button"). Turning the phone lets go of everything first, then shows the other version.
 * Main thread only.
 */
public final class GameControlsOverlay {

    /** What the stream screen does for the controls. */
    public interface Listener {
        /** Editing started or ended (input to the PC pauses while editing). */
        void onEditingChanged(boolean editing);

        /** The person saved the edited layout. */
        void onLayoutEdited(GameLayout layout);

        /** A chat button: open the phone's keyboard. */
        void openKeyboard();
    }

    private static final long TICK_MS = 16;
    /** Moonlight's setting for the on-screen controller's buzz. */
    private static final String PREF_VIBRATE = "checkbox_vibrate_osc";

    private final Activity activity;
    private final FrameLayout root;
    private final NvConnection conn;
    private final Listener listener;
    private final GameControls engine;
    private final ControlsLayer layer;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final float density;
    private boolean shown;
    private boolean hiddenForPip;
    private boolean ticking;
    private final Runnable tick = new Runnable() {
        @Override
        public void run() {
            if (!shown || layer.isEditing()) {
                ticking = false;
                return;
            }
            engine.tick(SystemClock.uptimeMillis());
            layer.refresh();
            main.postDelayed(this, TICK_MS);
        }
    };

    /** The layout as saved (both versions); what shows is {@link GameLayout#forScreen} of it. */
    private GameLayout stored;
    /** Whether the version showing is the portrait one. */
    private boolean shownTall;

    // Editing
    private GameLayout working;
    private boolean dirty;
    private LinearLayout editorBar;

    public GameControlsOverlay(Activity activity, FrameLayout root, NvConnection conn, Listener listener) {
        this.activity = activity;
        this.root = root;
        this.conn = conn;
        this.listener = listener;
        this.density = activity.getResources().getDisplayMetrics().density;
        this.engine = new GameControls(new StreamOutput());
        this.layer = new ControlsLayer(activity, engine);
        layer.setVisibility(View.GONE);
        // Above the stream (and Moonlight's overlays), below the exit button and the quick buttons (Z 64 dp).
        layer.setTranslationZ(8 * density);
        layer.setElevation(8 * density);
        root.addView(layer, new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MATCH_PARENT, FrameLayout.LayoutParams.MATCH_PARENT));
    }

    /** Shows these controls (any held input from before is let go first). */
    public void show(GameLayout layout) {
        if (layer.isEditing()) {
            finishEditing(false);
        }
        stored = layout.copy();
        shownTall = isTall();
        engine.setLayout(stored.forScreen(shownTall, heightOverWidth()));
        layer.setLayout(engine.layout());
        layer.setVibrate(PreferenceManager.getDefaultSharedPreferences(activity).getBoolean(PREF_VIBRATE, true));
        shown = true;
        layer.setVisibility(hiddenForPip ? View.GONE : View.VISIBLE);
        startTicking();
        LimeLog.info("PocketPC: game controls shown: " + layout.id);
    }

    /** Hides the controls, letting go of everything they hold. */
    public void hide() {
        if (layer.isEditing()) {
            finishEditing(false);
        }
        releaseAll();
        shown = false;
        stored = null;
        layer.setVisibility(View.GONE);
        layer.setLayout(new GameLayout());
    }

    /**
     * The screen turned (or changed size): with everything let go of first, the other version shows (an edit in
     * progress is kept for the version it was made on).
     */
    public void onScreenShapeChanged() {
        if (!shown || stored == null) {
            return;
        }
        boolean tall = isTall();
        if (tall == shownTall) {
            layer.refresh();
            return;
        }
        if (layer.isEditing()) {
            finishEditing(dirty);
        }
        releaseAll();
        shownTall = tall;
        engine.setLayout(stored.forScreen(shownTall, heightOverWidth()));
        layer.setLayout(engine.layout());
        startTicking();
        LimeLog.info("PocketPC: game controls now " + (tall ? "portrait" : "landscape")
                + (tall && !stored.hasPortrait() ? " (made from the landscape layout)" : ""));
    }

    /** Whether the stream screen is taller than wide. */
    private boolean isTall() {
        int[] size = screenSize();
        return size[1] > size[0];
    }

    /** The stream screen's height over its width. */
    private float heightOverWidth() {
        int[] size = screenSize();
        return size[0] > 0 ? (float) size[1] / size[0] : 1f;
    }

    private int[] screenSize() {
        int width = root.getWidth();
        int height = root.getHeight();
        if (width <= 0 || height <= 0) {
            DisplayMetrics metrics = activity.getResources().getDisplayMetrics();
            width = metrics.widthPixels;
            height = metrics.heightPixels;
        }
        return new int[] {width, height};
    }

    public boolean isShown() {
        return shown;
    }

    /** The layout being shown (null when hidden). */
    public GameLayout layout() {
        return shown ? engine.layout() : null;
    }

    /** Lets go of every key and button the controls hold and forgets every finger on them. */
    public void releaseAll() {
        engine.releaseAll();
        layer.releaseFingers();
        layer.refresh();
    }

    /** Picture-in-picture: no controls on the little window. */
    public void setHiddenForPip(boolean hidden) {
        hiddenForPip = hidden;
        if (hidden) {
            releaseAll();
        }
        layer.setVisibility(shown && !hidden ? View.VISIBLE : View.GONE);
    }

    /** The whole layout's opacity, right away (the caller keeps it). */
    public void setOpacity(float opacity) {
        GameLayout layout = layer.isEditing() ? working : engine.layout();
        if (layout != null) {
            layout.opacity = Math.max(GameLayout.MIN_OPACITY, Math.min(1f, opacity));
            layer.applyOpacity();
        }
        if (stored != null && !layer.isEditing()) {
            stored.opacity = Math.max(GameLayout.MIN_OPACITY, Math.min(1f, opacity));
        }
    }

    private void startTicking() {
        if (!ticking && shown) {
            ticking = true;
            main.post(tick);
        }
    }

    // ---- Editing ----

    public boolean isEditing() {
        return layer.isEditing();
    }

    /** Edit mode: drag to move, pinch to resize, tap a control to change it. Input to the PC pauses meanwhile. */
    public void startEditing() {
        if (!shown || layer.isEditing()) {
            return;
        }
        releaseAll();
        working = engine.layout().copy();
        dirty = false;
        layer.setLayout(working);
        layer.setEditing(true, new ControlsLayer.EditListener() {
            @Override
            public void onControlTapped(GameLayout.Control control) {
                editControl(control);
            }

            @Override
            public void onEdited() {
                dirty = true;
            }
        });
        showEditorBar();
        listener.onEditingChanged(true);
        Toast.makeText(activity, shownTall ? R.string.pocketpc_controls_editing_portrait_hint
                : R.string.pocketpc_controls_editing_hint, Toast.LENGTH_LONG).show();
    }

    /** Leaves edit mode, keeping the changes or not. */
    public void finishEditing(boolean save) {
        if (!layer.isEditing()) {
            return;
        }
        layer.setEditing(false, null);
        hideEditorBar();
        if (save && working != null) {
            // Edited upright: the portrait version; sideways: the landscape one. The other version stays as it was.
            GameLayout saved = stored != null ? stored.withEdited(working, shownTall) : working;
            stored = saved.copy();
            engine.setLayout(saved.forScreen(shownTall, heightOverWidth()));
            listener.onLayoutEdited(saved.copy());
        }
        working = null;
        layer.setLayout(engine.layout());
        listener.onEditingChanged(false);
        startTicking();
    }

    private void editControl(GameLayout.Control control) {
        ControlsEditor.editControl(activity, working, control, new ControlsEditor.ControlCallback() {
            @Override
            public void changed(GameLayout.Control c) {
                dirty = true;
                layer.keepOnScreen(c);
                layer.setLayout(working);
                layer.select(c);
            }

            @Override
            public void delete(GameLayout.Control c) {
                dirty = true;
                working.controls.remove(c);
                layer.setLayout(working);
            }

            @Override
            public void duplicate(GameLayout.Control c) {
                GameLayout.Control copy = c.copy();
                copy.x = Math.min(0.95f, c.x + 0.06f);
                copy.y = Math.min(0.95f, c.y + 0.06f);
                if (!working.add(copy)) {
                    Toast.makeText(activity, activity.getString(R.string.pocketpc_controls_too_many, GameLayout.MAX_CONTROLS),
                            Toast.LENGTH_SHORT).show();
                    return;
                }
                dirty = true;
                layer.keepOnScreen(copy);
                layer.setLayout(working);
                layer.select(copy);
            }
        });
    }

    private void addControl() {
        if (working.controls.size() >= GameLayout.MAX_CONTROLS) {
            Toast.makeText(activity, activity.getString(R.string.pocketpc_controls_too_many, GameLayout.MAX_CONTROLS),
                    Toast.LENGTH_SHORT).show();
            return;
        }
        ControlsEditor.addControl(activity, control -> {
            working.add(control);
            dirty = true;
            layer.keepOnScreen(control);
            layer.setLayout(working);
            layer.select(control);
            editControl(control);
        });
    }

    private void cancelEditing() {
        if (!dirty) {
            finishEditing(false);
            return;
        }
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_controls_discard_title)
                .setMessage(R.string.pocketpc_controls_discard_message)
                .setPositiveButton(R.string.pocketpc_controls_discard, (d, w) -> finishEditing(false))
                .setNegativeButton(R.string.pocketpc_controls_keep_editing, null)
                .show();
    }

    private void showEditorBar() {
        if (editorBar == null) {
            editorBar = new LinearLayout(activity);
            editorBar.setOrientation(LinearLayout.HORIZONTAL);
            editorBar.addView(pill(R.string.pocketpc_controls_editor_add, v -> addControl()));
            editorBar.addView(pill(R.string.pocketpc_controls_editor_opacity, v -> {
                final float before = working.opacity;
                ControlsEditor.askOpacity(activity, before, this::setOpacity, value -> {
                    setOpacity(value);
                    dirty |= value != before;
                });
            }));
            editorBar.addView(pill(R.string.pocketpc_controls_editor_cancel, v -> cancelEditing()));
            editorBar.addView(pill(R.string.pocketpc_controls_editor_done, v -> finishEditing(true)));
            FrameLayout.LayoutParams params = new FrameLayout.LayoutParams(
                    FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT,
                    Gravity.BOTTOM | Gravity.CENTER_HORIZONTAL);
            params.bottomMargin = (int) (10 * density);
            editorBar.setTranslationZ(64 * density);
            editorBar.setElevation(64 * density);
            root.addView(editorBar, params);
        }
        editorBar.setVisibility(View.VISIBLE);
    }

    private void hideEditorBar() {
        if (editorBar != null) {
            editorBar.setVisibility(View.GONE);
        }
    }

    /** A pill like the stream's other buttons. */
    private Button pill(int text, View.OnClickListener click) {
        Button button = new Button(activity);
        button.setText(text);
        button.setAllCaps(false);
        button.setTextColor(Color.WHITE);
        button.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14);
        button.setMinHeight(0);
        button.setMinimumHeight(0);
        button.setMinWidth(0);
        button.setMinimumWidth(0);
        button.setPadding((int) (14 * density), (int) (6 * density), (int) (14 * density), (int) (6 * density));
        GradientDrawable pill = new GradientDrawable();
        pill.setColor(0xCC000000);
        pill.setCornerRadius(18 * density);
        pill.setStroke((int) density, 0x88FFFFFF);
        button.setBackground(pill);
        button.setFocusable(false);
        button.setOnClickListener(click);
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        params.leftMargin = params.rightMargin = (int) (4 * density);
        button.setLayoutParams(params);
        return button;
    }

    // ---- To the PC, through the stream's input guard ----

    /**
     * Keys and mouse go over the stream like the phone's own keyboard and mouse. Presses and movement only while the
     * guard allows them (paused for the PC's own mouse and keyboard, safe mode, editing, the stream not on screen,
     * the phone idle); letting go is always sent.
     */
    private final class StreamOutput implements GameControls.Output {
        private InputGuard guard() {
            return conn.getInputGuard();
        }

        private short code(int vk) {
            return (short) (0x8000 | (vk & 0xFF));
        }

        @Override
        public boolean mayPress() {
            return guard().allowMotion();
        }

        @Override
        public boolean isKeyHeld(int vk) {
            return guard().isKeyHeld(code(vk));
        }

        @Override
        public boolean isMouseHeld(int button) {
            return guard().isMouseButtonHeld((byte) button);
        }

        @Override
        public void keyDown(int vk, int modifiers) {
            conn.sendKeyboardInput(code(vk), KeyboardPacket.KEY_DOWN, (byte) modifiers, (byte) 0);
        }

        @Override
        public void keyUp(int vk, int modifiers) {
            conn.sendKeyboardInput(code(vk), KeyboardPacket.KEY_UP, (byte) modifiers, (byte) 0);
        }

        @Override
        public void mouseDown(int button) {
            conn.sendMouseButtonDown((byte) button);
        }

        @Override
        public void mouseUp(int button) {
            conn.sendMouseButtonUp((byte) button);
        }

        @Override
        public void mouseMove(int dx, int dy) {
            while (dx != 0 || dy != 0) {
                int stepX = Math.max(Short.MIN_VALUE, Math.min(Short.MAX_VALUE, dx));
                int stepY = Math.max(Short.MIN_VALUE, Math.min(Short.MAX_VALUE, dy));
                conn.sendMouseMove((short) stepX, (short) stepY);
                dx -= stepX;
                dy -= stepY;
            }
        }

        @Override
        public void scroll(int notches) {
            int n = Math.max(Byte.MIN_VALUE, Math.min(Byte.MAX_VALUE, notches));
            if (n != 0) {
                conn.sendMouseScroll((byte) n);
            }
        }

        @Override
        public void openKeyboard() {
            listener.openKeyboard();
        }
    }
}
