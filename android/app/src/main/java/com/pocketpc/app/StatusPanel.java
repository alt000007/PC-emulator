package com.pocketpc.app;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Typeface;
import android.util.Base64;
import android.view.View;
import android.widget.Button;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.TextView;

import com.limelight.R;

import org.json.JSONException;
import org.json.JSONObject;

import java.text.DateFormat;
import java.text.ParseException;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

/**
 * Status: CPU, memory and GPU load, temperatures, OBS live / recording, StreamPilot, and Peek.
 * <p>
 * The PC measures only while a phone has the Remote tab open and pushes each reading, so nothing is polled here.
 * Peek is one small screenshot per tap, only when it was switched on at the PC; the picture stays in memory and is
 * dropped when the connection ends.
 */
final class StatusPanel implements RemotePanel {
    private static final int MIN_PEEK_WIDTH = 320;
    private static final int MAX_PEEK_WIDTH = 960;

    private final Context context;
    private final Requests requests;

    private final TextView cpu;
    private final TextView cpuTempNote;
    private final TextView ram;
    private final TextView gpu;
    /** Which card and interface the GPU numbers come from, and why any of them is missing. */
    private final TextView gpuNote;
    private final LinearLayout obsRow;
    private final TextView obs;
    private final TextView obsNote;
    private final LinearLayout streamPilotRow;
    private final TextView streamPilot;
    private final TextView note;
    private final Button peek;
    private final TextView peekNote;
    private final ImageView peekImage;
    private final TextView peekCaption;

    private boolean enabled = true;
    private boolean peekAllowed;
    private boolean peekBusy;
    /** Bumped for each Peek and when the connection ends, so a late answer to an older one is ignored. */
    private int peekRequest;

    StatusPanel(Context context, LinearLayout root, Requests requests) {
        this.context = context;
        this.requests = requests;
        float density = context.getResources().getDisplayMetrics().density;
        int gap = Math.round(8 * density);
        int labelWidth = Math.round(110 * density);

        cpu = new TextView(context);
        root.addView(row(R.string.pocketpc_status_cpu, cpu, labelWidth));
        cpuTempNote = small();
        cpuTempNote.setVisibility(View.GONE);
        root.addView(cpuTempNote);

        ram = new TextView(context);
        root.addView(row(R.string.pocketpc_status_ram, ram, labelWidth));

        gpu = new TextView(context);
        root.addView(row(R.string.pocketpc_status_gpu, gpu, labelWidth));
        gpuNote = small();
        gpuNote.setVisibility(View.GONE);
        root.addView(gpuNote);

        obs = new TextView(context);
        obsRow = row(R.string.pocketpc_status_obs, obs, labelWidth);
        root.addView(obsRow);
        obsNote = small();
        obsNote.setVisibility(View.GONE);
        root.addView(obsNote);

        streamPilot = new TextView(context);
        streamPilotRow = row(R.string.pocketpc_status_streampilot, streamPilot, labelWidth);
        root.addView(streamPilotRow);

        note = small();
        note.setPadding(0, gap / 2, 0, 0);
        root.addView(note);

        peek = new Button(context);
        peek.setText(R.string.pocketpc_status_peek);
        peek.setOnClickListener(v -> takePeek());
        LinearLayout.LayoutParams peekParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.WRAP_CONTENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        peekParams.topMargin = gap;
        root.addView(peek, peekParams);

        peekNote = small();
        root.addView(peekNote);

        peekImage = new ImageView(context);
        peekImage.setAdjustViewBounds(true);
        peekImage.setScaleType(ImageView.ScaleType.FIT_CENTER);
        peekImage.setContentDescription(context.getString(R.string.pocketpc_status_peek_description));
        peekImage.setVisibility(View.GONE);
        peekImage.setOnClickListener(v -> clearPeek());
        LinearLayout.LayoutParams imageParams = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT, LinearLayout.LayoutParams.WRAP_CONTENT);
        imageParams.topMargin = gap;
        root.addView(peekImage, imageParams);

