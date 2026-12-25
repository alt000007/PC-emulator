package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.graphics.Color;
import android.graphics.Rect;
import android.graphics.drawable.GradientDrawable;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.inputmethod.InputMethodManager;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import com.limelight.R;
import com.limelight.nvstream.NvConnection;
import com.limelight.nvstream.input.KeyboardPacket;
import com.pocketpc.core.InputGuard;
import com.pocketpc.core.ModifierHold;
import com.pocketpc.core.PcKeys;
import com.pocketpc.core.ScrollEngine;
import com.pocketpc.core.ScrollHold;
import com.pocketpc.core.StickyModifiers;
import com.pocketpc.core.StreamTouch;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

/**
 * The shortcuts panel, scrolling and typing over the stream. Everything goes through the stream's own connection and so
 * through {@link InputGuard}: paused, idle or ended, the PC is let go of as before.
 */
final class StreamControls {

    /** The stream screen, beyond what {@link RemoteTools.Link} gives. */
    interface Host {
        void toggleKeyboard();

        /** The buttons' look or place changed. */
        void onLookChanged();

        /** Where the stream's buttons end at the top (0 when they are at the bottom). */
        int topInset();

        int bottomInset();
    }

    private static final float Z_DP = 60; // under the exit button, over the game controls
    private static final long SENT_MS = 1100;
    private static final int TEXT_CHUNK = 32;
    private static final long TEXT_CHUNK_MS = 20;

    private final Activity activity;
    private final NvConnection conn;
    private final InputGuard guard;
    private final Host host;
    private final FrameLayout root;
    private final float density;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Handler typing = new Handler(Looper.getMainLooper());
    /** When the next piece of text may go. */
    private long typeAt;
    final ControlSettings settings;
    private final RemoteTools tools;
    private final ControlPanel panel;
    private final TextBar textBar;
    private final ModifierHold hold;
    private final ScrollStrip strip;
    private final LinearLayout scrollButtons;
    private final HorizontalScrollView pinsScroll;
    private final LinearLayout pins;
    private final TextView sent;
    private final Runnable hideSent;
    private final Runnable holdTick = this::tickHold;
    /** Buttons and keys that went down with modifiers around them. */
    private final Set<Integer> wrapped = new HashSet<>();
    private StreamTouch touch;
    private boolean scrollMode;
    private boolean precision;
    private boolean started;
    private boolean pip;
    private Runnable waiting;
    /** How much of the bottom the phone's keyboard covers. */
    private int keyboardHeight;

    StreamControls(Activity activity, FrameLayout root, NvConnection conn, RemoteTools.Link link, Host host) {
        this.activity = activity;
        this.root = root;
        this.conn = conn;
        this.guard = conn.getInputGuard();
        this.host = host;
        density = activity.getResources().getDisplayMetrics().density;
        settings = new ControlSettings(activity);
        tools = new RemoteTools(activity, link);
        hold = new ModifierHold(new ModifierHold.Output() {
            @Override
            public void key(int vk, boolean down) {
                conn.sendKeyboardInput(code(vk), down ? KeyboardPacket.KEY_DOWN : KeyboardPacket.KEY_UP, (byte) 0, (byte) 0);
            }

            @Override
            public boolean isDown(int vk) {
                return guard.isKeyHeld(code(vk));
            }
        });
        panel = new ControlPanel(activity, settings, tools, new PanelHost());
        textBar = new TextBar(activity, settings, new TextBar.Output() {
            @Override
            public boolean canSend() {
                return StreamControls.this.canSend();
            }

            @Override
            public void text(String text) {
                type(text);
            }

            @Override
            public void key(String name) {
                enqueue(() -> press(name, StickyModifiers.Active.NONE)); // after the text before it
            }

            @Override
            public void sent(String label) {
                showSent(label);
            }

            @Override
            public void closed() {
                place();
            }
        });
        textBar.setVisibility(View.GONE);
        strip = new ScrollStrip(activity, new ScrollEngine(this::scroll, settings.scroll));
        scrollButtons = new LinearLayout(activity);
        scrollButtons.setOrientation(LinearLayout.VERTICAL);
        pins = new LinearLayout(activity);
        pinsScroll = new HorizontalScrollView(activity);
        pinsScroll.setHorizontalScrollBarEnabled(false);
        pinsScroll.addView(pins);
        sent = new TextView(activity);
        sent.setTextColor(Color.WHITE);
        sent.setTextSize(TypedValue.COMPLEX_UNIT_SP, 16);
        GradientDrawable chip = new GradientDrawable();
        chip.setColor(0xCC202020);
        chip.setCornerRadius(18 * density);
        sent.setBackground(chip);
        int pad = (int) (12 * density);
        sent.setPadding(pad, pad / 2, pad, pad / 2);
        sent.setVisibility(View.GONE);
        hideSent = () -> sent.setVisibility(View.GONE);
        panel.setBackgroundColor(0xB3101010);
        panel.setPadding(pad / 2, pad / 2, pad / 2, pad / 2);
        for (View view : new View[] {strip, scrollButtons, pinsScroll, panel, textBar, sent}) {
            view.setTranslationZ(Z_DP * density);
            root.addView(view, new FrameLayout.LayoutParams(FrameLayout.LayoutParams.WRAP_CONTENT, FrameLayout.LayoutParams.WRAP_CONTENT));
        }
        applySettings();
    }

