package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.graphics.Color;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.content.res.ColorStateList;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.InputType;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.widget.ArrayAdapter;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.PopupMenu;
import android.widget.ScrollView;
import android.widget.Spinner;
import android.widget.TextView;
import android.widget.Toast;

import com.limelight.R;
import com.pocketpc.core.PcKeys;
import com.pocketpc.core.Shortcut;
import com.pocketpc.core.ShortcutLibrary;
import com.pocketpc.core.StickyModifiers;

import java.util.ArrayList;
import java.util.EnumMap;
import java.util.List;
import java.util.Map;

/**
 * The shortcuts panel, the same on the touchpad and over the stream: sticky Ctrl, Shift, Alt and Win; the shortcuts of
 * the program in front on the PC, the common ones and the person's own; and the other tools (text box, clipboard,
 * windows, quick launcher, nudge arrows, settings). Also the row of pinned shortcuts ({@link #fillPins}).
 * <p>
 * Closing it switches every modifier off and lets go of it on the PC.
 */
final class ControlPanel extends LinearLayout {

    /** The screen the panel is on. */
    interface Host {
        /** Whether keys reach the PC now (else nothing is sent, and one-time modifiers stay). */
        boolean canSend();

        /** Runs this once keys reach the PC again (a dialog over the stream pauses it), or never. */
        void whenReady(Runnable action);

        void key(String name, StickyModifiers.Active with);

        void nudge(int dx, int dy);

        /** Lets go of the modifiers on the PC now. */
        void releaseModifiers();

        /** Shows shortly what was sent. */
        void sent(String label);

        /** Slow, exact pointer movement. */
        boolean isPrecise();

        void setPrecise(boolean on);

        void openTextBar();

        void toggleKeyboard();

        void showSettings();

        /** Opened or closed. */
        void onPanelChanged(boolean open);

        /** The pinned shortcuts changed, or the program in front. */
        void onPinsChanged();
    }

    private static final int FILL = 0xE62E2E2E;
    private static final int ONCE = 0xFF1E6FA8;
    private static final int LOCKED = 0xFFFFB300;
    /** Between the steps of a sequence, so the program keeps up. */
    private static final long STEP_MS = 60;

    private final Activity activity;
    private final ControlSettings settings;
    private final RemoteTools tools;
    private final Host host;
    private final StickyModifiers sticky = new StickyModifiers();
    private final ShortcutLibrary library;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Map<StickyModifiers.Modifier, Button> modifierButtons = new EnumMap<>(StickyModifiers.Modifier.class);
    private final float density;
    private LinearLayout column;
    private HorizontalScrollView toolScroll;
    private boolean nudgeShown;
    private String app;
    private String appName;

    ControlPanel(Activity activity, ControlSettings settings, RemoteTools tools, Host host) {
        super(activity);
        this.activity = activity;
        this.settings = settings;
        this.tools = tools;
        this.host = host;
        this.library = settings.loadShortcuts();
        density = getResources().getDisplayMetrics().density;
        setOrientation(VERTICAL);
        setVisibility(GONE);
        setClickable(true); // a touch between the buttons doesn't click on the PC
        sticky.setListener(this::showModifiers);
        rebuild();
    }

    /** Ctrl, Shift, Alt and Win as they are on now. */
    StickyModifiers sticky() {
        return sticky;
    }

    boolean isOpen() {
        return getVisibility() == VISIBLE;
    }

    void toggle() {
        if (isOpen()) {
            close();
        } else {
            setVisibility(VISIBLE);
            host.onPanelChanged(true);
        }
    }

    /** Closes it; every modifier goes off, here and on the PC. */
    void close() {
        letGo();
        if (isOpen()) {
            setVisibility(GONE);
            host.onPanelChanged(false);
        }
    }

    /** Modifiers off, here and on the PC (also: app in the background, connection dropped). */
    void letGo() {
        handler.removeCallbacksAndMessages(null); // the rest of a sequence
        sticky.reset();
        host.releaseModifiers();
    }

    /** The program in front on the PC; null when unknown. */
    void setApp(String process, String name) {
        String now = process == null || process.isEmpty() ? null : process;
        if (now == null ? app == null : now.equals(app)) {
            return;
        }
        app = now;
        appName = name == null || name.isEmpty() ? process : name;
        fill();
        host.onPinsChanged();
    }

    // ---- Look ----

