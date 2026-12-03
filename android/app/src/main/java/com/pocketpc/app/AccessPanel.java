package com.pocketpc.app;

import android.content.Context;
import android.graphics.Color;
import android.graphics.Typeface;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.limelight.R;
import com.pocketpc.core.PairedPc;

import org.json.JSONObject;

import java.text.DateFormat;
import java.util.Date;
import java.util.List;

/**
 * Away from home: whether this phone can reach the PC through Tailscale, the private network between your own
 * devices. Shows what Tailscale on the PC reports (connected or why not, key expiry), tests the Tailscale path from
 * this phone on demand, and explains the setup. No router ports are ever opened.
 */
final class AccessPanel implements RemotePanel {
    private static final int COLOR_OK = Color.rgb(46, 160, 67);
    private static final int COLOR_WAIT = Color.rgb(210, 150, 0);
    private static final int COLOR_ERROR = Color.rgb(200, 60, 50);
    /** Key expiry this close is shown as a warning. */
    private static final int EXPIRY_WARNING_DAYS = 14;

    /** What the panel needs from the Remote screen. */
    interface Host {
        /** The PC this screen controls (its addresses as this phone knows them). */
        PairedPc pc();

        /** True while connected to the PC through Tailscale right now. */
        boolean viaTailscale();

        /** When this phone last reached the PC through Tailscale (milliseconds since 1970), or 0 if never. */
        long tailscaleOkAt();

        /** Connects to the PC through its Tailscale address only and pings it; the answer comes on the UI thread. */
        void testTailscale(Reply reply);
    }

    private final Context context;
    private final Commands commands;
    private final Host host;

    private final TextView status;
    private final TextView detail;
    private final TextView expiry;
    private final int expiryColor;
    private final TextView guide;
    private final Button test;
    private final Button checkAgain;
    private final TextView testResult;

    private JSONObject last;
    private boolean enabled = true;
    private boolean testing;

