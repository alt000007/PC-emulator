package com.pocketpc.app;

import android.app.Activity;
import android.hardware.biometrics.BiometricManager;
import android.hardware.biometrics.BiometricPrompt;
import android.os.Build;
import android.os.CancellationSignal;

import com.limelight.LimeLog;
import com.limelight.R;

/**
 * The phone's own fingerprint / face / screen lock prompt, as a system dialog over the current screen (Android 9 and
 * newer), so the stream screen can unlock without being covered (covering it ends the stream).
 */
final class UserCheck {
    private UserCheck() {
    }

    interface Callback {
        /** @param error a message to show, or null when the person just cancelled */
        void done(boolean ok, CharSequence error);

        /** Only the screen lock (PIN, pattern, password) can be used here: this phone has no usable fingerprint. */
        void useScreenLock();
    }

    /** Whether the in-place prompt exists on this phone. */
    static boolean available() {
        return Build.VERSION.SDK_INT >= Build.VERSION_CODES.P;
    }

    static void prompt(Activity activity, CharSequence title, CharSequence subtitle, Callback callback) {
        if (!available()) {
            callback.useScreenLock();
            return;
        }
        BiometricPrompt.Builder builder = new BiometricPrompt.Builder(activity).setTitle(title);
        if (subtitle != null) {
            builder.setSubtitle(subtitle);
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            builder.setAllowedAuthenticators(BiometricManager.Authenticators.BIOMETRIC_STRONG
                    | BiometricManager.Authenticators.DEVICE_CREDENTIAL);
        } else if (Build.VERSION.SDK_INT == Build.VERSION_CODES.Q) {
            allowScreenLockOnQ(builder);
        } else {
            builder.setNegativeButton(activity.getString(R.string.pocketpc_unlock_use_screen_lock), activity.getMainExecutor(),
                    (dialog, which) -> callback.useScreenLock());
        }
        try {
            builder.build().authenticate(new CancellationSignal(), activity.getMainExecutor(),
                    new BiometricPrompt.AuthenticationCallback() {
                        @Override
                        public void onAuthenticationSucceeded(BiometricPrompt.AuthenticationResult result) {
                            callback.done(true, null);
                        }

                        @Override
                        public void onAuthenticationError(int errorCode, CharSequence errString) {
                            switch (errorCode) {
                                case BiometricPrompt.BIOMETRIC_ERROR_NEGATIVE_BUTTON:
                                    return; // "Use screen lock": its own listener carries on
                                case BiometricPrompt.BIOMETRIC_ERROR_USER_CANCELED:
                                case BiometricPrompt.BIOMETRIC_ERROR_CANCELED:
                                    callback.done(false, null);
                                    return;
                                case BiometricPrompt.BIOMETRIC_ERROR_HW_NOT_PRESENT:
                                case BiometricPrompt.BIOMETRIC_ERROR_HW_UNAVAILABLE:
                                case BiometricPrompt.BIOMETRIC_ERROR_NO_BIOMETRICS:
                                    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.R) {
                                        callback.useScreenLock(); // no fingerprint on this phone: screen lock
                                        return;
                                    }
                                    callback.done(false, errString);
                                    return;
                                default:
                                    callback.done(false, errString);
                            }
                        }
                    });
        } catch (RuntimeException e) {
            LimeLog.warning("PocketPC: fingerprint prompt failed: " + e);
            callback.useScreenLock();
        }
    }

    @SuppressWarnings("deprecation")
    private static void allowScreenLockOnQ(BiometricPrompt.Builder builder) {
        builder.setDeviceCredentialAllowed(true);
    }
}
