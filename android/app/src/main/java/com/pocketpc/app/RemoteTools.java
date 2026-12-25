package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.os.Handler;
import android.os.Looper;
import android.text.Editable;
import android.text.InputType;
import android.text.TextWatcher;
import android.widget.ArrayAdapter;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.Toast;

import com.limelight.LimeLog;
import com.limelight.R;
import com.pocketpc.core.CompanionClient;
import com.pocketpc.core.CompanionException;
import com.pocketpc.core.LiveText;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.IOException;
import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.LinkedBlockingQueue;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

/**
 * What PocketPC on the PC does for the phone besides input: the clipboard in both directions (only when a button is
 * tapped), the list of open windows, the quick launcher, and the bigger pointer.
 */
final class RemoteTools {

    /** Like {@link QuickControls.Link}, plus the passkey for what shows the PC's content (clipboard, window titles). */
    interface Link extends QuickControls.Link {
        /** The PC wants a fresh passkey unlock first; then {@code retry} (UI thread). */
        void needsFreshUnlock(String risk, Runnable retry);
    }

    /** What to do with the PC's answer (UI thread). */
    private interface Answer {
        void take(JSONObject result);
    }

    /** The PC's limit for one text. */
    private static final int MAX_CLIPBOARD = 15000;

    private final Activity activity;
    private final Link link;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ThreadPoolExecutor worker = new ThreadPoolExecutor(1, 1, 20, TimeUnit.SECONDS, new LinkedBlockingQueue<>(8), r -> {
        Thread thread = new Thread(r, "PocketPC-tools");
        thread.setDaemon(true);
        return thread;
    }, new ThreadPoolExecutor.DiscardPolicy());
    private AlertDialog dialog;

    RemoteTools(Activity activity, Link link) {
        this.activity = activity;
        this.link = link;
        worker.allowCoreThreadTimeOut(true);
    }

    void dismiss() {
        if (dialog != null && dialog.isShowing()) {
            dialog.dismiss();
        }
        dialog = null;
    }

    // ---- Clipboard ----

    /** Phone → PC. */
    void sendClipboard() {
        ClipboardManager clipboard = activity.getSystemService(ClipboardManager.class);
        ClipData clip = clipboard != null ? clipboard.getPrimaryClip() : null;
        CharSequence text = clip != null && clip.getItemCount() > 0 ? clip.getItemAt(0).coerceToText(activity) : null;
        if (text == null || text.length() == 0) {
            toast(R.string.pocketpc_clipboard_phone_empty);
            return;
        }
        String clean = LiveText.clean(text.toString());
        if (clean.length() > MAX_CLIPBOARD) {
            toast(activity.getString(R.string.pocketpc_clipboard_too_long, MAX_CLIPBOARD));
            return;
        }
        run("clipboard.set", args("text", clean), result -> toast(R.string.pocketpc_clipboard_sent));
    }

    /** PC → phone. */
    void fetchClipboard() {
        run("clipboard.get", null, result -> {
            ClipboardManager clipboard = activity.getSystemService(ClipboardManager.class);
            if (clipboard != null) {
                clipboard.setPrimaryClip(ClipData.newPlainText("PC", result.optString("text")));
                toast(result.optBoolean("cut") ? R.string.pocketpc_clipboard_received_cut : R.string.pocketpc_clipboard_received);
            }
        });
    }

    // ---- Windows ----

    void showWindows() {
        run("windows.list", null, result -> {
            JSONArray windows = result.optJSONArray("windows");
            if (windows == null || windows.length() == 0) {
                toast(R.string.pocketpc_windows_none);
                return;
            }
            List<String> labels = new ArrayList<>();
            List<String> ids = new ArrayList<>();
            for (int i = 0; i < windows.length(); i++) {
                JSONObject w = windows.optJSONObject(i);
                String label = w.optString("title") + "\n" + w.optString("appName");
                if (w.optBoolean("inFront")) {
                    label = "● " + label;
                } else if (w.optBoolean("minimized")) {
                    label += " · " + activity.getString(R.string.pocketpc_windows_minimized);
                }
                labels.add(label);
                ids.add(w.optString("id"));
            }
            show(new AlertDialog.Builder(activity)
                    .setTitle(R.string.pocketpc_windows_title)
                    .setItems(labels.toArray(new String[0]), (d, which) -> run("windows.activate", args("id", ids.get(which)), r -> { }))
                    .setNegativeButton(android.R.string.cancel, null));
        });
    }

    // ---- Quick launcher ----

