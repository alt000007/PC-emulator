package com.pocketpc.app;

import android.content.Context;
import android.graphics.Color;
import android.graphics.Typeface;
import android.os.Handler;
import android.os.Looper;
import android.view.View;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.limelight.R;
import com.pocketpc.core.OutsideCheck;
import com.pocketpc.core.PairedPc;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.IOException;
import java.text.DateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.List;
import java.util.Map;

/**
 * Away from home: whether this phone can reach the PC through Tailscale, the private network between your own
 * devices. Shows what Tailscale on the PC reports (connected or why not, key expiry), tests the Tailscale path from
 * this phone on demand, and explains the setup. No router ports are ever opened.
 * <p>
 * It also shows that nothing at home is open to the internet for this PC: what the router says (asked by the PC over
 * UPnP, on the home network), Sunshine's own UPnP setting, and, on mobile data, a check from outside: the phone tries
 * the PC's ports at the router's internet address, like a stranger on the internet would, and each must be closed.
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
    private final TextView exposureStatus;
    private final TextView exposureDetail;
    private final Button outside;
    private final TextView outsideResult;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private boolean checkingOutside;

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

        // Nothing open to the internet: the router's word, and a check from outside.
        exposureStatus = new TextView(context);
        exposureStatus.setTypeface(Typeface.DEFAULT_BOLD);
        exposureStatus.setPadding(0, gap, 0, 0);
        exposureStatus.setVisibility(View.GONE);
        root.addView(exposureStatus);

        exposureDetail = small();
        exposureDetail.setVisibility(View.GONE);
        root.addView(exposureDetail);

        outside = new Button(context);
        outside.setText(R.string.pocketpc_exposure_outside);
        outside.setOnClickListener(v -> checkFromOutside());
        outside.setVisibility(View.GONE);
        LinearLayout.LayoutParams wrap = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        root.addView(outside, wrap);

        outsideResult = small();
        outsideResult.setVisibility(View.GONE);
        root.addView(outsideResult);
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
        renderExposure(section.optJSONObject("exposure"));
        refreshEnabled();
    }

    /** What the router says about ports open to this PC (the PC asks it over UPnP, on the home network). */
    private void renderExposure(JSONObject exposure) {
        if (exposure == null) {
            exposureStatus.setVisibility(View.GONE); // an older PocketPC on the PC
            exposureDetail.setVisibility(View.GONE);
            outside.setVisibility(View.GONE);
            return;
        }
        String verdict = exposure.optString("verdict", "unknown");
        String router = exposure.isNull("router") ? null : exposure.optString("router", null);
        StringBuilder text = new StringBuilder();
        switch (verdict) {
            case "closed":
                exposureStatus.setTextColor(COLOR_OK);
                exposureStatus.setText(R.string.pocketpc_exposure_closed);
                appendLine(text, context.getString("none".equals(router)
                        ? R.string.pocketpc_exposure_no_upnp : R.string.pocketpc_exposure_upnp_nothing));
                break;
            case "open":
                exposureStatus.setTextColor(COLOR_ERROR);
                exposureStatus.setText(R.string.pocketpc_exposure_open);
                JSONArray mappings = exposure.optJSONArray("mappings");
                for (int i = 0; mappings != null && i < mappings.length(); i++) {
                    JSONObject m = mappings.optJSONObject(i);
                    if (m == null) {
                        continue;
                    }
                    appendLine(text, context.getString(R.string.pocketpc_exposure_mapping,
                            m.optString("protocol"), m.optInt("externalPort"), m.optInt("internalPort"),
                            m.optString("description").isEmpty() ? "?" : m.optString("description"))
                            + (m.optBoolean("enabled", true) ? "" : " " + context.getString(R.string.pocketpc_exposure_mapping_disabled)));
                }
                if (exposure.optBoolean("sunshineUpnp")) {
                    appendLine(text, context.getString(R.string.pocketpc_exposure_sunshine_upnp));
                }
                appendLine(text, context.getString(R.string.pocketpc_exposure_fix));
                break;
            case "checking":
                exposureStatus.setTextColor(COLOR_WAIT);
                exposureStatus.setText(R.string.pocketpc_exposure_checking);
                break;
            default:
                exposureStatus.setTextColor(COLOR_WAIT);
                exposureStatus.setText(R.string.pocketpc_exposure_unknown);
                String error = exposure.isNull("routerError") ? null : exposure.optString("routerError", null);
                appendLine(text, context.getString(R.string.pocketpc_exposure_unknown_detail, error != null ? error : "?"));
                break;
        }
        if (exposure.optBoolean("sharedPublicAddress")) {
            appendLine(text, context.getString(R.string.pocketpc_exposure_cgnat));
        }
        int others = exposure.optInt("otherMappings");
        if (others > 0) {
            appendLine(text, context.getResources().getQuantityString(R.plurals.pocketpc_exposure_other_devices, others, others));
        }
        exposureStatus.setVisibility(View.VISIBLE);
        exposureDetail.setText(text.toString());
        exposureDetail.setVisibility(text.length() > 0 ? View.VISIBLE : View.GONE);
        outside.setVisibility(View.VISIBLE);
    }

    /**
     * On mobile data: tries the PC's ports at the router's internet address, as anyone on the internet could. Each
     * must be closed (refused or no answer). Only connects and disconnects; sends nothing.
     */
    private void checkFromOutside() {
        JSONObject exposure = last != null ? last.optJSONObject("exposure") : null;
        String address = exposure == null || exposure.isNull("publicAddress") ? null : exposure.optString("publicAddress", null);
        if (address == null) {
            showOutside(context.getString(R.string.pocketpc_exposure_outside_no_address));
            return;
        }
        if (exposure.optBoolean("sharedPublicAddress")) {
            showOutside(context.getString(R.string.pocketpc_exposure_cgnat));
            return;
        }
        if (!Networks.onMobileData(context)) {
            showOutside(context.getString(R.string.pocketpc_exposure_outside_needs_mobile));
            return;
        }
        final List<Integer> ports = new ArrayList<>();
        JSONArray list = exposure.optJSONArray("checkPorts");
        for (int i = 0; list != null && i < list.length(); i++) {
            int port = list.optInt(i);
            if (port > 0 && port < 65536) {
                ports.add(port);
            }
        }
        if (ports.isEmpty()) {
            ports.add(47880);
        }
        checkingOutside = true;
        outside.setEnabled(false);
        outside.setText(R.string.pocketpc_exposure_outside_running);
        final String target = address;
        new Thread(() -> {
            String message;
            try {
                Map<Integer, OutsideCheck.Result> results = OutsideCheck.probe(target, ports, 4000);
                StringBuilder open = new StringBuilder();
                for (Map.Entry<Integer, OutsideCheck.Result> entry : results.entrySet()) {
                    if (entry.getValue() == OutsideCheck.Result.OPEN) {
                        open.append(open.length() > 0 ? ", " : "").append(entry.getKey());
                    }
                }
                message = open.length() == 0
                        ? context.getString(R.string.pocketpc_exposure_outside_ok, ports.size(), joinPorts(ports))
                        : context.getString(R.string.pocketpc_exposure_outside_open, open.toString());
            } catch (IOException e) {
                message = context.getString(R.string.pocketpc_exposure_outside_failed, e.getMessage());
            }
            final String text = message;
            ui.post(() -> {
                checkingOutside = false;
                outside.setText(R.string.pocketpc_exposure_outside);
                refreshEnabled();
                showOutside(text);
            });
        }, "PocketPC-outside-check").start();
    }

    private void showOutside(String text) {
        outsideResult.setText(text);
        outsideResult.setVisibility(View.VISIBLE);
    }

    private static String joinPorts(List<Integer> ports) {
        StringBuilder text = new StringBuilder();
        for (int port : ports) {
            text.append(text.length() > 0 ? ", " : "").append(port);
        }
        return text.toString();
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
        outside.setEnabled(!checkingOutside);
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
