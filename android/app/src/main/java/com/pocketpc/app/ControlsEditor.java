package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.text.InputFilter;
import android.text.InputType;
import android.util.TypedValue;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.RadioButton;
import android.widget.RadioGroup;
import android.widget.ScrollView;
import android.widget.SeekBar;
import android.widget.TextView;
import android.widget.Toast;

import com.limelight.R;
import com.pocketpc.core.GameKeys;
import com.pocketpc.core.GameLayout;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.function.Consumer;

/**
 * The game controls editor's dialogs: what a control does (keys, behaviour, sizes...), the key picker, adding a
 * control, names and opacity. Main thread only.
 */
final class ControlsEditor {

    private ControlsEditor() {
    }

    /** What happens after the control dialog. */
    interface ControlCallback {
        /** The control was changed (its fields hold the new values). */
        void changed(GameLayout.Control control);

        void delete(GameLayout.Control control);

        void duplicate(GameLayout.Control control);
    }

    // ---- One control ----

    /** Everything about one control, in one scrolling dialog. Nothing changes until OK. */
    static void editControl(Activity activity, GameLayout layout, GameLayout.Control control, ControlCallback callback) {
        final GameLayout.Control draft = control.copy();
        float density = activity.getResources().getDisplayMetrics().density;
        LinearLayout form = new LinearLayout(activity);
        form.setOrientation(LinearLayout.VERTICAL);
        int pad = (int) (20 * density);
        form.setPadding(pad, (int) (8 * density), pad, (int) (8 * density));

        // Label
        heading(form, R.string.pocketpc_controls_label);
        final EditText label = new EditText(activity);
        label.setSingleLine(true);
        label.setText(draft.label);
        label.setHint(draft.type == GameLayout.Type.BUTTON ? R.string.pocketpc_controls_label_hint_button
                : R.string.pocketpc_controls_label_hint);
        label.setFilters(new InputFilter[]{new InputFilter.LengthFilter(GameLayout.MAX_LABEL)});
        form.addView(label);

        switch (draft.type) {
            case BUTTON:
                buttonFields(activity, form, draft);
                break;
            case JOYSTICK:
                joystickFields(activity, form, draft);
                break;
            case LOOK:
                lookFields(activity, form, draft);
                break;
        }

        // Size
        if (draft.type == GameLayout.Type.LOOK) {
            slider(form, R.string.pocketpc_controls_width, 12, 100, Math.round(draft.width * 100),
                    v -> activity.getString(R.string.pocketpc_controls_percent_of_screen, v), v -> draft.width = v / 100f);
            slider(form, R.string.pocketpc_controls_height, 12, 100, Math.round(draft.height * 100),
                    v -> activity.getString(R.string.pocketpc_controls_percent_of_screen, v), v -> draft.height = v / 100f);
        } else {
            slider(form, R.string.pocketpc_controls_size, Math.round(GameLayout.MIN_SIZE * 100), Math.round(GameLayout.MAX_SIZE * 100),
                    Math.round(draft.size * 100), v -> activity.getString(R.string.pocketpc_controls_percent_of_height, v),
                    v -> draft.size = v / 100f);
        }

        // Opacity
        heading(form, R.string.pocketpc_controls_opacity);
        final CheckBox sameOpacity = new CheckBox(activity);
        sameOpacity.setText(R.string.pocketpc_controls_opacity_layout);
        sameOpacity.setChecked(draft.opacity < 0);
        form.addView(sameOpacity);
        final int[] ownOpacity = {Math.round((draft.opacity < 0 ? layout.opacity : draft.opacity) * 100)};
        final View opacityRow = slider(form, 0, Math.round(GameLayout.MIN_OPACITY * 100), 100, ownOpacity[0],
                v -> activity.getString(R.string.pocketpc_controls_percent, v), v -> ownOpacity[0] = v);
        opacityRow.setVisibility(sameOpacity.isChecked() ? View.GONE : View.VISIBLE);
        sameOpacity.setOnCheckedChangeListener((b, checked) -> opacityRow.setVisibility(checked ? View.GONE : View.VISIBLE));

        // Copy this control
        Button copy = new Button(activity);
        copy.setText(R.string.pocketpc_controls_duplicate_control);
        copy.setAllCaps(false);
        form.addView(copy);

        ScrollView scroll = new ScrollView(activity);
        scroll.addView(form);
        final AlertDialog dialog = new AlertDialog.Builder(activity)
                .setTitle(typeName(activity, draft.type))
                .setView(scroll)
                .setPositiveButton(android.R.string.ok, null)
                .setNegativeButton(android.R.string.cancel, null)
                .setNeutralButton(R.string.pocketpc_controls_delete_control, (d, w) -> callback.delete(control))
                .create();
        copy.setOnClickListener(v -> {
            dialog.dismiss();
            callback.duplicate(control);
        });
        dialog.setOnShowListener(d -> dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(v -> {
            if (draft.type == GameLayout.Type.BUTTON && draft.keys.isEmpty() && !draft.phoneKeyboard) {
                Toast.makeText(activity, R.string.pocketpc_controls_needs_key, Toast.LENGTH_SHORT).show();
                return;
            }
            draft.label = label.getText().toString().trim();
            draft.opacity = sameOpacity.isChecked() ? -1f : ownOpacity[0] / 100f;
            if (draft.type == GameLayout.Type.JOYSTICK && draft.sprintAt < draft.deadZone + 0.1f) {
                draft.sprintAt = Math.min(1f, draft.deadZone + 0.1f);
            }
            copyInto(draft, control);
            dialog.dismiss();
            callback.changed(control);
        }));
        dialog.show();
    }

