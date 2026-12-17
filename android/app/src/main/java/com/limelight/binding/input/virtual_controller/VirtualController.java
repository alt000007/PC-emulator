/**
 * Created by Karim Mreisi.
 */

package com.limelight.binding.input.virtual_controller;

import android.content.Context;
import android.os.Handler;
import android.os.Looper;
import android.util.DisplayMetrics;
import android.view.View;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.Toast;

import com.limelight.LimeLog;
import com.limelight.R;
import com.limelight.binding.input.ControllerHandler;

import java.util.ArrayList;
import java.util.List;

public class VirtualController {
    public static class ControllerInputContext {
        public short inputMap = 0x0000;
        public byte leftTrigger = 0x00;
        public byte rightTrigger = 0x00;
        public short rightStickX = 0x0000;
        public short rightStickY = 0x0000;
        public short leftStickX = 0x0000;
        public short leftStickY = 0x0000;
    }

    public enum ControllerMode {
        Active,
        MoveButtons,
        ResizeButtons
    }

    /** PocketPC: told when layout editing starts or ends (the stream ignores touches while editing). */
    public interface OnModeChangedListener {
        void onModeChanged(ControllerMode mode);
    }

    private static final boolean _PRINT_DEBUG_INFORMATION = false;

    private final ControllerHandler controllerHandler;
    private final Context context;
    private final Handler handler;

    private final Runnable delayedRetransmitRunnable = new Runnable() {
        @Override
        public void run() {
            sendControllerInputContextInternal();
        }
    };

    private FrameLayout frame_layout = null;

    ControllerMode currentMode = ControllerMode.Active;
    ControllerInputContext inputContext = new ControllerInputContext();

    private Button buttonConfigure = null;

    private List<VirtualControllerElement> elements = new ArrayList<>();

    private OnModeChangedListener modeChangedListener;