    AccessPanel(Context context, LinearLayout root, Commands commands, Host host) {
        this.context = context;
        this.commands = commands;
        this.host = host;
        float density = context.getResources().getDisplayMetrics().density;
        int gap = Math.round(8 * density);

        status = new TextView(context);
        status.setTypeface(Typeface.DEFAULT_BOLD);
        root.addView(status);

        detail = small();
        root.addView(detail);

        expiry = small();
        expiry.setPadding(0, gap / 2, 0, 0);
        expiry.setVisibility(View.GONE);
        expiryColor = expiry.getCurrentTextColor();
        root.addView(expiry);

        guide = small();
        guide.setPadding(0, gap / 2, 0, 0);
        guide.setText(R.string.pocketpc_access_guide);
        guide.setVisibility(View.GONE);
        root.addView(guide);

        LinearLayout buttons = new LinearLayout(context);
        buttons.setOrientation(LinearLayout.HORIZONTAL);
        buttons.setPadding(0, gap / 2, 0, 0);
        test = new Button(context);
        test.setText(R.string.pocketpc_access_test);
        test.setOnClickListener(v -> runTest());
        buttons.addView(test, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        checkAgain = new Button(context);
        checkAgain.setText(R.string.pocketpc_access_check_again);
        checkAgain.setOnClickListener(v -> commands.send("access.check", new JSONObject()));
        buttons.addView(checkAgain, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        root.addView(buttons);

        testResult = small();
        testResult.setVisibility(View.GONE);
        root.addView(testResult);

        TextView privateNote = small();
        privateNote.setPadding(0, gap / 2, 0, 0);
        privateNote.setText(R.string.pocketpc_access_private_note);
        root.addView(privateNote);
    }

    @Override
    public void render(JSONObject section) {
        last = section;
        PairedPc pc = host.pc();
        List<String> known = pc == null ? java.util.Collections.<String>emptyList() : pc.tailscaleHosts();
        boolean phoneKnowsAddress = !known.isEmpty();
        String state = section.isNull("tailscale") ? null : section.optString("tailscale", null);
        long okAt = host.tailscaleOkAt();

        boolean ready = false;
        if (state == null) {
            show(COLOR_WAIT, R.string.pocketpc_access_checking);
        } else {
            switch (state) {
                case "running":
                    if (!phoneKnowsAddress) {
                        show(COLOR_WAIT, R.string.pocketpc_access_learning);
                    } else if (host.viaTailscale() || okAt > 0) {
                        show(COLOR_OK, R.string.pocketpc_access_ready);
                        ready = true;
                    } else {
                        show(COLOR_WAIT, R.string.pocketpc_access_untested);
                    }
                    break;
                case "starting":
                    show(COLOR_WAIT, R.string.pocketpc_access_starting);
                    break;
                case "stopped":
                    show(COLOR_ERROR, R.string.pocketpc_access_stopped);
                    break;
                case "needs_login":
                    show(COLOR_ERROR, R.string.pocketpc_access_needs_login);
                    break;
                case "needs_approval":
                    show(COLOR_ERROR, R.string.pocketpc_access_needs_approval);
                    break;
                case "other_user":
                    show(COLOR_ERROR, R.string.pocketpc_access_other_user);
                    break;
                case "not_running":
                    show(COLOR_ERROR, R.string.pocketpc_access_not_running);
                    break;
                case "not_installed":
                    show(COLOR_ERROR, R.string.pocketpc_access_not_installed);
                    break;
                default:
                    show(COLOR_WAIT, R.string.pocketpc_access_unknown);
                    break;
            }
        }

        // Where the PC is on Tailscale, and when this phone last got through.
        String address = section.isNull("address") ? null : section.optString("address", null);
        String name = section.isNull("name") ? null : section.optString("name", null);
        StringBuilder text = new StringBuilder();
        if (address != null) {
            text.append(context.getString(R.string.pocketpc_access_address, name != null ? name + " (" + address + ")" : address));
        }
        if (host.viaTailscale()) {
            appendLine(text, context.getString(R.string.pocketpc_access_connected_now));
        } else if (okAt > 0) {
            appendLine(text, context.getString(R.string.pocketpc_access_last_ok,
                    DateFormat.getDateTimeInstance(DateFormat.MEDIUM, DateFormat.SHORT).format(new Date(okAt))));
        }
        detail.setText(text.toString());
        detail.setVisibility(text.length() > 0 ? View.VISIBLE : View.GONE);

        if (section.has("keyExpiryDays") && !section.isNull("keyExpiryDays")) {
            int days = section.optInt("keyExpiryDays");
            expiry.setText(days < 0
                    ? context.getString(R.string.pocketpc_access_key_expired)
                    : context.getResources().getQuantityString(R.plurals.pocketpc_access_key_expires, days, days));
            boolean urgent = days <= EXPIRY_WARNING_DAYS;
            expiry.setTypeface(urgent ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT);
            expiry.setTextColor(!urgent ? expiryColor : days < 0 ? COLOR_ERROR : COLOR_WAIT);
            expiry.setVisibility(View.VISIBLE);
        } else {
            expiry.setVisibility(View.GONE);
        }

        guide.setVisibility(ready ? View.GONE : View.VISIBLE);
        refreshEnabled();
    }

    @Override
    public void setEnabled(boolean enabled) {
        this.enabled = enabled;
        refreshEnabled();
    }

    private void refreshEnabled() {
        PairedPc pc = host.pc();
        boolean hasAddress = pc != null && !pc.tailscaleHosts().isEmpty();
        // The test opens its own connection, so it works whenever the phone knows the address.
        test.setEnabled(hasAddress && !testing);
        checkAgain.setEnabled(enabled);
    }

    private void runTest() {
        testing = true;
        test.setText(R.string.pocketpc_access_testing);
        testResult.setVisibility(View.GONE);
        refreshEnabled();
        host.testTailscale(new Reply() {
            @Override
            public void onResult(JSONObject result) {
                done(context.getString(R.string.pocketpc_access_test_ok, result.optString("host"), result.optLong("ms")));
            }

            @Override
            public void onError(String message) {
                done(context.getString(R.string.pocketpc_access_test_failed, message));
            }
        });
    }

    private void done(String message) {
        testing = false;
        test.setText(R.string.pocketpc_access_test);
        testResult.setText(message);
        testResult.setVisibility(View.VISIBLE);
        if (last != null) {
            render(last); // a test that worked turns the status green
        } else {
            refreshEnabled();
        }
    }

    private void show(int color, int text) {
        status.setTextColor(color);
        status.setText(text);
    }

    private static void appendLine(StringBuilder text, String line) {
        if (text.length() > 0) {
            text.append('\n');
        }
        text.append(line);
    }

    private TextView small() {
        TextView view = new TextView(context);
        view.setTextAppearance(android.R.style.TextAppearance_Small);
        return view;
    }
}