    void showLauncher() {
        run("launcher.list", null, result -> {
            JSONArray items = result.optJSONArray("items");
            List<String> labels = new ArrayList<>();
            List<String> ids = new ArrayList<>();
            for (int i = 0; items != null && i < items.length(); i++) {
                JSONObject item = items.optJSONObject(i);
                String kind = item.optString("kind");
                labels.add(("website".equals(kind) ? "🌐 " : "file".equals(kind) ? "📄 " : "▶ ") + item.optString("name"));
                ids.add(item.optString("id"));
            }
            AlertDialog.Builder builder = new AlertDialog.Builder(activity)
                    .setTitle(R.string.pocketpc_launcher_title)
                    .setPositiveButton(R.string.pocketpc_launcher_add, (d, w) -> askWhatToAdd())
                    .setNegativeButton(android.R.string.cancel, null);
            if (labels.isEmpty()) {
                builder.setMessage(R.string.pocketpc_launcher_empty);
                show(builder);
                return;
            }
            builder.setItems(labels.toArray(new String[0]), (d, which) ->
                    run("launcher.open", args("id", ids.get(which)), r -> toast(activity.getString(R.string.pocketpc_launcher_opened, r.optString("opened")))));
            AlertDialog list = show(builder);
            if (list != null) {
                list.getListView().setOnItemLongClickListener((parent, view, position, id) -> {
                    list.dismiss();
                    show(new AlertDialog.Builder(activity)
                            .setTitle(labels.get(position))
                            .setMessage(R.string.pocketpc_launcher_remove_question)
                            .setPositiveButton(R.string.pocketpc_launcher_remove, (d, w) ->
                                    run("launcher.remove", args("id", ids.get(position)), r -> showLauncher()))
                            .setNegativeButton(android.R.string.cancel, null));
                    return true;
                });
            }
        });
    }

