package com.pocketpc.app;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.widget.Toast;

import com.limelight.R;
import com.pocketpc.core.GameLayout;
import com.pocketpc.core.GamePresets;

import org.json.JSONException;

import java.util.ArrayList;
import java.util.List;

/**
 * The 🎮 button's menus: switch layout, opacity, and managing layouts (new, copy, rename, delete, reset, share by
 * copying to the clipboard, import from the clipboard). Nothing here leaves the stream screen: another app (a share
 * sheet) would end the stream. Main thread only.
 */
final class ControlsMenu {

    /** What the menus do on the stream screen. */
    interface Actions {
        boolean isShown();

        String currentLayoutId();

        /** Shows the controls with this layout. */
        void use(String layoutId);

        /** Shows this layout and starts editing it. */
        void edit(String layoutId);

        /** A layout was reset, deleted or replaced: if it is showing, show it again. */
        void layoutChanged(String layoutId);

        float opacity();

        void previewOpacity(float opacity);

        void keepOpacity(float opacity);

        /** The PC said it has no virtual gamepad driver. */
        boolean gamepadMissing();

        void showGamepadHelp();
    }

    private final Activity activity;
    private final ControlsStore store;
    private final Actions actions;

    ControlsMenu(Activity activity, ControlsStore store, Actions actions) {
        this.activity = activity;
        this.store = store;
        this.actions = actions;
    }

    /** Every layout, the current one ticked; picking one shows it at once. */
    void chooseLayout() {
        final List<GameLayout> layouts = store.all();
        final String current = actions.currentLayoutId();
        String[] names = new String[layouts.size()];
        int checked = -1;
        for (int i = 0; i < layouts.size(); i++) {
            names[i] = describe(layouts.get(i));
            if (layouts.get(i).id.equals(current)) {
                checked = i;
            }
        }
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_controls_choose_title)
                .setSingleChoiceItems(names, checked, (dialog, which) -> {
                    dialog.dismiss();
                    GameLayout picked = layouts.get(which);
                    if (picked.gamepad && actions.gamepadMissing()) {
                        actions.showGamepadHelp();
                        return;
                    }
                    actions.use(picked.id);
                })
                .setNeutralButton(R.string.pocketpc_controls_menu_manage, (d, w) -> manage())
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    /** "FPS / 3D", "Gamepad (needs the PC's gamepad driver)", "My layout"... */
    private String describe(GameLayout layout) {
        String name = layout.name;
        if (layout.gamepad) {
            name = activity.getString(R.string.pocketpc_controls_gamepad_suffix, name);
        } else if (GamePresets.isPreset(layout.id) && store.canReset(layout.id)) {
            name = activity.getString(R.string.pocketpc_controls_edited_suffix, name);
        }
        return name;
    }

    /** The whole layout's opacity, following the slider. */
    void askOpacity() {
        ControlsEditor.askOpacity(activity, actions.opacity(), actions::previewOpacity, actions::keepOpacity);
    }

    // ---- Managing layouts ----