    /** The touches on the picture, once the stream screen has made them. */
    void setTouch(StreamTouch value) {
        touch = value;
        touch.setScroller(new ScrollEngine(this::scroll, settings.scroll), density);
        touch.setScrollMode(scrollMode);
        touch.setPrecision(precision);
    }

    private void applySettings() {
        scrollButtons.removeAllViews();
        for (int direction = 1; direction >= -1; direction -= 2) {
            Button button = panel.button(direction > 0 ? "▲" : "▼");
            button.setContentDescription(activity.getString(direction > 0 ? R.string.pocketpc_scroll_up : R.string.pocketpc_scroll_down));
            RepeatTouch.scroll(button, new ScrollHold(this::scroll, settings.scroll), direction, 0, settings);
            LinearLayout.LayoutParams p = new LinearLayout.LayoutParams((int) (48 * density * settings.scale()), (int) (56 * density * settings.scale()));
            p.topMargin = (int) (6 * density);
            scrollButtons.addView(button, p);
        }
        float alpha = settings.opacity / 100f;
        for (View view : new View[] {strip, scrollButtons, pinsScroll, panel}) {
            view.setAlpha(alpha);
        }
        panel.fillPins(pins);
        place();
    }

    /** The phone's keyboard opened or closed over the stream: the panel moves above it. Asked every moment. */
    void checkKeyboard() {
        if (root.getHeight() == 0) {
            return;
        }
        Rect visible = new Rect();
        root.getWindowVisibleDisplayFrame(visible);
        int[] at = new int[2];
        root.getLocationOnScreen(at);
        int covered = Math.max(0, at[1] + root.getHeight() - visible.bottom);
        if (covered < root.getHeight() / 8) {
            covered = 0; // the navigation bar
        }
        if (covered != keyboardHeight) {
            keyboardHeight = covered;
            place();
        }
    }