    private void askWhatToAdd() {
        show(new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_launcher_add)
                .setItems(new String[] {
                        activity.getString(R.string.pocketpc_launcher_add_app),
                        activity.getString(R.string.pocketpc_launcher_add_website),
                        activity.getString(R.string.pocketpc_launcher_add_file),
                }, (d, which) -> {
                    if (which == 0) {
                        chooseApp();
                    } else if (which == 1) {
                        askWebsite();
                    } else {
                        show(new AlertDialog.Builder(activity)
                                .setMessage(R.string.pocketpc_launcher_file_help)
                                .setPositiveButton(android.R.string.ok, null));
                    }
                })
                .setNegativeButton(android.R.string.cancel, null));
    }

    private void askWebsite() {
        EditText address = new EditText(activity);
        address.setHint("www.example.com");
        address.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        show(new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_launcher_add_website)
                .setView(address)
                .setPositiveButton(R.string.pocketpc_launcher_add, (d, w) -> pin("website", address.getText().toString().trim()))
                .setNegativeButton(android.R.string.cancel, null));
    }

    /** One of the Start menu's apps, with a box to search them. */
    private void chooseApp() {
        run("launcher.apps", null, result -> {
            JSONArray apps = result.optJSONArray("apps");
            List<AppName> all = new ArrayList<>();
            for (int i = 0; apps != null && i < apps.length(); i++) {
                JSONObject app = apps.optJSONObject(i);
                all.add(new AppName(app.optString("id"), app.optString("name")));
            }
            LinearLayout box = new LinearLayout(activity);
            box.setOrientation(LinearLayout.VERTICAL);
            EditText search = new EditText(activity);
            search.setHint(R.string.pocketpc_launcher_search);
            search.setSingleLine();
            box.addView(search);
            ListView list = new ListView(activity);
            ArrayAdapter<AppName> adapter = new ArrayAdapter<>(activity, android.R.layout.simple_list_item_1, all);
            list.setAdapter(adapter);
            box.addView(list);
            search.addTextChangedListener(new TextWatcher() {
                @Override
                public void beforeTextChanged(CharSequence s, int start, int count, int after) {
                }

                @Override
                public void onTextChanged(CharSequence s, int start, int before, int count) {
                    adapter.getFilter().filter(s);
                }

                @Override
                public void afterTextChanged(Editable s) {
                }
            });
            AlertDialog shown = show(new AlertDialog.Builder(activity)
                    .setTitle(R.string.pocketpc_launcher_add_app)
                    .setView(box)
                    .setNegativeButton(android.R.string.cancel, null));
            list.setOnItemClickListener((parent, view, position, id) -> {
                AppName app = adapter.getItem(position);
                if (shown != null) {
                    shown.dismiss();
                }
                if (app != null) {
                    pin("app", app.id);
                }
            });
        });
    }

    private void pin(String kind, String target) {
        JSONObject args = args("kind", kind);
        try {
            args.put("target", target);
        } catch (JSONException e) {
            return;
        }
        run("launcher.add", args, result -> showLauncher());
    }

    /** An app in the list; the list searches by its words. */
    private static final class AppName {
        final String id;
        final String name;

        AppName(String id, String name) {
            this.id = id;
            this.name = name;
        }

        @Override
        public String toString() {
            return name;
        }
    }

    // ---- Pointer ----

    /** Once connected, and when the setting changes. {@code size}: 0 for Windows' own size. Quiet when it fails. */
    void setPointerSize(int size) {
        JSONObject args = new JSONObject();
        try {
            args.put("size", Math.max(1, size));
        } catch (JSONException e) {
            return;
        }
        execute("pointer.size", args, result -> { }, true);
    }

    // ---- Helpers ----

    private AlertDialog show(AlertDialog.Builder builder) {
        dismiss();
        if (activity.isFinishing()) {
            return null;
        }
        dialog = builder.show();
        return dialog;
    }

    private static JSONObject args(String key, String value) {
        try {
            return new JSONObject().put(key, value);
        } catch (JSONException e) {
            throw new IllegalStateException(e);
        }
    }

    private void run(String action, JSONObject args, Answer answer) {
        execute(action, args, answer, false);
    }

    private void execute(String action, JSONObject args, Answer answer, boolean quiet) {
        final CompanionClient client = link.client();
        final String pcId = link.pcId();
        final String pcName = link.pcName();
        if (client == null || pcId == null) {
            if (!quiet) {
                toast(activity.getString(R.string.pocketpc_quick_not_connected, pcName));
            }
            return;
        }
        worker.execute(() -> {
            Runnable done;
            try {
                Sessions.apply(client, pcId);
                JSONObject reply = client.remoteCommand(action, args);
                JSONObject result = reply != null ? reply : new JSONObject();
                done = () -> answer.take(result);
            } catch (CompanionException e) {
                LimeLog.info("PocketPC: " + action + ": " + e.error);
                if (quiet) {
                    return;
                }
                if (e.needsFreshUnlock()) {
                    done = () -> link.needsFreshUnlock(e.detail, () -> execute(action, args, answer, false));
                } else if (e.needsUnlock() || e.needsPasskey()) {
                    Sessions.forget(pcId);
                    done = link::needsUnlock;
                } else {
                    done = () -> toast(explain(e, pcName));
                }
            } catch (IOException e) {
                LimeLog.info("PocketPC: " + action + ": " + e.getMessage());
                if (quiet) {
                    return;
                }
                done = () -> toast(activity.getString(R.string.pocketpc_quick_unreachable, pcName));
            }
            final Runnable show = done;
            ui.post(() -> {
                if (!activity.isFinishing()) {
                    show.run();
                }
            });
        });
    }

    private String explain(CompanionException e, String pcName) {
        switch (e.error == null ? "" : e.error) {
            case "unknown_action":
                return activity.getString(R.string.pocketpc_tools_update_pc, pcName);
            case "clipboard_empty":
                return activity.getString(R.string.pocketpc_clipboard_pc_empty);
            case "clipboard_not_text":
                return activity.getString(R.string.pocketpc_clipboard_not_text);
            case "clipboard_private":
                return activity.getString(R.string.pocketpc_clipboard_private);
            case "clipboard_busy":
                return activity.getString(R.string.pocketpc_clipboard_busy);
            case "window_gone":
                return activity.getString(R.string.pocketpc_windows_gone);
            case "not_applied":
                return activity.getString(R.string.pocketpc_windows_refused);
            case "not_a_website":
                return activity.getString(R.string.pocketpc_launcher_not_website);
            case "not_found":
                return activity.getString(R.string.pocketpc_launcher_not_found);
            case "launcher_full":
                return activity.getString(R.string.pocketpc_launcher_full);
            case "not_opened":
                return activity.getString(R.string.pocketpc_launcher_not_opened, e.detail != null ? e.detail : "");
            case "local_input":
                return activity.getString(R.string.pocketpc_touchpad_blocked_local);
            case "phone_input_off":
                return activity.getString(R.string.pocketpc_touchpad_blocked_off);
            case "safe_mode":
                return activity.getString(R.string.pocketpc_touchpad_blocked_safe_mode);
            case "rate_limited":
                return activity.getString(R.string.pocketpc_quick_busy);
            default:
                return e.isRemoteNotAllowed() ? activity.getString(R.string.pocketpc_quick_not_allowed)
                        : activity.getString(R.string.pocketpc_quick_failed, e.error);
        }
    }

    private void toast(int text) {
        toast(activity.getString(text));
    }

    private void toast(String text) {
        if (!activity.isFinishing()) {
            Toast.makeText(activity, text, Toast.LENGTH_SHORT).show();
        }
    }
}