    void manage() {
        final List<GameLayout> layouts = store.all();
        final String current = actions.currentLayoutId();
        String[] names = new String[layouts.size()];
        for (int i = 0; i < layouts.size(); i++) {
            String name = describe(layouts.get(i));
            names[i] = layouts.get(i).id.equals(current) ? "✓ " + name : name;
        }
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_controls_manage_title)
                .setItems(names, (d, which) -> layoutActions(layouts.get(which)))
                .setPositiveButton(R.string.pocketpc_controls_new, (d, w) -> newLayout())
                .setNeutralButton(R.string.pocketpc_controls_import, (d, w) -> importLayout())
                .setNegativeButton(R.string.pocketpc_controls_close, null)
                .show();
    }

    private void layoutActions(final GameLayout layout) {
        final List<String> labels = new ArrayList<>();
        final List<Runnable> todo = new ArrayList<>();
        labels.add(activity.getString(R.string.pocketpc_controls_use));
        todo.add(() -> {
            if (layout.gamepad && actions.gamepadMissing()) {
                actions.showGamepadHelp();
            } else {
                actions.use(layout.id);
            }
        });
        labels.add(activity.getString(R.string.pocketpc_controls_edit));
        todo.add(() -> {
            if (layout.gamepad && actions.gamepadMissing()) {
                actions.showGamepadHelp();
            } else {
                actions.edit(layout.id);
            }
        });
        if (!layout.gamepad) {
            labels.add(activity.getString(R.string.pocketpc_controls_duplicate));
            todo.add(() -> ControlsEditor.askName(activity, R.string.pocketpc_controls_duplicate,
                    activity.getString(R.string.pocketpc_controls_copy_name, layout.name), name -> {
                        String id = store.duplicate(layout.id, name);
                        toast(activity.getString(R.string.pocketpc_controls_duplicated, store.getOrDefault(id).name));
                    }));
        }
        if (ControlsStore.isOwn(layout.id)) {
            labels.add(activity.getString(R.string.pocketpc_controls_rename));
            todo.add(() -> ControlsEditor.askName(activity, R.string.pocketpc_controls_rename, layout.name,
                    name -> store.rename(layout.id, name)));
        }
        if (store.canReset(layout.id)) {
            labels.add(activity.getString(R.string.pocketpc_controls_reset));
            todo.add(() -> confirm(R.string.pocketpc_controls_reset_confirm, layout.name, () -> {
                store.reset(layout.id);
                actions.layoutChanged(layout.id);
            }));
        }
        if (!layout.gamepad) {
            labels.add(activity.getString(R.string.pocketpc_controls_export));
            todo.add(() -> exportLayout(layout.id));
        }
        if (ControlsStore.isOwn(layout.id)) {
            labels.add(activity.getString(R.string.pocketpc_controls_delete));
            todo.add(() -> confirm(R.string.pocketpc_controls_delete_confirm, layout.name, () -> {
                store.delete(layout.id);
                actions.layoutChanged(layout.id);
            }));
        }
        new AlertDialog.Builder(activity)
                .setTitle(describe(layout))
                .setItems(labels.toArray(new String[0]), (d, which) -> todo.get(which).run())
                .setNegativeButton(android.R.string.cancel, (d, w) -> manage())
                .show();
    }

    /** A new layout: empty, or a copy of one to start from. */
    private void newLayout() {
        final List<GameLayout> layouts = new ArrayList<>();
        final List<String> names = new ArrayList<>();
        names.add(activity.getString(R.string.pocketpc_controls_new_empty));
        layouts.add(null);
        for (GameLayout layout : store.all()) {
            if (!layout.gamepad) {
                layouts.add(layout);
                names.add(activity.getString(R.string.pocketpc_controls_new_from, layout.name));
            }
        }
        new AlertDialog.Builder(activity)
                .setTitle(R.string.pocketpc_controls_new)
                .setItems(names.toArray(new String[0]), (d, which) -> {
                    final GameLayout from = layouts.get(which);
                    ControlsEditor.askName(activity, R.string.pocketpc_controls_new_name_title,
                            activity.getString(R.string.pocketpc_controls_new_name), name -> {
                                String id = from == null ? store.create(name) : store.duplicate(from.id, name);
                                actions.edit(id);
                            });
                })
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    /** The layout as text on the clipboard: paste it into a message, a note or a file to keep or share it. */
    private void exportLayout(String id) {
        ClipboardManager clipboard = (ClipboardManager) activity.getSystemService(Context.CLIPBOARD_SERVICE);
        if (clipboard == null) {
            return;
        }
        clipboard.setPrimaryClip(ClipData.newPlainText(store.getOrDefault(id).name, store.export(id)));
        toast(activity.getString(R.string.pocketpc_controls_exported));
    }

    /** A layout copied as text (from a message, a note, another phone) becomes a new layout. */
    private void importLayout() {
        ClipboardManager clipboard = (ClipboardManager) activity.getSystemService(Context.CLIPBOARD_SERVICE);
        CharSequence text = null;
        if (clipboard != null && clipboard.hasPrimaryClip() && clipboard.getPrimaryClip() != null
                && clipboard.getPrimaryClip().getItemCount() > 0) {
            text = clipboard.getPrimaryClip().getItemAt(0).coerceToText(activity);
        }
        if (text == null || text.length() == 0) {
            toast(activity.getString(R.string.pocketpc_controls_import_empty));
            return;
        }
        if (text.length() > 200_000) {
            toast(activity.getString(R.string.pocketpc_controls_import_bad));
            return;
        }
        try {
            String id = store.importLayout(text.toString());
            toast(activity.getString(R.string.pocketpc_controls_imported, store.getOrDefault(id).name));
            actions.use(id);
        } catch (JSONException e) {
            toast(activity.getString(R.string.pocketpc_controls_import_bad));
        }
    }

    private void confirm(int message, String name, Runnable yes) {
        new AlertDialog.Builder(activity)
                .setMessage(activity.getString(message, name))
                .setPositiveButton(android.R.string.ok, (d, w) -> yes.run())
                .setNegativeButton(android.R.string.cancel, null)
                .show();
    }

    private void toast(String text) {
        Toast.makeText(activity, text, Toast.LENGTH_LONG).show();
    }
}