    private static void buttonFields(Activity activity, LinearLayout form, GameLayout.Control draft) {
        heading(form, R.string.pocketpc_controls_keys);
        final Button keys = new Button(activity);
        keys.setAllCaps(false);
        keys.setText(keysText(activity, draft.keys));
        keys.setOnClickListener(v -> pickKeys(activity, draft.keys, GameLayout.MAX_KEYS_PER_BUTTON, true, picked -> {
            draft.keys.clear();
            draft.keys.addAll(picked);
            keys.setText(keysText(activity, draft.keys));
        }));
        form.addView(keys);

        heading(form, R.string.pocketpc_controls_behavior);
        RadioGroup behaviors = new RadioGroup(activity);
        final int[] ids = {R.string.pocketpc_controls_behavior_tap, R.string.pocketpc_controls_behavior_hold,
                R.string.pocketpc_controls_behavior_toggle, R.string.pocketpc_controls_behavior_repeat};
        final GameLayout.Behavior[] values = {GameLayout.Behavior.TAP, GameLayout.Behavior.HOLD,
                GameLayout.Behavior.TOGGLE, GameLayout.Behavior.REPEAT};
        for (int i = 0; i < ids.length; i++) {
            RadioButton option = new RadioButton(activity);
            option.setId(View.generateViewId());
            option.setText(ids[i]);
            option.setTag(values[i]);
            behaviors.addView(option);
            if (values[i] == draft.behavior) {
                option.setChecked(true);
            }
        }
        form.addView(behaviors);
        final View repeatRow = slider(form, R.string.pocketpc_controls_repeat_rate, GameLayout.MIN_REPEAT, GameLayout.MAX_REPEAT,
                draft.repeatPerSecond, v -> activity.getString(R.string.pocketpc_controls_per_second, v), v -> draft.repeatPerSecond = v);
        repeatRow.setVisibility(draft.behavior == GameLayout.Behavior.REPEAT ? View.VISIBLE : View.GONE);
        behaviors.setOnCheckedChangeListener((group, checkedId) -> {
            View checked = group.findViewById(checkedId);
            if (checked != null) {
                draft.behavior = (GameLayout.Behavior) checked.getTag();
                repeatRow.setVisibility(draft.behavior == GameLayout.Behavior.REPEAT ? View.VISIBLE : View.GONE);
            }
        });

        final CheckBox keyboard = new CheckBox(activity);
        keyboard.setText(R.string.pocketpc_controls_phone_keyboard);
        keyboard.setChecked(draft.phoneKeyboard);
        keyboard.setOnCheckedChangeListener((b, checked) -> draft.phoneKeyboard = checked);
        form.addView(keyboard);
    }