    /** Puts everything where it belongs for the screen's shape and the settings. */
    void place() {
        int width = root.getWidth();
        int height = root.getHeight();
        if (width == 0 || height == 0) {
            return;
        }
        boolean wide = width > height;
        int gap = (int) (6 * density);
        int top = host.topInset();
        int bottom = Math.max(host.bottomInset(), keyboardHeight);
        int side = settings.leftHanded ? Gravity.LEFT : Gravity.RIGHT;
        boolean open = panel.isOpen();

        FrameLayout.LayoutParams panelParams;
        if (wide) {
            panelParams = new FrameLayout.LayoutParams((int) Math.min(width * 0.45f, 340 * density * settings.scale()),
                    Math.max(1, height - top - bottom), Gravity.TOP | side);
            panelParams.topMargin = top;
        } else {
            panelParams = new FrameLayout.LayoutParams(width,
                    Math.max(1, Math.min((int) (height * 0.42f), height - top - bottom)), Gravity.BOTTOM);
            panelParams.bottomMargin = bottom;
        }
        panel.setLayoutParams(panelParams);
        int panelSide = open && wide ? panelParams.width : 0;
        int panelBottom = open && !wide ? panelParams.height + bottom : 0;

        int stripWidth = (int) (36 * density);
        FrameLayout.LayoutParams stripParams = new FrameLayout.LayoutParams(stripWidth, Math.max(1, (height - panelBottom) * 6 / 10), Gravity.TOP | side);
        stripParams.topMargin = (height - panelBottom) * 2 / 10;
        margin(stripParams, side, panelSide + gap);
        strip.setLayoutParams(stripParams);
        strip.setVisibility(settings.streamStrip && !pip ? View.VISIBLE : View.GONE);

        FrameLayout.LayoutParams buttonParams = new FrameLayout.LayoutParams(FrameLayout.LayoutParams.WRAP_CONTENT,
                FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.TOP | side);
        buttonParams.topMargin = Math.max(top, (int) ((height - panelBottom) / 2 - 62 * density * settings.scale()));
        margin(buttonParams, side, panelSide + gap + (settings.streamStrip ? stripWidth + gap : 0));
        scrollButtons.setLayoutParams(buttonParams);
        scrollButtons.setVisibility(settings.scrollButtons && !pip ? View.VISIBLE : View.GONE);

        // The pinned shortcuts on the other end of the screen from the buttons at the top.
        FrameLayout.LayoutParams pinParams = new FrameLayout.LayoutParams(FrameLayout.LayoutParams.WRAP_CONTENT,
                FrameLayout.LayoutParams.WRAP_CONTENT, (settings.otherSide ? Gravity.TOP : Gravity.BOTTOM) | Gravity.CENTER_HORIZONTAL);
        pinParams.setMargins(gap, gap, gap, gap + (settings.otherSide ? 0 : keyboardHeight));
        pinsScroll.setLayoutParams(pinParams);
        pinsScroll.setVisibility(settings.streamPins && !open && !textBar.isOpen() && !pip ? View.VISIBLE : View.GONE);

        // The text box at the top, beside an open panel: the phone's keyboard covers the bottom.
        int otherEdge = panelSide == 0 ? Gravity.CENTER_HORIZONTAL : side == Gravity.LEFT ? Gravity.RIGHT : Gravity.LEFT;
        FrameLayout.LayoutParams textParams = new FrameLayout.LayoutParams((int) Math.min(width - panelSide, 560 * density),
                FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.TOP | otherEdge);
        textParams.topMargin = top;
        textBar.setLayoutParams(textParams);

        FrameLayout.LayoutParams sentParams = new FrameLayout.LayoutParams(FrameLayout.LayoutParams.WRAP_CONTENT,
                FrameLayout.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.CENTER_HORIZONTAL);
        sentParams.topMargin = top + (int) ((textBar.isOpen() ? 120 : 48) * density); // below the text box
        sent.setLayoutParams(sentParams);
        if (pip) {
            sent.setVisibility(View.GONE);
        }
    }

    private static void margin(FrameLayout.LayoutParams params, int side, int margin) {
        if (side == Gravity.LEFT) {
            params.leftMargin = margin;
        } else {
            params.rightMargin = margin;
        }
    }

    /** The panel out of the way (editing the game controls). */
    void closePanel() {
        panel.close();
    }

    // ---- The buttons at the top ----

    void togglePanel() {
        panel.toggle();
    }

    boolean isPanelOpen() {
        return panel.isOpen();
    }

    boolean isScrollMode() {
        return scrollMode;
    }

    void setScrollMode(boolean on) {
        scrollMode = on;
        if (touch != null) {
            touch.setScrollMode(on);
        }
    }

    private void setPrecise(boolean on) {
        precision = on;
        if (touch != null) {
            touch.setPrecision(on);
        }
    }

    // ---- What the stream screen tells ----

    void onStarted() {
        started = true;
        place();
    }

    /** The PC's link is up: the bigger pointer, if wanted. */
    void onLinked() {
        if (settings.pointerSize > 0) {
            tools.setPointerSize(settings.pointerSize);
        }
    }

    /** The program in front on the PC. */
    void onApp(String process, String name) {
        panel.setApp(process, name);
    }

    /** Left the front (a dialog, the notification shade) or came back. Nothing stays down meanwhile. */
    void onForeground(boolean foreground) {
        if (!foreground) {
            stopScrolling();
            letGoOnPc();
            return;
        }
        Runnable action = waiting;
        waiting = null;
        if (action != null) {
            handler.post(action);
        }
    }

    /** Another app, home, screen off: every modifier off. */
    void onBackground() {
        waiting = null;
        typing.removeCallbacksAndMessages(null);
        typeAt = 0;
        stopScrolling();
        panel.letGo();
    }