        peekCaption = small();
        peekCaption.setVisibility(View.GONE);
        root.addView(peekCaption);
    }

    @Override
    public void render(JSONObject s) {
        // RAM is always readable, so no RAM yet means no reading yet (the PC just started measuring).
        boolean measured = number(s, "ramTotalMb") != null;

        // Why a reading is missing, from the PC: "unavailable" + reason, or "needs_setup" + reason + the one fix.
        JSONObject notes = s.optJSONObject("notes");

        Double cpuLoad = number(s, "cpu");
        Double cpuTemp = number(s, "cpuTemp");
        cpu.setText(measured ? join(percent(cpuLoad), cpuTemp == null ? null : temperature(cpuTemp)) : waiting());
        String source = text(s, "cpuTempSource");
        String cpuNotes = lines(cpuLoad == null ? note(notes, "cpu", R.string.pocketpc_status_label_cpu) : null,
                cpuTemp == null ? note(notes, "cpuTemp", R.string.pocketpc_status_label_cpu_temp) : null);
        if (measured && cpuTemp == null && cpuNotes.isEmpty()) {
            cpuTempNote.setText(R.string.pocketpc_status_cpu_temp_hint); // an older PocketPC on the PC: no notes
            cpuTempNote.setVisibility(View.VISIBLE);
        } else if (measured && !cpuNotes.isEmpty()) {
            cpuTempNote.setText(cpuNotes);
            cpuTempNote.setVisibility(View.VISIBLE);
        } else if (measured && source != null) {
            cpuTempNote.setText(context.getString(R.string.pocketpc_status_cpu_temp_source, source));
            cpuTempNote.setVisibility(View.VISIBLE);
        } else {
            cpuTempNote.setVisibility(View.GONE);
        }

        Double used = number(s, "ramUsedMb");
        Double total = number(s, "ramTotalMb");
        if (used != null && total != null && total > 0) {
            ram.setText(context.getString(R.string.pocketpc_status_ram_value,
                    gigabytes(used), gigabytes(total), (int) Math.round(used * 100 / total)));
        } else {
            ram.setText(waiting());
        }

        Double gpuLoad = number(s, "gpu");
        Double gpuTemp = number(s, "gpuTemp");
        Double gpuMemory = number(s, "gpuMemoryUsedMb");
        Double gpuMemoryTotal = number(s, "gpuMemoryTotalMb");
        if (!measured) {
            gpu.setText(waiting());
            gpuNote.setVisibility(View.GONE);
        } else {
            String memory = gpuMemory == null ? null
                    : gpuMemoryTotal != null && gpuMemoryTotal > 0
                    ? context.getString(R.string.pocketpc_status_gpu_memory_of, gigabytes(gpuMemory), gigabytes(gpuMemoryTotal))
                    : context.getString(R.string.pocketpc_status_gpu_memory, gigabytes(gpuMemory));
            gpu.setText(join(join(percent(gpuLoad), gpuTemp == null ? null : temperature(gpuTemp)), memory));

            String gpuName = text(s, "gpuName");
            String gpuSource = text(s, "gpuSource");
            String where = gpuName == null && gpuSource == null ? null
                    : gpuSource == null ? gpuName
                    : context.getString(R.string.pocketpc_status_gpu_source, gpuName == null ? "GPU" : gpuName, gpuSource);
            String missing = lines(lines(
                    gpuLoad == null ? note(notes, "gpu", R.string.pocketpc_status_label_gpu) : null,
                    gpuMemory == null ? note(notes, "gpuMemory", R.string.pocketpc_status_label_gpu_memory) : null),
                    gpuTemp == null ? note(notes, "gpuTemp", R.string.pocketpc_status_label_gpu_temp) : null);
            String text = missing.isEmpty() ? (where == null ? "" : where) : where == null ? missing : where + "\n" + missing;
            gpuNote.setText(text);
            gpuNote.setVisibility(text.isEmpty() ? View.GONE : View.VISIBLE);
        }

        showObs(s.optJSONObject("obs"));

        if (s.isNull("streamPilot") || !s.has("streamPilot")) {
            streamPilotRow.setVisibility(View.GONE); // the PC can't tell
        } else {
            streamPilotRow.setVisibility(View.VISIBLE);
            streamPilot.setText(s.optBoolean("streamPilot") ? R.string.pocketpc_status_running : R.string.pocketpc_status_not_running);
        }

        note.setText(context.getString(R.string.pocketpc_status_note, s.optInt("sampleSeconds", 2)));

        boolean wasAllowed = peekAllowed;
        peekAllowed = s.optBoolean("peekAllowed");
        peekNote.setText(peekAllowed ? R.string.pocketpc_status_peek_on : R.string.pocketpc_status_peek_off);
        if (wasAllowed && !peekAllowed) {
            clearPeek(); // switched off at the PC: don't keep showing what it allowed before
        }
        refreshEnabled();
    }

    @Override
    public void setEnabled(boolean enabled) {
        this.enabled = enabled;
        if (!enabled) {
            clearPeek();
        }
        refreshEnabled();
    }

    private void refreshEnabled() {
        peek.setEnabled(enabled && peekAllowed && !peekBusy);
    }

    private void showObs(JSONObject state) {
        if (state == null) {
            obsRow.setVisibility(View.GONE); // a PC without OBS support
            obsNote.setVisibility(View.GONE);
            return;
        }
        obsRow.setVisibility(View.VISIBLE);
        int problem = 0;
        String value;
        switch (state.optString("state")) {
            case "connected":
                boolean live = state.optBoolean("streaming");
                boolean recording = state.optBoolean("recording");
                if (live || recording) {
                    value = join(live ? context.getString(R.string.pocketpc_status_obs_live) : null,
                            recording ? context.getString(R.string.pocketpc_status_obs_recording) : null);
                } else {
                    value = context.getString(R.string.pocketpc_status_obs_idle);
                }
                break;
            case "not_running":
                value = context.getString(R.string.pocketpc_status_not_running);
                break;
            case "disabled":
                value = context.getString(R.string.pocketpc_status_obs_unreachable);
                problem = R.string.pocketpc_status_obs_disabled;
                break;
            case "no_password":
                value = context.getString(R.string.pocketpc_status_obs_unreachable);
                problem = R.string.pocketpc_status_obs_no_password;
                break;
            case "auth_failed":
                value = context.getString(R.string.pocketpc_status_obs_unreachable);
                problem = R.string.pocketpc_status_obs_auth_failed;
                break;
            default: // connecting, or stopped just before this phone was counted
                value = context.getString(R.string.pocketpc_status_obs_connecting);
                break;
        }
        obs.setText(value);
        if (problem != 0) {
            obsNote.setText(problem);
            obsNote.setVisibility(View.VISIBLE);
        } else {
            obsNote.setVisibility(View.GONE);
        }
    }

    // ---- Peek ----

    private void takePeek() {
        peekBusy = true;
        final int id = ++peekRequest;
        peek.setText(R.string.pocketpc_status_peek_taking);
        refreshEnabled();

        int width = context.getResources().getDisplayMetrics().widthPixels;
        width = Math.max(MIN_PEEK_WIDTH, Math.min(MAX_PEEK_WIDTH, width));
        JSONObject args;
        try {
            args = new JSONObject().put("maxWidth", width);
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
        requests.request("status.peek", args, new Reply() {
            @Override
            public void onResult(JSONObject result) {
                if (id == peekRequest) {
                    peekDone();
                    showPeek(result);
                }
            }

            @Override
            public void onError(String message) {
                if (id == peekRequest) {
                    peekDone();
                    peekCaption.setText(message);
                    peekCaption.setVisibility(View.VISIBLE);
                }
            }
        });
    }

    private void peekDone() {
        peekBusy = false;
        peek.setText(R.string.pocketpc_status_peek_again);
        refreshEnabled();
    }

    private void showPeek(JSONObject result) {
        Bitmap bitmap = null;
        try {
            byte[] jpeg = Base64.decode(result.optString("image"), Base64.DEFAULT);
            bitmap = BitmapFactory.decodeByteArray(jpeg, 0, jpeg.length);
        } catch (IllegalArgumentException e) {
            // not base64
        }
        if (bitmap == null) {
            peekImage.setVisibility(View.GONE);
            peekCaption.setText(R.string.pocketpc_status_peek_bad_image);
            peekCaption.setVisibility(View.VISIBLE);
            return;
        }
        peekImage.setImageBitmap(bitmap);
        peekImage.setVisibility(View.VISIBLE);
        peekCaption.setText(context.getString(R.string.pocketpc_status_peek_taken, time(result.optString("at"))));
        peekCaption.setVisibility(View.VISIBLE);
    }

    /** Hides the picture and forgets it; an answer still on its way is ignored. */
    private void clearPeek() {
        peekRequest++;
        if (peekBusy) {
            peekBusy = false;
            peek.setText(R.string.pocketpc_status_peek);
        }
        peekImage.setImageBitmap(null);
        peekImage.setVisibility(View.GONE);
        peekCaption.setVisibility(View.GONE);
    }

    // ---- Formatting ----

    private String waiting() {
        return context.getString(R.string.pocketpc_status_waiting);
    }

    private String percent(Double value) {
        return value == null
                ? context.getString(R.string.pocketpc_status_na)
                : context.getString(R.string.pocketpc_status_percent, (int) Math.round(value));
    }

    private String temperature(double value) {
        return context.getString(R.string.pocketpc_status_temperature, (int) Math.round(value));
    }

    private static String gigabytes(double megabytes) {
        return String.format(Locale.getDefault(), "%.1f", megabytes / 1024.0);
    }

    /** a and b on two lines, or whichever of the two isn't null ("" when both are). */
    private static String lines(String a, String b) {
        if (a == null || a.isEmpty()) {
            return b == null ? "" : b;
        }
        return b == null || b.isEmpty() ? a : a + '\n' + b;
    }

    /** "a · b", or whichever of the two isn't null. */
    private static String join(String a, String b) {
        if (a == null) {
            return b == null ? "" : b;
        }
        return b == null ? a : a + " · " + b;
    }

    /**
     * "CPU temperature needs setup: reason What to do: fix" for a reading the PC says it can't give; null when the PC
     * sent no note for it (an older PocketPC on the PC).
     */
    private String note(JSONObject notes, String key, int label) {
        JSONObject n = notes == null ? null : notes.optJSONObject(key);
        if (n == null) {
            return null;
        }
        String reason = text(n, "reason");
        String fix = text(n, "fix");
        String what = context.getString(label);
        String line = "needs_setup".equals(n.optString("state"))
                ? context.getString(R.string.pocketpc_status_needs_setup, what, reason == null ? "" : reason)
                : context.getString(R.string.pocketpc_status_unavailable, what, reason == null ? "" : reason);
        return fix == null ? line : line + " " + context.getString(R.string.pocketpc_status_fix, fix);
    }

    private static Double number(JSONObject o, String key) {
        if (!o.has(key) || o.isNull(key)) {
            return null;
        }
        double value = o.optDouble(key, Double.NaN);
        return Double.isNaN(value) ? null : value;
    }

    private static String text(JSONObject o, String key) {
        return !o.has(key) || o.isNull(key) ? null : o.optString(key, null);
    }

    /** "20:31:05" from the PC's ISO-8601 time (with its UTC offset); the raw text if it can't be read. */
    private static String time(String iso) {
        try {
            String trimmed = iso.replaceFirst("(\\d{2}:\\d{2}:\\d{2})(\\.\\d+)?", "$1");
            Date date = new SimpleDateFormat("yyyy-MM-dd'T'HH:mm:ssXXX", Locale.US).parse(trimmed);
            return DateFormat.getTimeInstance(DateFormat.MEDIUM).format(date);
        } catch (ParseException | IllegalArgumentException e) {
            return iso;
        }
    }

    private LinearLayout row(int label, TextView value, int labelWidth) {
        LinearLayout row = new LinearLayout(context);
        row.setOrientation(LinearLayout.HORIZONTAL);
        TextView name = new TextView(context);
        name.setText(label);
        name.setTypeface(Typeface.DEFAULT_BOLD);
        row.addView(name, new LinearLayout.LayoutParams(labelWidth, LinearLayout.LayoutParams.WRAP_CONTENT));
        row.addView(value, new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1));
        return row;
    }

    private TextView small() {
        TextView view = new TextView(context);
        view.setTextAppearance(android.R.style.TextAppearance_Small);
        return view;
    }
}