    public VirtualController(final ControllerHandler controllerHandler, FrameLayout layout, final Context context) {
        this.controllerHandler = controllerHandler;
        this.frame_layout = layout;
        this.context = context;
        this.handler = new Handler(Looper.getMainLooper());

        buttonConfigure = new Button(context);
        buttonConfigure.setAlpha(0.25f);
        buttonConfigure.setFocusable(false);
        buttonConfigure.setBackgroundResource(R.drawable.ic_settings);
        // PocketPC: a single tap on this faint corner button used to switch the stream into layout editing, where
        // every touch on the stream is ignored, including a finger-lift ending a held click. That accidental tap was
        // the controller-UI lockout. Editing now starts only with a long press; a tap just says how.
        buttonConfigure.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                if (currentMode == ControllerMode.Active) {
                    Toast.makeText(context, R.string.pocketpc_osc_hold_to_edit, Toast.LENGTH_SHORT).show();
                    return;
                }
                advanceMode();
            }
        });
        buttonConfigure.setOnLongClickListener(new View.OnLongClickListener() {
            @Override
            public boolean onLongClick(View v) {
                if (currentMode != ControllerMode.Active) {
                    return false;
                }
                advanceMode();
                return true;
            }
        });

    }

    private void advanceMode() {
        String message;

        if (currentMode == ControllerMode.Active){
            currentMode = ControllerMode.MoveButtons;
            message = context.getString(R.string.pocketpc_osc_editing_move);
        } else if (currentMode == ControllerMode.MoveButtons) {
            currentMode = ControllerMode.ResizeButtons;
            message = context.getString(R.string.pocketpc_osc_editing_resize);
        } else {
            currentMode = ControllerMode.Active;
            VirtualControllerConfigurationLoader.saveProfile(VirtualController.this, context);
            message = context.getString(R.string.pocketpc_osc_editing_done);
        }

        Toast.makeText(context, message, Toast.LENGTH_SHORT).show();

        buttonConfigure.invalidate();

        for (VirtualControllerElement element : elements) {
            element.invalidate();
        }

        if (modeChangedListener != null) {
            modeChangedListener.onModeChanged(currentMode);
        }
    }

    /** PocketPC: starts moving the buttons (from the 🎮 button's "Edit layout"); the corner button goes on to resizing. */
    public void startConfiguration() {
        if (currentMode == ControllerMode.Active) {
            advanceMode();
        }
    }

    /** PocketPC: leaves layout editing (saving the layout), e.g. from the stream's exit menu. */
    public void exitConfigurationMode() {
        if (currentMode == ControllerMode.Active) {
            return;
        }
        currentMode = ControllerMode.ResizeButtons;
        advanceMode();
    }

    public void setOnModeChangedListener(OnModeChangedListener listener) {
        this.modeChangedListener = listener;
    }

    Handler getHandler() {
        return handler;
    }

    public void hide() {
        for (VirtualControllerElement element : elements) {
            element.setVisibility(View.INVISIBLE);
        }

        buttonConfigure.setVisibility(View.INVISIBLE);
    }

    public void show() {
        for (VirtualControllerElement element : elements) {
            element.setVisibility(View.VISIBLE);
        }

        buttonConfigure.setVisibility(View.VISIBLE);
    }

    public void removeElements() {
        for (VirtualControllerElement element : elements) {
            frame_layout.removeView(element);
        }
        elements.clear();

        frame_layout.removeView(buttonConfigure);
    }

    public void setOpacity(int opacity) {
        for (VirtualControllerElement element : elements) {
            element.setOpacity(opacity);
        }
    }


    public void addElement(VirtualControllerElement element, int x, int y, int width, int height) {
        elements.add(element);
        FrameLayout.LayoutParams layoutParams = new FrameLayout.LayoutParams(width, height);
        layoutParams.setMargins(x, y, 0, 0);

        frame_layout.addView(element, layoutParams);
    }

    public List<VirtualControllerElement> getElements() {
        return elements;
    }

    private static final void _DBG(String text) {
        if (_PRINT_DEBUG_INFORMATION) {
            LimeLog.info("VirtualController: " + text);
        }
    }

    /**
     * PocketPC: lets go of every button and centres both sticks on the PC. The buttons are rebuilt when the screen
     * turns, and a finger on a removed button never lifts there, so whatever it held would stay held.
     */
    public void releaseAll() {
        inputContext = new ControllerInputContext();
        sendControllerInputContext();
    }

    public void refreshLayout() {
        if (!elements.isEmpty()) {
            releaseAll();
        }
        removeElements();

        DisplayMetrics screen = context.getResources().getDisplayMetrics();

        // PocketPC: sized from the short side, and upright just above the controller (the top is the picture and
        // the quick buttons).
        int buttonSize = (int)(Math.min(screen.heightPixels, screen.widthPixels)*0.06f);
        FrameLayout.LayoutParams params = new FrameLayout.LayoutParams(buttonSize, buttonSize);
        params.leftMargin = 15;
        params.topMargin = 15;
        if (VirtualControllerConfigurationLoader.isPortrait(context)) {
            params.topMargin = screen.heightPixels - VirtualControllerConfigurationLoader.portraitBoxHeight(context)
                    - buttonSize - 15;
        }
        frame_layout.addView(buttonConfigure, params);

        // Start with the default layout
        VirtualControllerConfigurationLoader.createDefaultLayout(this, context);

        // Apply user preferences onto the default layout
        VirtualControllerConfigurationLoader.loadFromPreferences(this, context);
    }

    public ControllerMode getControllerMode() {
        return currentMode;
    }

    public ControllerInputContext getControllerInputContext() {
        return inputContext;
    }

    private void sendControllerInputContextInternal() {
        _DBG("INPUT_MAP + " + inputContext.inputMap);
        _DBG("LEFT_TRIGGER " + inputContext.leftTrigger);
        _DBG("RIGHT_TRIGGER " + inputContext.rightTrigger);
        _DBG("LEFT STICK X: " + inputContext.leftStickX + " Y: " + inputContext.leftStickY);
        _DBG("RIGHT STICK X: " + inputContext.rightStickX + " Y: " + inputContext.rightStickY);

        if (controllerHandler != null) {
            controllerHandler.reportOscState(
                    inputContext.inputMap,
                    inputContext.leftStickX,
                    inputContext.leftStickY,
                    inputContext.rightStickX,
                    inputContext.rightStickY,
                    inputContext.leftTrigger,
                    inputContext.rightTrigger
            );
        }
    }

    void sendControllerInputContext() {
        // Cancel retransmissions of prior gamepad inputs
        handler.removeCallbacks(delayedRetransmitRunnable);

        sendControllerInputContextInternal();

        // HACK: GFE sometimes discards gamepad packets when they are received
        // very shortly after another. This can be critical if an axis zeroing packet
        // is lost and causes an analog stick to get stuck. To avoid this, we retransmit
        // the gamepad state a few times unless another input event happens before then.
        handler.postDelayed(delayedRetransmitRunnable, 25);
        handler.postDelayed(delayedRetransmitRunnable, 50);
        handler.postDelayed(delayedRetransmitRunnable, 75);
    }
}