    private static void joystickFields(Activity activity, LinearLayout form, GameLayout.Control draft) {
        heading(form, R.string.pocketpc_controls_directions);
        RadioGroup directions = new RadioGroup(activity);
        RadioButton wasd = new RadioButton(activity);
        wasd.setId(View.generateViewId());
        wasd.setText(R.string.pocketpc_controls_directions_wasd);
        RadioButton arrows = new RadioButton(activity);
        arrows.setId(View.generateViewId());
        arrows.setText(R.string.pocketpc_controls_directions_arrows);
        directions.addView(wasd);
        directions.addView(arrows);
        (draft.directions == GameLayout.Directions.ARROWS ? arrows : wasd).setChecked(true);
        final int arrowsId = arrows.getId();
        directions.setOnCheckedChangeListener((g, id) ->
                draft.directions = id == arrowsId ? GameLayout.Directions.ARROWS : GameLayout.Directions.WASD);
        form.addView(directions);

        slider(form, R.string.pocketpc_controls_dead_zone, 5, 70, Math.round(draft.deadZone * 100),
                v -> activity.getString(R.string.pocketpc_controls_percent, v), v -> draft.deadZone = v / 100f);

        final CheckBox sprint = new CheckBox(activity);
        sprint.setText(R.string.pocketpc_controls_sprint);
        sprint.setChecked(draft.sprint);
        form.addView(sprint);
        final LinearLayout sprintBox = new LinearLayout(activity);
        sprintBox.setOrientation(LinearLayout.VERTICAL);
        final Button sprintKey = new Button(activity);
        sprintKey.setAllCaps(false);
        sprintKey.setText(activity.getString(R.string.pocketpc_controls_sprint_key, draft.sprintKey.label));
        sprintKey.setOnClickListener(v -> pickOneKey(activity, R.string.pocketpc_controls_sprint_key_title, false, key -> {
            draft.sprintKey = key;
            sprintKey.setText(activity.getString(R.string.pocketpc_controls_sprint_key, key.label));
        }));
        sprintBox.addView(sprintKey);
        slider(sprintBox, R.string.pocketpc_controls_sprint_at, 15, 100, Math.round(draft.sprintAt * 100),
                v -> activity.getString(R.string.pocketpc_controls_percent, v), v -> draft.sprintAt = v / 100f);
        sprintBox.setVisibility(draft.sprint ? View.VISIBLE : View.GONE);
        sprint.setOnCheckedChangeListener((b, checked) -> {
            draft.sprint = checked;
            sprintBox.setVisibility(checked ? View.VISIBLE : View.GONE);
        });
        form.addView(sprintBox);
    }

    private static void lookFields(Activity activity, LinearLayout form, GameLayout.Control draft) {
        slider(form, R.string.pocketpc_controls_sensitivity, Math.round(GameLayout.MIN_SENSITIVITY * 10),
                Math.round(GameLayout.MAX_SENSITIVITY * 10), Math.round(draft.sensitivity * 10),
                v -> String.format(Locale.getDefault(), "×%.1f", v / 10f), v -> draft.sensitivity = v / 10f);

        final CheckBox invert = new CheckBox(activity);
        invert.setText(R.string.pocketpc_controls_invert_y);
        invert.setChecked(draft.invertY);
        invert.setOnCheckedChangeListener((b, checked) -> draft.invertY = checked);
        form.addView(invert);

        heading(form, R.string.pocketpc_controls_drag_button);
        RadioGroup drag = new RadioGroup(activity);
        final String[] names = {null, "MouseRight", "MouseLeft", "MouseMiddle"};
        final int[] labels = {R.string.pocketpc_controls_drag_none, R.string.pocketpc_controls_drag_right,
                R.string.pocketpc_controls_drag_left, R.string.pocketpc_controls_drag_middle};
        for (int i = 0; i < names.length; i++) {
            RadioButton option = new RadioButton(activity);
            option.setId(View.generateViewId());
            option.setText(labels[i]);
            option.setTag(names[i]);
            drag.addView(option);
            String current = draft.dragButton == null ? null : draft.dragButton.name;
            if (names[i] == null ? current == null : names[i].equals(current)) {
                option.setChecked(true);
            }
        }
        drag.setOnCheckedChangeListener((group, checkedId) -> {
            View checked = group.findViewById(checkedId);
            if (checked != null) {
                Object tag = checked.getTag();
                draft.dragButton = tag == null ? null : GameKeys.byName((String) tag);
            }
        });
        form.addView(drag);

        final CheckBox tap = new CheckBox(activity);
        tap.setText(R.string.pocketpc_controls_tap_click);
        tap.setChecked(draft.tapClick);
        tap.setOnCheckedChangeListener((b, checked) -> draft.tapClick = checked);
        form.addView(tap);
    }

