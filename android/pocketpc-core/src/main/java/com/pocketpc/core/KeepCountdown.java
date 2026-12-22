package com.pocketpc.core;

/**
 * "Keep these settings?" with a countdown, like Windows after a screen resolution change: unless the person confirms
 * within the time, the change is undone. Decides exactly once: kept, or reverted (by the person or by the clock).
 */
public final class KeepCountdown {
    public static final long DEFAULT_MILLIS = 15000;

    public enum Outcome { PENDING, KEPT, REVERTED }

    private final long deadline;
    private Outcome outcome = Outcome.PENDING;

    public KeepCountdown(long nowMillis, long durationMillis) {
        this.deadline = nowMillis + durationMillis;
    }

    /** Whole seconds left, rounded up (15, 14 … 1, then 0). */
    public synchronized int secondsLeft(long nowMillis) {
        if (outcome != Outcome.PENDING) {
            return 0;
        }
        long left = deadline - nowMillis;
        return left <= 0 ? 0 : (int) ((left + 999) / 1000);
    }

    /** The person confirmed. Returns false if it was already decided (e.g. the time ran out first). */
    public synchronized boolean keep() {
        if (outcome != Outcome.PENDING) {
            return false;
        }
        outcome = Outcome.KEPT;
        return true;
    }

    /** The person chose to undo it. Returns false if it was already decided. */
    public synchronized boolean revert() {
        if (outcome != Outcome.PENDING) {
            return false;
        }
        outcome = Outcome.REVERTED;
        return true;
    }

    /** Returns true exactly once: the moment the time runs out without an answer (the caller then undoes it). */
    public synchronized boolean tick(long nowMillis) {
        if (outcome == Outcome.PENDING && nowMillis >= deadline) {
            outcome = Outcome.REVERTED;
            return true;
        }
        return false;
    }

    public synchronized Outcome outcome() {
        return outcome;
    }
}