    void onEnded() {
        started = false;
        onBackground();
        tools.dismiss();
    }

    void onPictureInPicture(boolean inPip) {
        pip = inPip;
        if (inPip) {
            panel.close();
            textBar.close();
        }
        place();
    }

    private void stopScrolling() {
        strip.stop();
        if (touch != null) {
            touch.reset();
        }
    }

    // ---- Input with the sticky modifiers ----

    private boolean canSend() {
        return started && !guard.isPaused();
    }

    private void letGoOnPc() {
        wrapped.clear();
        hold.reset();
        handler.removeCallbacks(holdTick);
    }

    private void tickHold() {
        hold.tick(SystemClock.uptimeMillis());
        scheduleHold();
    }

    private void scheduleHold() {
        handler.removeCallbacks(holdTick);
        if (hold.nextDeadline() >= 0) {
            handler.postAtTime(holdTick, hold.nextDeadline() + 1);
        }
    }

    /**
     * A mouse button or key goes down: presses the active modifiers first. {@code id} says which, for {@link #up}.
     * Returns the modifier bits for a key's packet.
     */
    int down(int id, boolean key) {
        if ((key && isModifier(id)) || !canSend() || (!panel.sticky().anyActive() && !hold.isHolding())) {
            return 0;
        }
        if (!wrapped.add(id)) {
            return 0;
        }
        StickyModifiers.Active with = panel.sticky().take();
        hold.before(with);
        if (key) {
            hold.keyPressed();
        }
        if (!with.isEmpty()) {
            showSent(with.prefix() + (key ? PcKeys.labelOf(id & 0xFF) : activity.getString(R.string.pocketpc_sent_click)));
        }
        return bits(with);
    }

    /** Shift, Ctrl, Alt or Win from the phone's keyboard: part of the key that follows. */
    private static boolean isModifier(int id) {
        int vk = id & 0xFF;
        return (vk >= 0x10 && vk <= 0x12) || (vk >= 0xA0 && vk <= 0xA5) || vk == 0x5B || vk == 0x5C;
    }

    /** A short tick for a click, unless switched off. */
    void tick() {
        settings.tick(root);
    }

    /** It is up again. */
    void up(int id) {
        if (wrapped.remove(id)) {
            hold.after(SystemClock.uptimeMillis());
            scheduleHold();
        }
    }

    /** The phone's keyboard typed this: with a modifier on it is a shortcut. Returns whether it was sent as one. */
    boolean typed(String text) {
        if (!canSend() || !panel.sticky().anyActive() || text.length() != 1) {
            return false;
        }
        int vk = PcKeys.vkForChar(text.charAt(0));
        if (vk == 0) {
            return false;
        }
        StickyModifiers.Active with = panel.sticky().take();
        press(vk, with);
        showSent(with.prefix() + text.toUpperCase(java.util.Locale.ROOT));
        return true;
    }

    private void press(String name, StickyModifiers.Active with) {
        PcKeys.Combo combo = PcKeys.parse(name);
        if (combo == null) {
            return;
        }
        List<StickyModifiers.Modifier> all = new ArrayList<>(combo.modifiers);
        for (StickyModifiers.Modifier m : with.modifiers) {
            if (!all.contains(m)) {
                all.add(m);
            }
        }
        press(combo.vk, new StickyModifiers.Active(all, with.keep));
    }

    private void press(int vk, StickyModifiers.Active with) {
        hold.before(with);
        hold.keyPressed();
        if (vk != 0) {
            conn.sendKeyboardInput(code(vk), KeyboardPacket.KEY_DOWN, (byte) bits(with), (byte) 0);
            conn.sendKeyboardInput(code(vk), KeyboardPacket.KEY_UP, (byte) bits(with), (byte) 0);
        }
        hold.after(SystemClock.uptimeMillis());
        scheduleHold();
    }

    /** Every way to scroll ends here. A modifier for one time stays on: scrolling is many small events. */
    void scroll(int vertical, int horizontal) {
        if (!canSend()) {
            return;
        }
        StickyModifiers.Active with = panel.sticky().peek();
        boolean wrap = !with.isEmpty();
        if (wrap) {
            hold.before(new StickyModifiers.Active(with.modifiers, true));
        }
        if (vertical != 0) {
            conn.sendMouseHighResScroll((short) Math.max(Short.MIN_VALUE, Math.min(Short.MAX_VALUE, vertical)));
        }
        if (horizontal != 0) {
            conn.sendMouseHighResHScroll((short) Math.max(Short.MIN_VALUE, Math.min(Short.MAX_VALUE, horizontal)));
        }
        if (wrap) {
            hold.after(SystemClock.uptimeMillis());
            scheduleHold();
        }
    }