    /** Builds everything again (first time, or the size changed). */
    void rebuild() {
        removeAllViews();
        int gap = (int) (4 * density);
        LinearLayout top = new LinearLayout(activity);
        for (StickyModifiers.Modifier m : StickyModifiers.Modifier.values()) {
            Button button = button(m.label);
            button.setOnClickListener(v -> {
                settings.tick(v);
                sticky.tap(m, SystemClock.uptimeMillis());
                if (!sticky.anyActive()) {
                    host.releaseModifiers(); // unlocked: up on the PC now, not a second later
                }
            });
            LayoutParams p = new LayoutParams(0, LayoutParams.WRAP_CONTENT, 1);
            p.setMargins(0, 0, gap, 0);
            top.addView(button, p);
            modifierButtons.put(m, button);
        }
        Button close = button("✕");
        close.setContentDescription(activity.getString(R.string.pocketpc_close));
        close.setOnClickListener(v -> {
            settings.tick(v);
            close();
        });
        top.addView(close);
        addView(top, new LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT));
        showModifiers();

        toolScroll = new HorizontalScrollView(activity);
        toolScroll.setHorizontalScrollBarEnabled(false);
        toolScroll.setHorizontalFadingEdgeEnabled(true); // more to the side
        toolScroll.setFadingEdgeLength((int) (24 * density));
        LayoutParams toolParams = new LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT);
        toolParams.topMargin = gap;
        addView(toolScroll, toolParams);

        ScrollView scroll = new ScrollView(activity);
        column = new LinearLayout(activity);
        column.setOrientation(VERTICAL);
        scroll.addView(column);
        LayoutParams scrollParams = new LayoutParams(LayoutParams.MATCH_PARENT, 0, 1);
        scrollParams.topMargin = gap;
        addView(scroll, scrollParams);
        fill();
    }

    private void fill() {
        column.removeAllViews();
        // One row that slides sideways, so the shortcuts start right below it.
        LinearLayout toolRow = new LinearLayout(activity);
        tool(toolRow, R.string.pocketpc_tool_keyboard, v -> host.toggleKeyboard());
        tool(toolRow, R.string.pocketpc_tool_text, v -> host.openTextBar());
        tool(toolRow, R.string.pocketpc_tool_to_pc, v -> tools.sendClipboard());
        tool(toolRow, R.string.pocketpc_tool_from_pc, v -> tools.fetchClipboard());
        tool(toolRow, R.string.pocketpc_tool_windows, v -> tools.showWindows());
        tool(toolRow, R.string.pocketpc_tool_launcher, v -> tools.showLauncher());
        tool(toolRow, R.string.pocketpc_precision, v -> {
            host.setPrecise(!host.isPrecise());
            v.setBackground(look(host.isPrecise() ? ONCE : FILL, density));
        }).setBackground(look(host.isPrecise() ? ONCE : FILL, density));
        tool(toolRow, R.string.pocketpc_tool_nudge, v -> {
            nudgeShown = !nudgeShown;
            fill();
        }).setBackground(look(nudgeShown ? ONCE : FILL, density));
        tool(toolRow, R.string.pocketpc_tool_settings, v -> host.showSettings());
        toolScroll.removeAllViews();
        toolScroll.addView(toolRow);
        if (nudgeShown) {
            column.addView(nudgePad());
        }
        ShortcutLibrary.AppSet set = library.setFor(app);
        if (set != null) {
            heading(set.name);
            addGrid(library.shortcuts(set));
        }
        heading(activity.getString(R.string.pocketpc_shortcuts_common));
        addGrid(ShortcutLibrary.COMMON);
        heading(activity.getString(R.string.pocketpc_shortcuts_mine));
        ButtonGrid mine = addGrid(library.mine());
        Button add = button(activity.getString(R.string.pocketpc_shortcut_new));
        add.setOnClickListener(v -> edit(null));
        mine.addView(add);
    }

    private ButtonGrid grid() {
        return new ButtonGrid(activity, (int) (78 * density * settings.scale()), (int) (4 * density));
    }

    private ButtonGrid addGrid(List<Shortcut> shortcuts) {
        ButtonGrid grid = grid();
        for (Shortcut s : shortcuts) {
            grid.addView(shortcutButton(s));
        }
        column.addView(grid);
        return grid;
    }

    private void heading(String text) {
        TextView view = new TextView(activity);
        view.setText(text);
        view.setTextColor(0xFFCCCCCC);
        view.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12);
        view.setPadding((int) (4 * density), (int) (8 * density), 0, (int) (2 * density));
        column.addView(view);
    }

    private Button tool(LinearLayout row, int text, OnClickListener action) {
        Button button = button(activity.getString(text));
        button.setOnClickListener(v -> {
            settings.tick(v);
            action.onClick(v);
        });
        LayoutParams p = new LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT);
        p.setMargins(0, 0, (int) (4 * density), 0);
        row.addView(button, p);
        return button;
    }

    /** The pinned shortcuts for the program in front, into the screen's toolbar row. */
    void fillPins(LinearLayout row) {
        row.removeAllViews();
        for (Shortcut s : library.toolbar(app)) {
            LayoutParams p = new LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT);
            p.setMargins(0, 0, (int) (4 * density), 0);
            row.addView(shortcutButton(s), p);
        }
    }

    private Button shortcutButton(Shortcut shortcut) {
        Button button = button(shortcut.name);
        button.setContentDescription(shortcut.name + ", " + shortcut.keys());
        button.setOnClickListener(v -> {
            settings.tick(v);
            send(shortcut);
        });
        button.setOnLongClickListener(v -> {
            showMenu(v, shortcut);
            return true;
        });
        return button;
    }

    /** One of the panel's buttons. */
    Button button(String text) {
        Button button = new Button(activity);
        button.setText(text);
        button.setAllCaps(false);
        button.setTextColor(Color.WHITE);
        button.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13 * settings.scale());
        button.setMaxLines(2);
        button.setMinWidth(0);
        button.setMinimumWidth((int) (44 * density * settings.scale()));
        button.setMinHeight(0);
        button.setMinimumHeight((int) (44 * density * settings.scale()));
        int side = (int) (8 * density);
        button.setPadding(side, side / 2, side, side / 2);
        button.setBackground(look(FILL, density));
        button.setStateListAnimator(null);
        button.setFocusable(false); // the keyboard stays with the PC
        return button;
    }

    static RippleDrawable look(int fill, float density) {
        GradientDrawable shape = new GradientDrawable();
        shape.setColor(fill);
        shape.setCornerRadius(10 * density);
        shape.setStroke((int) Math.max(1, density), 0x55FFFFFF);
        return new RippleDrawable(ColorStateList.valueOf(0x66FFFFFF), shape, null);
    }

    /** Off: grey. For the next key: blue with a dot. Locked: amber with a lock. */
    private void showModifiers() {
        for (Map.Entry<StickyModifiers.Modifier, Button> entry : modifierButtons.entrySet()) {
            StickyModifiers.State state = sticky.state(entry.getKey());
            Button button = entry.getValue();
            String label = entry.getKey().label;
            boolean locked = state == StickyModifiers.State.LOCKED;
            boolean once = state == StickyModifiers.State.ONCE;
            button.setText(locked ? label + " 🔒" : once ? label + " •" : label);
            button.setTextColor(locked ? Color.BLACK : Color.WHITE);
            button.setBackground(look(locked ? LOCKED : once ? ONCE : FILL, density));
            button.setContentDescription(label + ", " + activity.getString(locked ? R.string.pocketpc_modifier_locked
                    : once ? R.string.pocketpc_modifier_once : R.string.pocketpc_modifier_off));
        }
    }

    // ---- Sending ----

    /** Sends a shortcut (asking first when it wants that). An active modifier is added to its first step. */
    void send(Shortcut shortcut) {
        if (!shortcut.confirm) {
            sendNow(shortcut);
            return;
        }
        new AlertDialog.Builder(activity)
                .setTitle(activity.getString(R.string.pocketpc_shortcut_confirm, shortcut.keys()))
                .setMessage("close-window".equals(shortcut.id) ? activity.getString(R.string.pocketpc_shortcut_confirm_close) : shortcut.name)
                .setPositiveButton(R.string.pocketpc_text_send, (d, which) -> host.whenReady(() -> sendNow(shortcut)))
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private void sendNow(Shortcut shortcut) {
        if (!host.canSend()) {
            return;
        }
        StickyModifiers.Active with = sticky.take();
        for (int i = 0; i < shortcut.steps.size(); i++) {
            String step = shortcut.steps.get(i);
            if (i == 0) {
                host.key(step, with);
            } else {
                handler.postDelayed(() -> {
                    if (host.canSend()) {
                        host.key(step, StickyModifiers.Active.NONE);
                    }
                }, i * STEP_MS);
            }
        }
        host.sent(shortcut.keys(with));
    }

    // ---- Nudge ----

    /** Arrows that move the pointer one pixel at a time (hold: steadily). */
    private View nudgePad() {
        LinearLayout pad = new LinearLayout(activity);
        pad.setOrientation(VERTICAL);
        pad.setGravity(Gravity.CENTER_HORIZONTAL);
        pad.setPadding(0, (int) (6 * density), 0, 0);
        LinearLayout middle = new LinearLayout(activity);
        middle.addView(nudge("◀", R.string.pocketpc_nudge_left, -1, 0));
        View space = new View(activity);
        int cell = (int) (56 * density * settings.scale());
        middle.addView(space, new LayoutParams(cell, cell));
        middle.addView(nudge("▶", R.string.pocketpc_nudge_right, 1, 0));
        pad.addView(nudge("▲", R.string.pocketpc_nudge_up, 0, -1));
        pad.addView(middle, new LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT));
        pad.addView(nudge("▼", R.string.pocketpc_nudge_down, 0, 1));
        return pad;
    }

    private Button nudge(String arrow, int description, int dx, int dy) {
        Button button = button(arrow);
        int cell = (int) (56 * density * settings.scale());
        button.setLayoutParams(new LayoutParams(cell, cell));
        button.setContentDescription(activity.getString(description));
        RepeatTouch.nudge(button, () -> host.nudge(dx, dy), settings);
        return button;
    }

    // ---- Pin, edit, delete ----

    private void showMenu(View anchor, Shortcut shortcut) {
        PopupMenu menu = new PopupMenu(activity, anchor);
        boolean pinned = library.isPinned(shortcut.id);
        menu.getMenu().add(0, 1, 0, pinned ? R.string.pocketpc_shortcut_unpin : R.string.pocketpc_shortcut_pin);
        if (library.isOwn(shortcut.id)) {
            menu.getMenu().add(0, 2, 1, R.string.pocketpc_shortcut_edit);
            menu.getMenu().add(0, 3, 2, R.string.pocketpc_shortcut_delete);
        }
        menu.setOnMenuItemClickListener(item -> {
            switch (item.getItemId()) {
                case 1:
                    library.setPinned(shortcut.id, !pinned);
                    changed();
                    return true;
                case 2:
                    edit(shortcut);
                    return true;
                case 3:
                    library.remove(shortcut.id);
                    changed();
                    return true;
                default:
                    return false;
            }
        });
        menu.show();
    }

    private void changed() {
        settings.saveShortcuts(library);
        fill();
        host.onPinsChanged();
    }

    /** A new shortcut ({@code old} null) or changes to one: a name, and one or more keys with modifiers. */
    private void edit(Shortcut old) {
        LinearLayout box = new LinearLayout(activity);
        box.setOrientation(VERTICAL);
        int pad = (int) (20 * density);
        box.setPadding(pad, pad / 2, pad, 0);
        EditText name = new EditText(activity);
        name.setHint(R.string.pocketpc_shortcut_name);
        name.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        name.setSingleLine();
        box.addView(name);

        LinearLayout modifiers = new LinearLayout(activity);
        Map<StickyModifiers.Modifier, CheckBox> checks = new EnumMap<>(StickyModifiers.Modifier.class);
        for (StickyModifiers.Modifier m : StickyModifiers.Modifier.values()) {
            CheckBox check = new CheckBox(activity);
            check.setText(m.label);
            checks.put(m, check);
            modifiers.addView(check, new LayoutParams(0, LayoutParams.WRAP_CONTENT, 1));
        }
        box.addView(modifiers);
        List<String> keys = PcKeys.names();
        List<String> labels = new ArrayList<>();
        for (String key : keys) {
            labels.add(PcKeys.label(key));
        }
        Spinner key = new Spinner(activity);
        ArrayAdapter<String> adapter = new ArrayAdapter<>(activity, android.R.layout.simple_spinner_item, labels);
        adapter.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        key.setAdapter(adapter);
        box.addView(key);

        List<String> steps = new ArrayList<>();
        TextView sequence = new TextView(activity);
        Runnable show = () -> sequence.setText(steps.isEmpty() ? activity.getString(R.string.pocketpc_shortcut_sequence_none)
                : activity.getString(R.string.pocketpc_shortcut_sequence, new Shortcut("", "", steps, false).keys()));
        LinearLayout row = new LinearLayout(activity);
        Button addStep = new Button(activity, null, android.R.attr.buttonStyleSmall);
        addStep.setText(R.string.pocketpc_shortcut_add_step);
        Button undoStep = new Button(activity, null, android.R.attr.buttonStyleSmall);
        undoStep.setText(R.string.pocketpc_shortcut_remove_step);
        row.addView(addStep);
        row.addView(undoStep);
        box.addView(row);
        box.addView(sequence);
        addStep.setOnClickListener(v -> {
            if (steps.size() < Shortcut.MAX_STEPS) {
                steps.add(composed(checks, keys.get(key.getSelectedItemPosition())));
                show.run();
            }
        });
        undoStep.setOnClickListener(v -> {
            if (!steps.isEmpty()) {
                steps.remove(steps.size() - 1);
                show.run();
            }
        });

        CheckBox onlyHere = new CheckBox(activity);
        if (old == null && app != null) {
            ShortcutLibrary.AppSet set = library.setFor(app);
            onlyHere.setText(activity.getString(R.string.pocketpc_shortcut_only_app, set != null ? set.name : appName));
            box.addView(onlyHere);
        }
        CheckBox pin = new CheckBox(activity);
        pin.setText(R.string.pocketpc_shortcut_pin);
        pin.setChecked(old == null || library.isPinned(old.id));
        box.addView(pin);
        CheckBox confirm = new CheckBox(activity);
        confirm.setText(R.string.pocketpc_shortcut_ask);
        box.addView(confirm);
        if (old != null) {
            name.setText(old.name);
            confirm.setChecked(old.confirm);
            if (old.steps.size() == 1) {
                PcKeys.Combo combo = PcKeys.parse(old.steps.get(0));
                for (StickyModifiers.Modifier m : combo.modifiers) {
                    checks.get(m).setChecked(true);
                }
                String plain = combo.name.substring(combo.name.lastIndexOf('+') + 1);
                key.setSelection(Math.max(0, keys.indexOf(plain)));
            } else {
                steps.addAll(old.steps);
            }
        }
        show.run();
        ScrollView scroll = new ScrollView(activity);
        scroll.addView(box);
        AlertDialog dialog = new AlertDialog.Builder(activity)
                .setTitle(old == null ? R.string.pocketpc_shortcut_new_title : R.string.pocketpc_shortcut_edit)
                .setView(scroll)
                .setPositiveButton(R.string.pocketpc_save, null)
                .setNegativeButton(android.R.string.cancel, null)
                .create();
        dialog.show();
        // Not the builder's listener: a mistake is explained and the window stays open.
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(v -> {
            List<String> all = new ArrayList<>(steps);
            if (all.isEmpty()) {
                all.add(composed(checks, keys.get(key.getSelectedItemPosition())));
            }
            String title = name.getText().toString().trim();
            if (title.isEmpty()) {
                title = new Shortcut("", "", all, false).keys(); // no name: what it sends
                title = title.length() > Shortcut.MAX_NAME ? title.substring(0, Shortcut.MAX_NAME) : title;
            }
            String problem = Shortcut.problem(title, all);
            if (problem != null) {
                Toast.makeText(activity, "ctrl_alt_del".equals(problem) ? R.string.pocketpc_touchpad_ctrl_alt_del
                        : R.string.pocketpc_shortcut_invalid, Toast.LENGTH_LONG).show();
                return;
            }
            String id;
            if (old != null) {
                library.change(old.id, title, all, confirm.isChecked());
                id = old.id;
            } else {
                Shortcut added = library.add(title, all, confirm.isChecked(), onlyHere.isChecked() ? app : null, appName);
                if (added == null) {
                    Toast.makeText(activity, R.string.pocketpc_shortcut_too_many, Toast.LENGTH_LONG).show();
                    return;
                }
                id = added.id;
            }
            library.setPinned(id, pin.isChecked());
            changed();
            dialog.dismiss();
        });
    }

    private static String composed(Map<StickyModifiers.Modifier, CheckBox> checks, String key) {
        StringBuilder combo = new StringBuilder();
        for (Map.Entry<StickyModifiers.Modifier, CheckBox> entry : checks.entrySet()) {
            if (entry.getValue().isChecked()) {
                combo.append(entry.getKey().wire).append('+');
            }
        }
        return combo.append(key).toString();
    }
}
