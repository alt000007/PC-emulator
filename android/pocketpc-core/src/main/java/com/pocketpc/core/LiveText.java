package com.pocketpc.core;

import java.text.Normalizer;

/**
 * Text from the phone to the PC: clean-up before it is sent, and what changed when each letter is sent live from the
 * text box (dictation and autocorrect rewrite words already sent).
 */
public final class LiveText {

    /** What to do on the PC to get from the old text to the new one, with the cursor at the end of it. */
    public static final class Change {
        public final int backspaces;
        public final String insert;

        Change(int backspaces, String insert) {
            this.backspaces = backspaces;
            this.insert = insert;
        }

        public boolean isEmpty() {
            return backspaces == 0 && insert.isEmpty();
        }
    }

    private LiveText() {
    }

    /**
     * Ready to type on the PC: accents as single letters ("e" + "`" becomes "è", which every program takes) and one kind
     * of line end.
     */
    public static String clean(String text) {
        return Normalizer.normalize(text, Normalizer.Form.NFC).replace("\r\n", "\n").replace('\r', '\n');
    }

    public static Change change(String before, String after) {
        int same = 0;
        int limit = Math.min(before.length(), after.length());
        while (same < limit && before.charAt(same) == after.charAt(same)) {
            same++;
        }
        if (same > 0 && Character.isHighSurrogate(before.charAt(same - 1))) {
            same--; // never half an emoji
        }
        return new Change(before.codePointCount(same, before.length()), after.substring(same));
    }
}