    /** Text in small pieces, a moment apart: the stream's queue is short. */
    private void type(String text) {
        for (int at = 0; at < text.length(); ) {
            int end = Math.min(text.length(), at + TEXT_CHUNK);
            if (end < text.length() && Character.isHighSurrogate(text.charAt(end - 1))) {
                end--;
            }
            String part = text.substring(at, end);
            enqueue(() -> conn.sendUtf8Text(part));
            at = end;
        }
    }

    private void enqueue(Runnable send) {
        long at = Math.max(SystemClock.uptimeMillis(), typeAt);
        typeAt = at + TEXT_CHUNK_MS;
        typing.postAtTime(() -> {
            if (canSend()) {
                guard.noteUserActivity(); // the person's text, still on its way (TextBar limits it to a few seconds)
                send.run();
            }
        }, at);
    }

    private static short code(int vk) {
        return (short) (0x8000 | vk);
    }

    private static int bits(StickyModifiers.Active with) {
        int bits = 0;
        for (StickyModifiers.Modifier m : with.modifiers) {
            switch (m) {
                case CTRL:
                    bits |= KeyboardPacket.MODIFIER_CTRL;
                    break;
                case SHIFT:
                    bits |= KeyboardPacket.MODIFIER_SHIFT;
                    break;
                case ALT:
                    bits |= KeyboardPacket.MODIFIER_ALT;
                    break;
                default:
                    bits |= KeyboardPacket.MODIFIER_META;
                    break;
            }
        }
        return bits;
    }

    private void showSent(String label) {
        if (!settings.showSent || pip) {
            return;
        }
        sent.setText(label);
        sent.setVisibility(View.VISIBLE);
        handler.removeCallbacks(hideSent);
        handler.postDelayed(hideSent, SENT_MS);
    }

    void showSettings() {
        LinearLayout box = new LinearLayout(activity);
        box.setOrientation(LinearLayout.VERTICAL);
        int pad = (int) (24 * density);
        box.setPadding(pad, 0, pad, 0);
        int pointerBefore = settings.pointerSize;
        ControlSettingsForm form = new ControlSettingsForm(activity, settings, true, box);
        ScrollView scroll = new ScrollView(activity);
        scroll.addView(box);
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_controls_settings)
                .setView(scroll)
                .setPositiveButton(android.R.string.ok, (d, which) -> {
                    form.save();
                    panel.rebuild();
                    applySettings();
                    if (settings.pointerSize != pointerBefore) {
                        tools.setPointerSize(settings.pointerSize);
                    }
                    host.onLookChanged();
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private final class PanelHost implements ControlPanel.Host {
        @Override
        public boolean canSend() {
            return StreamControls.this.canSend();
        }

        @Override
        public void whenReady(Runnable action) {
            if (!guard.isPausedFor(InputGuard.PAUSE_BACKGROUND)) {
                action.run();
            } else {
                waiting = action;
            }
        }

        @Override
        public void key(String name, StickyModifiers.Active with) {
            press(name, with);
        }

        @Override
        public void nudge(int dx, int dy) {
            if (canSend()) {
                conn.sendMouseMove((short) dx, (short) dy);
            }
        }

        @Override
        public void releaseModifiers() {
            letGoOnPc();
        }

        @Override
        public void sent(String label) {
            showSent(label);
        }

        @Override
        public boolean isPrecise() {
            return precision;
        }

        @Override
        public void setPrecise(boolean on) {
            StreamControls.this.setPrecise(on);
        }

        @Override
        public void openTextBar() {
            textBar.open();
            place();
        }

        @Override
        public void toggleKeyboard() {
            host.toggleKeyboard();
        }

        @Override
        public void showSettings() {
            StreamControls.this.showSettings();
        }

        @Override
        public void onPanelChanged(boolean open) {
            place();
            host.onLookChanged();
        }

        @Override
        public void onPinsChanged() {
            panel.fillPins(pins);
        }
    }
}