    private static void copyInto(GameLayout.Control from, GameLayout.Control to) {
        to.label = from.label;
        to.size = from.size;
        to.width = from.width;
        to.height = from.height;
        to.opacity = from.opacity;
        to.keys.clear();
        to.keys.addAll(from.keys);
        to.behavior = from.behavior;
        to.repeatPerSecond = from.repeatPerSecond;
        to.phoneKeyboard = from.phoneKeyboard;
        to.directions = from.directions;
        to.deadZone = from.deadZone;
        to.sprint = from.sprint;
        to.sprintKey = from.sprintKey;
        to.sprintAt = from.sprintAt;
        to.sensitivity = from.sensitivity;
        to.invertY = from.invertY;
        to.dragButton = from.dragButton;
        to.tapClick = from.tapClick;
    }

    static String typeName(Activity activity, GameLayout.Type type) {
        switch (type) {
            case JOYSTICK:
                return activity.getString(R.string.pocketpc_controls_type_joystick);
            case LOOK:
                return activity.getString(R.string.pocketpc_controls_type_look);
            default:
                return activity.getString(R.string.pocketpc_controls_type_button);
        }
    }

    private static String keysText(Activity activity, List<GameKeys.Key> keys) {
        return keys.isEmpty() ? activity.getString(R.string.pocketpc_controls_keys_none)
                : activity.getString(R.string.pocketpc_controls_keys_change, GameKeys.describe(keys));
    }

    // ---- Keys ----

    private static final GameKeys.Group[] GROUPS = {GameKeys.Group.COMMON, GameKeys.Group.MOUSE, GameKeys.Group.LETTERS,
            GameKeys.Group.NUMBERS, GameKeys.Group.MODIFIERS, GameKeys.Group.ARROWS, GameKeys.Group.FUNCTION,
            GameKeys.Group.OTHER};

    private static String groupName(Activity activity, GameKeys.Group group) {
        switch (group) {
            case MOUSE:
                return activity.getString(R.string.pocketpc_controls_group_mouse);
            case LETTERS:
                return activity.getString(R.string.pocketpc_controls_group_letters);
            case NUMBERS:
                return activity.getString(R.string.pocketpc_controls_group_numbers);
            case MODIFIERS:
                return activity.getString(R.string.pocketpc_controls_group_modifiers);
            case ARROWS:
                return activity.getString(R.string.pocketpc_controls_group_arrows);
            case FUNCTION:
                return activity.getString(R.string.pocketpc_controls_group_function);
            case OTHER:
                return activity.getString(R.string.pocketpc_controls_group_other);
            default:
                return activity.getString(R.string.pocketpc_controls_group_common);
        }
    }

    /**
     * Picks one key or a combo (up to {@code max}): first a group (common keys, mouse, letters...), then the keys in it.
     * The combo is pressed in the order picked, Shift, Ctrl, Alt and Win always first.
     */
    static void pickKeys(Activity activity, List<GameKeys.Key> current, int max, boolean allowMouse, Consumer<List<GameKeys.Key>> done) {
        final List<GameKeys.Key> picked = new ArrayList<>(current);
        showKeyGroups(activity, picked, max, allowMouse, done);
    }

