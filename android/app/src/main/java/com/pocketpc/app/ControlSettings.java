package com.pocketpc.app;

import android.content.Context;
import android.content.SharedPreferences;
import android.view.HapticFeedbackConstants;
import android.view.View;

import com.pocketpc.core.ScrollEngine;
import com.pocketpc.core.ShortcutLibrary;

/**
 * How the person likes to control the PC, shared by the touchpad and the stream: scrolling, the shortcut buttons,
 * left-handed use, the buttons' size and place, vibration, and the bigger pointer.
 */
final class ControlSettings {
    static final String PREFS = "pocketpc_touchpad";
    private static final String KEY_SHORTCUTS = "shortcuts";
    private static final String KEY_SCROLL_SPEED = "scroll_speed";
    private static final String KEY_SCROLL_STEPS = "scroll_steps";
    /** The touchpad's own setting before there were scroll strips. */
    private static final String KEY_REVERSE_SCROLL = "reverse_scroll";
    private static final String KEY_MOMENTUM = "scroll_momentum";
    private static final String KEY_TWO_FINGERS = "scroll_two_fingers";
    private static final String KEY_STRIPS = "scroll_strips";
    private static final String KEY_STREAM_STRIP = "scroll_strip_stream";
    private static final String KEY_SCROLL_BUTTONS = "scroll_buttons";
    private static final String KEY_LEFT_HANDED = "left_handed";
    private static final String KEY_SIZE = "button_size";
    private static final String KEY_OPACITY = "toolbar_opacity";
    private static final String KEY_OTHER_SIDE = "toolbar_other_side";
    private static final String KEY_STREAM_PINS = "stream_pins";
    private static final String KEY_PINCH = "stream_pinch_zoom";
    private static final String KEY_HAPTIC = "haptic";
    private static final String KEY_SHOW_SENT = "show_sent";
    private static final String KEY_POINTER = "pointer_size";

    static final int MIN_OPACITY = 30;

    private final SharedPreferences prefs;
    /** Used by every scroll engine directly, so a change applies at once. */
    final ScrollEngine.Settings scroll = new ScrollEngine.Settings();
    boolean twoFingerScroll;
    /** Scroll strips on the touchpad's edges, and one over the stream. */
    boolean strips;
    boolean streamStrip;
    boolean scrollButtons;
    boolean leftHanded;
    /** 0 normal, 1 large, 2 largest. */
    int size;
    /** The stream's buttons, in percent. */
    int opacity;
    /** The stream's buttons at the bottom; the touchpad's above the pad. */
    boolean otherSide;
    /** The pinned shortcuts in a row over the stream. */
    boolean streamPins;
    boolean pinchZoom;
    boolean haptic;
    boolean showSent;
    /** 0: Windows' own size; else 2 to 15. */
    int pointerSize;

    ControlSettings(Context context) {
        prefs = context.getApplicationContext().getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        load();
    }

    void load() {
        scroll.speed = prefs.getFloat(KEY_SCROLL_SPEED, 1f);
        scroll.stepByStep = prefs.getBoolean(KEY_SCROLL_STEPS, false);
        scroll.reverse = prefs.getBoolean(KEY_REVERSE_SCROLL, false);
        scroll.momentum = prefs.getBoolean(KEY_MOMENTUM, true);
        twoFingerScroll = prefs.getBoolean(KEY_TWO_FINGERS, true);
        strips = prefs.getBoolean(KEY_STRIPS, true);
        streamStrip = prefs.getBoolean(KEY_STREAM_STRIP, false);
        scrollButtons = prefs.getBoolean(KEY_SCROLL_BUTTONS, false);
        leftHanded = prefs.getBoolean(KEY_LEFT_HANDED, false);
        size = Math.max(0, Math.min(2, prefs.getInt(KEY_SIZE, 0)));
        opacity = Math.max(MIN_OPACITY, Math.min(100, prefs.getInt(KEY_OPACITY, 100)));
        otherSide = prefs.getBoolean(KEY_OTHER_SIDE, false);
        streamPins = prefs.getBoolean(KEY_STREAM_PINS, false);
        pinchZoom = prefs.getBoolean(KEY_PINCH, true);
        haptic = prefs.getBoolean(KEY_HAPTIC, true);
        showSent = prefs.getBoolean(KEY_SHOW_SENT, true);
        pointerSize = Math.max(0, Math.min(15, prefs.getInt(KEY_POINTER, 0)));
    }

    void save() {
        prefs.edit()
                .putFloat(KEY_SCROLL_SPEED, (float) scroll.speed)
                .putBoolean(KEY_SCROLL_STEPS, scroll.stepByStep)
                .putBoolean(KEY_REVERSE_SCROLL, scroll.reverse)
                .putBoolean(KEY_MOMENTUM, scroll.momentum)
                .putBoolean(KEY_TWO_FINGERS, twoFingerScroll)
                .putBoolean(KEY_STRIPS, strips)
                .putBoolean(KEY_STREAM_STRIP, streamStrip)
                .putBoolean(KEY_SCROLL_BUTTONS, scrollButtons)
                .putBoolean(KEY_LEFT_HANDED, leftHanded)
                .putInt(KEY_SIZE, size)
                .putInt(KEY_OPACITY, opacity)
                .putBoolean(KEY_OTHER_SIDE, otherSide)
                .putBoolean(KEY_STREAM_PINS, streamPins)
                .putBoolean(KEY_PINCH, pinchZoom)
                .putBoolean(KEY_HAPTIC, haptic)
                .putBoolean(KEY_SHOW_SENT, showSent)
                .putInt(KEY_POINTER, pointerSize)
                .apply();
    }

    ShortcutLibrary loadShortcuts() {
        return ShortcutLibrary.fromJson(prefs.getString(KEY_SHORTCUTS, null));
    }

    void saveShortcuts(ShortcutLibrary library) {
        prefs.edit().putString(KEY_SHORTCUTS, library.toJson()).apply();
    }

    /** "Reset settings": everything here back to the defaults, except the person's own shortcuts. */
    static void reset(Context context) {
        SharedPreferences prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        String shortcuts = prefs.getString(KEY_SHORTCUTS, null);
        SharedPreferences.Editor editor = prefs.edit().clear();
        if (shortcuts != null) {
            editor.putString(KEY_SHORTCUTS, shortcuts);
        }
        editor.commit();
    }

    /** How much bigger buttons are than normal. */
    float scale() {
        return size == 0 ? 1f : size == 1 ? 1.25f : 1.5f;
    }

    /** A short tick under the finger, unless switched off. */
    void tick(View view) {
        if (haptic && view != null) {
            view.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);
        }
    }
}
