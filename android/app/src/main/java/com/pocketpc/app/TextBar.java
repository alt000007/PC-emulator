package com.pocketpc.app;

import android.app.Activity;
import android.content.Context;
import android.graphics.Color;
import android.text.Editable;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextWatcher;
import android.view.View;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;

import com.limelight.R;
import com.pocketpc.core.LiveText;

/**
 * "Type with the phone": a text box for a whole sentence, with the phone's own keyboard (suggestions, dictation,
 * accents). Send types it on the PC at once; "Live" types along while the person writes, corrections included.
 */
final class TextBar extends LinearLayout {

    /** Where the text goes. */
    interface Output {
        boolean canSend();

        void text(String text);

        void key(String name);

        void sent(String label);

        void closed();
    }

    private static final int MAX_TEXT = 5000;

    private final Activity activity;
    private final ControlSettings settings;
    private final Output output;
    private final EditText edit;
    private final CheckBox live;
    /** Live: what the PC has so far. */
    private String onPc = "";

    TextBar(Activity activity, ControlSettings settings, Output output) {
        super(activity);
        this.activity = activity;
        this.settings = settings;
        this.output = output;
        float density = getResources().getDisplayMetrics().density;
        int pad = (int) (8 * density);
        setOrientation(VERTICAL);
        setPadding(pad, pad / 2, pad, pad / 2);
        setBackgroundColor(0xF0202020);
        setClickable(true); // touches between the buttons don't reach what is behind

        edit = new EditText(activity);
        edit.setTextColor(Color.WHITE);
        edit.setHintTextColor(0xFFAAAAAA);
        edit.setHint(R.string.pocketpc_text_hint);
        edit.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE | InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
                | InputType.TYPE_TEXT_FLAG_AUTO_CORRECT);
        edit.setImeOptions(EditorInfo.IME_FLAG_NO_EXTRACT_UI | EditorInfo.IME_FLAG_NO_FULLSCREEN);
        edit.setMaxLines(4);
        edit.setFilters(new InputFilter[] {new InputFilter.LengthFilter(MAX_TEXT)});
        addView(edit, new LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT));

        LinearLayout row = new LinearLayout(activity);
        row.setGravity(android.view.Gravity.CENTER_VERTICAL);
        live = new CheckBox(activity);
        live.setText(R.string.pocketpc_text_live);
        live.setTextColor(Color.WHITE);
        row.addView(live, new LayoutParams(0, LayoutParams.WRAP_CONTENT, 1));
        Button enter = new Button(activity, null, android.R.attr.buttonStyleSmall);
        enter.setText("⏎");
        enter.setContentDescription("Enter");
        row.addView(enter);
        Button send = new Button(activity, null, android.R.attr.buttonStyleSmall);
        send.setText(R.string.pocketpc_text_send);
        row.addView(send);
        Button close = new Button(activity, null, android.R.attr.buttonStyleSmall);
        close.setText("✕");
        close.setContentDescription(activity.getString(R.string.pocketpc_close));
        row.addView(close);
        addView(row);

        live.setOnCheckedChangeListener((view, on) -> {
            onPc = "";
            if (on) {
                follow();
            }
        });
        edit.addTextChangedListener(new TextWatcher() {
            @Override
            public void beforeTextChanged(CharSequence s, int start, int count, int after) {
            }

            @Override
            public void onTextChanged(CharSequence s, int start, int before, int count) {
            }

            @Override
            public void afterTextChanged(Editable s) {
                if (live.isChecked()) {
                    follow();
                }
            }
        });
        enter.setOnClickListener(v -> {
            settings.tick(v);
            if (output.canSend()) {
                output.key("enter");
                output.sent("Enter");
                startOver();
            }
        });
        send.setOnClickListener(v -> {
            settings.tick(v);
            send();
        });
        close.setOnClickListener(v -> close());
    }

    void open() {
        setVisibility(VISIBLE);
        edit.requestFocus();
        InputMethodManager keyboard = activity.getSystemService(InputMethodManager.class);
        if (keyboard != null) {
            edit.post(() -> keyboard.showSoftInput(edit, 0));
        }
    }

    boolean isOpen() {
        return getVisibility() == VISIBLE;
    }

    void close() {
        if (!isOpen()) {
            return;
        }
        startOver();
        InputMethodManager keyboard = (InputMethodManager) activity.getSystemService(Context.INPUT_METHOD_SERVICE);
        if (keyboard != null) {
            keyboard.hideSoftInputFromWindow(getWindowToken(), 0);
        }
        edit.clearFocus();
        setVisibility(View.GONE);
        output.closed();
    }

    private void send() {
        String text = LiveText.clean(edit.getText().toString());
        if (text.isEmpty() || !output.canSend()) {
            return; // the text stays in the box
        }
        if (!live.isChecked()) {
            type(text);
        }
        output.sent(activity.getString(R.string.pocketpc_text_sent));
        startOver();
    }

    private void startOver() {
        onPc = "";
        boolean on = live.isChecked();
        if (on) {
            live.setChecked(false); // emptying the box doesn't delete the text on the PC
        }
        edit.setText("");
        live.setChecked(on);
    }

    /** Live: makes the PC's text the same as the box's. */
    private void follow() {
        String now = LiveText.clean(edit.getText().toString());
        if (now.equals(onPc) || !output.canSend()) {
            return;
        }
        LiveText.Change change = LiveText.change(onPc, now);
        for (int i = 0; i < change.backspaces; i++) {
            output.key("backspace");
        }
        type(change.insert);
        onPc = now;
    }

    /** Line ends go as Enter, which every program takes. */
    private void type(String text) {
        String[] lines = text.split("\n", -1);
        for (int i = 0; i < lines.length; i++) {
            if (i > 0) {
                output.key("enter");
            }
            if (!lines[i].isEmpty()) {
                output.text(lines[i]);
            }
        }
    }
}