    private static void showKeyGroups(Activity activity, List<GameKeys.Key> picked, int max, boolean allowMouse,
                                      Consumer<List<GameKeys.Key>> done) {
        final List<GameKeys.Group> groups = new ArrayList<>();
        final List<String> names = new ArrayList<>();
        for (GameKeys.Group group : GROUPS) {
            if (group == GameKeys.Group.MOUSE && !allowMouse) {
                continue;
            }
            groups.add(group);
            names.add(groupName(activity, group));
        }
        String title = picked.isEmpty() ? activity.getString(R.string.pocketpc_controls_pick_keys, max)
                : activity.getString(R.string.pocketpc_controls_picked_keys, GameKeys.describe(picked));
        new AlertDialog.Builder(activity)
                .setTitle(title)
                .setItems(names.toArray(new String[0]), (d, which) ->
                        showKeysOfGroup(activity, groups.get(which), picked, max, allowMouse, done))
                .setPositiveButton(android.R.string.ok, (d, w) -> done.accept(picked))
                .setNeutralButton(R.string.pocketpc_controls_keys_clear, (d, w) -> {
                    picked.clear();
                    showKeyGroups(activity, picked, max, allowMouse, done);
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private static void showKeysOfGroup(Activity activity, GameKeys.Group group, List<GameKeys.Key> picked, int max,
                                        boolean allowMouse, Consumer<List<GameKeys.Key>> done) {
        final List<GameKeys.Key> keys = GameKeys.group(group);
        final String[] labels = new String[keys.size()];
        final boolean[] checked = new boolean[keys.size()];
        for (int i = 0; i < keys.size(); i++) {
            labels[i] = keys.get(i).label;
            checked[i] = picked.contains(keys.get(i));
        }
        new AlertDialog.Builder(activity)
                .setTitle(groupName(activity, group))
                .setMultiChoiceItems(labels, checked, (dialog, which, isChecked) -> {
                    GameKeys.Key key = keys.get(which);
                    if (isChecked) {
                        if (picked.size() >= max) {
                            ((AlertDialog) dialog).getListView().setItemChecked(which, false);
                            checked[which] = false;
                            Toast.makeText(activity, activity.getString(R.string.pocketpc_controls_too_many_keys, max),
                                    Toast.LENGTH_SHORT).show();
                            return;
                        }
                        if (!picked.contains(key)) {
                            picked.add(key);
                        }
                    } else {
                        picked.remove(key);
                    }
                })
                .setPositiveButton(android.R.string.ok, (d, w) -> showKeyGroups(activity, picked, max, allowMouse, done))
                .setOnCancelListener(d -> showKeyGroups(activity, picked, max, allowMouse, done))
                .show();
    }

    /** One keyboard key or mouse button (no wheel): the sprint key. */
    static void pickOneKey(Activity activity, int title, boolean wheelToo, Consumer<GameKeys.Key> done) {
        final List<GameKeys.Key> keys = new ArrayList<>();
        final List<String> labels = new ArrayList<>();
        for (GameKeys.Group group : GROUPS) {
            for (GameKeys.Key key : GameKeys.group(group)) {
                if (key.kind == GameKeys.Kind.WHEEL && !wheelToo) {
                    continue;
                }
                keys.add(key);
                labels.add(key.label);
            }
        }
        new AlertDialog.Builder(activity)
                .setTitle(title)
                .setItems(labels.toArray(new String[0]), (d, which) -> done.accept(keys.get(which)))
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    // ---- Adding a control ----

    /** Button, joystick or mouse-look area; the new control appears in the middle and its dialog opens. */
    static void addControl(Activity activity, Consumer<GameLayout.Control> done) {
        final String[] items = {
                activity.getString(R.string.pocketpc_controls_add_button),
                activity.getString(R.string.pocketpc_controls_add_joystick),
                activity.getString(R.string.pocketpc_controls_add_look),
        };
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_controls_add_title)
                .setItems(items, (d, which) -> {
                    GameLayout.Control c = new GameLayout.Control();
                    switch (which) {
                        case 1:
                            c.type = GameLayout.Type.JOYSTICK;
                            c.x = 0.2f;
                            c.y = 0.65f;
                            c.size = 0.4f;
                            c.deadZone = 0.2f;
                            c.label = "WASD";
                            break;
                        case 2:
                            c.type = GameLayout.Type.LOOK;
                            c.x = 0.68f;
                            c.y = 0.55f;
                            c.width = 0.45f;
                            c.height = 0.55f;
                            break;
                        default:
                            c.type = GameLayout.Type.BUTTON;
                            c.x = 0.5f;
                            c.y = 0.5f;
                            c.size = 0.17f;
                            c.keys.add(GameKeys.byName("Space"));
                            c.behavior = GameLayout.Behavior.HOLD;
                            break;
                    }
                    done.accept(c);
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    // ---- Small dialogs ----

    /** A name (new layout, rename). */
    static void askName(Activity activity, int title, String initial, Consumer<String> done) {
        final EditText input = new EditText(activity);
        input.setSingleLine(true);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES);
        input.setFilters(new InputFilter[]{new InputFilter.LengthFilter(40)});
        if (initial != null) {
            input.setText(initial);
            input.setSelection(initial.length());
        }
        float density = activity.getResources().getDisplayMetrics().density;
        LinearLayout box = new LinearLayout(activity);
        int pad = (int) (20 * density);
        box.setPadding(pad, (int) (8 * density), pad, 0);
        box.addView(input, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        new AlertDialog.Builder(activity)
                .setTitle(title)
                .setView(box)
                .setPositiveButton(android.R.string.ok, (d, w) -> {
                    String name = input.getText().toString().trim();
                    if (!name.isEmpty()) {
                        done.accept(name);
                    }
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    /** How see-through the controls are; {@code live} follows the slider, {@code done} keeps it, cancel puts it back. */
    static void askOpacity(Activity activity, float current, Consumer<Float> live, Consumer<Float> done) {
        float density = activity.getResources().getDisplayMetrics().density;
        LinearLayout box = new LinearLayout(activity);
        box.setOrientation(LinearLayout.VERTICAL);
        int pad = (int) (20 * density);
        box.setPadding(pad, (int) (8 * density), pad, 0);
        final int[] value = {Math.round(current * 100)};
        slider(box, 0, Math.round(GameLayout.MIN_OPACITY * 100), 100, value[0],
                v -> activity.getString(R.string.pocketpc_controls_percent, v), v -> {
                    value[0] = v;
                    live.accept(v / 100f);
                });
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_controls_opacity_title)
                .setView(box)
                .setPositiveButton(android.R.string.ok, (d, w) -> done.accept(value[0] / 100f))
                .setNegativeButton(android.R.string.cancel, (d, w) -> live.accept(current))
                .setOnCancelListener(d -> live.accept(current))
                .show();
    }

    // ---- Form helpers ----

    private static void heading(LinearLayout form, int text) {
        TextView view = new TextView(form.getContext());
        view.setText(text);
        view.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        view.setAlpha(0.75f);
        float density = form.getContext().getResources().getDisplayMetrics().density;
        view.setPadding(0, (int) (12 * density), 0, (int) (2 * density));
        form.addView(view);
    }

    interface IntFormat {
        String format(int value);
    }

    interface IntSink {
        void set(int value);
    }

    /** A titled slider from min to max showing its value; returns the row (to hide it). */
    private static View slider(LinearLayout form, int title, int min, int max, int value, IntFormat format, IntSink sink) {
        LinearLayout row = new LinearLayout(form.getContext());
        row.setOrientation(LinearLayout.VERTICAL);
        final TextView label = new TextView(form.getContext());
        label.setTextSize(TypedValue.COMPLEX_UNIT_SP, 13);
        float density = form.getContext().getResources().getDisplayMetrics().density;
        label.setPadding(0, (int) (10 * density), 0, 0);
        final String prefix = title != 0 ? form.getContext().getString(title) + ": " : "";
        int start = Math.max(min, Math.min(max, value));
        label.setText(prefix + format.format(start));
        SeekBar bar = new SeekBar(form.getContext());
        bar.setMax(max - min);
        bar.setProgress(start - min);
        bar.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override
            public void onProgressChanged(SeekBar seekBar, int progress, boolean fromUser) {
                int v = progress + min;
                label.setText(prefix + format.format(v));
                if (fromUser) {
                    sink.set(v);
                }
            }

            @Override
            public void onStartTrackingTouch(SeekBar seekBar) {
            }

            @Override
            public void onStopTrackingTouch(SeekBar seekBar) {
            }
        });
        row.addView(label);
        row.addView(bar);
        form.addView(row);
        return row;
    }
}
