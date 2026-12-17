package com.pocketpc.app;

import android.app.Activity;
import android.content.res.ColorStateList;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.preference.PreferenceManager;
import android.view.Menu;
import android.widget.Button;
import android.widget.PopupMenu;
import android.widget.Toast;

import com.limelight.R;
import com.pocketpc.core.ClickMode;

/**
 * The Right-click button (see README, "Right-click button"), on the stream's quick buttons and on the touchpad
 * screen.
 * <ul>
 * <li>Tap: the next tap on the picture (or the pad) is a right click, then taps are left clicks again (one-shot, the
 * default). Sticky (Settings, or the hold menu): every tap is a right click until the button is tapped again.</li>
 * <li>Hold: right, middle or left click, and one-shot or sticky.</li>
 * <li>Off it shows 🖱 as usual. On, a bold "R" (or "M") on amber; sticky also gets a thick white ring.</li>
 * </ul>
 * The {@link ClickMode} goes back to left click when its screen resets it (the controls close, the app leaves the
 * screen, the connection ends); this button follows it.
 */
final class RightClickButton {
    private static final int ON_COLOR = 0xFFFFB300;
    private static final int ON_RING_ONE_SHOT = 0xFFFFE082;

    private final Activity activity;
    private final Button view;
    private final ClickMode mode;
    private final float density;
    /** How the button looks when off: the stream's dark pill (null), or the touchpad's own button look. */
    private final Drawable offBackground;
    private final ColorStateList offTextColors;
    private final Typeface offTypeface;
    private Toast toast;

    /**
     * @param pill true on the stream (a dark rounded pill like the other quick buttons); false keeps the button's own
     *             look while off (the touchpad screen)
     */
    RightClickButton(Activity activity, Button view, ClickMode mode, boolean pill) {
        this.activity = activity;
        this.view = view;
        this.mode = mode;
        this.density = activity.getResources().getDisplayMetrics().density;
        this.offBackground = pill ? null : view.getBackground();
        this.offTextColors = view.getTextColors();
        this.offTypeface = view.getTypeface();
        view.setAllCaps(false);
        view.setOnClickListener(v -> {
            mode.toggleRight();
            tell();
        });
        view.setOnLongClickListener(v -> {
            showMenu();
            return true;
        });
        mode.setListener((armed, style) -> update());
        update();
    }

    /** Shows what the next tap does. */
    void update() {
        ClickMode.Button armed = mode.peek();
        boolean sticky = mode.style() == ClickMode.Style.STICKY;
        if (armed == ClickMode.Button.LEFT) {
            view.setText(R.string.pocketpc_quick_right_click_icon);
            view.setTextColor(offTextColors);
            view.setTypeface(offTypeface);
            view.setBackground(offBackground != null ? offBackground : pill(0x99000000, 0x66FFFFFF, 1));
            view.setContentDescription(activity.getString(R.string.pocketpc_quick_right_click_description));
        } else {
            boolean right = armed == ClickMode.Button.RIGHT;
            view.setText(right ? R.string.pocketpc_quick_right_click_on : R.string.pocketpc_quick_middle_click_on);
            view.setTextColor(Color.BLACK);
            view.setTypeface(Typeface.DEFAULT_BOLD);
            view.setBackground(pill(ON_COLOR, sticky ? Color.WHITE : ON_RING_ONE_SHOT, sticky ? 3 : 1));
            view.setContentDescription(activity.getString(describe(armed, sticky)));
        }
        // The same width whatever it shows, so the buttons beside it don't jump.
        view.setMinWidth((int) (40 * density));
        view.setMinimumWidth((int) (40 * density));
    }

    private static int describe(ClickMode.Button armed, boolean sticky) {
        if (armed == ClickMode.Button.LEFT) {
            return R.string.pocketpc_click_off;
        }
        if (armed == ClickMode.Button.MIDDLE) {
            return sticky ? R.string.pocketpc_click_middle_sticky : R.string.pocketpc_click_middle_one_shot;
        }
        return sticky ? R.string.pocketpc_click_right_sticky : R.string.pocketpc_click_right_one_shot;
    }

    /** What a tap did, in a short toast. */
    private void tell() {
        show(activity.getString(describe(mode.peek(), mode.style() == ClickMode.Style.STICKY)));
    }

    /** Hold: right, middle or left click, and one-shot or sticky (the same setting as in Settings). */
    private void showMenu() {
        ClickMode.Button armed = mode.peek();
        PopupMenu menu = new PopupMenu(activity, view);
        Menu m = menu.getMenu();
        m.add(0, 1, 0, R.string.pocketpc_click_menu_right);
        m.add(0, 2, 1, R.string.pocketpc_click_menu_middle);
        m.add(0, 3, 2, R.string.pocketpc_click_menu_left);
        m.setGroupCheckable(0, true, true);
        m.findItem(armed == ClickMode.Button.RIGHT ? 1 : armed == ClickMode.Button.MIDDLE ? 2 : 3).setChecked(true);
        m.add(1, 11, 3, R.string.pocketpc_click_menu_one_shot);
        m.add(1, 12, 4, R.string.pocketpc_click_menu_sticky);
        m.setGroupCheckable(1, true, true);
        m.findItem(mode.style() == ClickMode.Style.STICKY ? 12 : 11).setChecked(true);
        menu.setOnMenuItemClickListener(item -> {
            switch (item.getItemId()) {
                case 1:
                    mode.arm(ClickMode.Button.RIGHT);
                    tell();
                    return true;
                case 2:
                    mode.arm(ClickMode.Button.MIDDLE);
                    tell();
                    return true;
                case 3:
                    mode.arm(ClickMode.Button.LEFT);
                    tell();
                    return true;
                case 11:
                case 12: {
                    ClickMode.Style style = item.getItemId() == 12 ? ClickMode.Style.STICKY : ClickMode.Style.ONE_SHOT;
                    mode.setStyle(style);
                    PreferenceManager.getDefaultSharedPreferences(activity).edit()
                            .putString(StreamSafety.PREF_RIGHT_CLICK_STYLE, style.value()).apply();
                    show(activity.getString(style == ClickMode.Style.STICKY
                            ? R.string.pocketpc_click_style_sticky : R.string.pocketpc_click_style_one_shot));
                    return true;
                }
                default:
                    return false;
            }
        });
        menu.show();
    }

    private GradientDrawable pill(int fill, int stroke, int strokeDp) {
        GradientDrawable pill = new GradientDrawable();
        pill.setColor(fill);
        pill.setCornerRadius(16 * density);
        pill.setStroke((int) Math.max(1, strokeDp * density), stroke);
        return pill;
    }

    /** One toast at a time: tapping again replaces it. */
    private void show(String text) {
        if (toast != null) {
            toast.cancel();
        }
        toast = Toast.makeText(activity, text, Toast.LENGTH_SHORT);
        toast.show();
    }
}
