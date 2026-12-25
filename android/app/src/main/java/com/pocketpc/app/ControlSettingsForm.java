package com.pocketpc.app;

import android.content.Context;
import android.graphics.Typeface;
import android.widget.ArrayAdapter;
import android.widget.CheckBox;
import android.widget.LinearLayout;
import android.widget.SeekBar;
import android.widget.Spinner;
import android.widget.TextView;

import com.limelight.R;

/** The part of the settings window the touchpad and the stream share ({@link ControlSettings}). */
final class ControlSettingsForm {
    private final Context context;
    private final ControlSettings settings;
    private final boolean stream;
    private final LinearLayout box;

    private SeekBar speed;
    private CheckBox steps;
    private CheckBox reverse;
    private CheckBox momentum;
    private CheckBox twoFingers;
    private CheckBox strip;
    private CheckBox buttons;
    private CheckBox pinch;
    private Spinner size;
    private CheckBox leftHanded;
    private CheckBox otherSide;
    private SeekBar opacity;
    private CheckBox pins;
    private CheckBox haptic;
    private CheckBox showSent;
    private SeekBar pointer;

    ControlSettingsForm(Context context, ControlSettings settings, boolean stream, LinearLayout box) {
        this.context = context;
        this.settings = settings;
        this.stream = stream;
        this.box = box;
        build();
    }

    private void build() {
        heading(R.string.pocketpc_controls_scrolling);
        speed = seek(15, (int) Math.round(settings.scroll.speed * 4) - 1, // 0.25 to 4 in quarters
                p -> context.getString(R.string.pocketpc_scroll_speed, (p + 1) / 4.0));
        steps = check(R.string.pocketpc_scroll_steps, settings.scroll.stepByStep);
        reverse = check(R.string.pocketpc_touchpad_reverse_scroll, settings.scroll.reverse);
        momentum = check(R.string.pocketpc_scroll_momentum, settings.scroll.momentum);
        twoFingers = stream ? null : check(R.string.pocketpc_scroll_two_fingers, settings.twoFingerScroll);
        strip = check(stream ? R.string.pocketpc_scroll_strip_stream : R.string.pocketpc_scroll_strips,
                stream ? settings.streamStrip : settings.strips);
        buttons = check(R.string.pocketpc_scroll_buttons, settings.scrollButtons);
        pinch = stream ? check(R.string.pocketpc_pinch_zoom, settings.pinchZoom) : null;

        heading(R.string.pocketpc_controls_buttons);
        TextView sizeLabel = new TextView(context);
        sizeLabel.setText(R.string.pocketpc_button_size);
        box.addView(sizeLabel);
        size = new Spinner(context);
        ArrayAdapter<String> sizes = new ArrayAdapter<>(context, android.R.layout.simple_spinner_item,
                context.getResources().getStringArray(R.array.pocketpc_button_sizes));
        sizes.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        size.setAdapter(sizes);
        size.setSelection(settings.size);
        box.addView(size);
        leftHanded = check(R.string.pocketpc_left_handed, settings.leftHanded);
        otherSide = check(stream ? R.string.pocketpc_toolbar_bottom : R.string.pocketpc_buttons_above, settings.otherSide);
        if (stream) {
            opacity = seek(100 - ControlSettings.MIN_OPACITY, settings.opacity - ControlSettings.MIN_OPACITY,
                    p -> context.getString(R.string.pocketpc_toolbar_opacity, p + ControlSettings.MIN_OPACITY));
            pins = check(R.string.pocketpc_stream_pins, settings.streamPins);
        }

        heading(R.string.pocketpc_controls_feedback);
        haptic = check(R.string.pocketpc_haptic, settings.haptic);
        showSent = check(R.string.pocketpc_show_sent, settings.showSent);
        pointer = seek(14, Math.max(0, settings.pointerSize - 1), p -> p == 0
                ? context.getString(R.string.pocketpc_pointer_normal) : context.getString(R.string.pocketpc_pointer_size, p + 1));
    }

    /** Takes what was chosen and saves it. */
    void save() {
        settings.scroll.speed = (speed.getProgress() + 1) / 4.0;
        settings.scroll.stepByStep = steps.isChecked();
        settings.scroll.reverse = reverse.isChecked();
        settings.scroll.momentum = momentum.isChecked();
        if (stream) {
            settings.streamStrip = strip.isChecked();
            settings.pinchZoom = pinch.isChecked();
            settings.opacity = opacity.getProgress() + ControlSettings.MIN_OPACITY;
            settings.streamPins = pins.isChecked();
        } else {
            settings.strips = strip.isChecked();
            settings.twoFingerScroll = twoFingers.isChecked();
        }
        settings.scrollButtons = buttons.isChecked();
        settings.size = size.getSelectedItemPosition();
        settings.leftHanded = leftHanded.isChecked();
        settings.otherSide = otherSide.isChecked();
        settings.haptic = haptic.isChecked();
        settings.showSent = showSent.isChecked();
        settings.pointerSize = pointer.getProgress() == 0 ? 0 : pointer.getProgress() + 1;
        settings.save();
    }

    private interface Label {
        String text(int progress);
    }

    private void heading(int text) {
        TextView view = new TextView(context);
        view.setText(text);
        view.setTypeface(Typeface.DEFAULT_BOLD);
        view.setPadding(0, (int) (16 * context.getResources().getDisplayMetrics().density), 0, 0);
        box.addView(view);
    }

    private CheckBox check(int text, boolean checked) {
        CheckBox view = new CheckBox(context);
        view.setText(text);
        view.setChecked(checked);
        box.addView(view);
        return view;
    }

    private SeekBar seek(int max, int progress, Label label) {
        final TextView text = new TextView(context);
        SeekBar bar = new SeekBar(context);
        bar.setMax(max);
        bar.setProgress(progress);
        text.setText(label.text(bar.getProgress()));
        bar.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override
            public void onProgressChanged(SeekBar seekBar, int value, boolean fromUser) {
                text.setText(label.text(value));
            }

            @Override
            public void onStartTrackingTouch(SeekBar seekBar) {
            }

            @Override
            public void onStopTrackingTouch(SeekBar seekBar) {
            }
        });
        box.addView(text);
        box.addView(bar);
        return bar;
    }
}
