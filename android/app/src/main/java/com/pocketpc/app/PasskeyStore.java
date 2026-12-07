package com.pocketpc.app;

import android.app.KeyguardManager;
import android.content.Context;
import android.os.Build;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyPermanentlyInvalidatedException;
import android.security.keystore.KeyProperties;
import android.security.keystore.UserNotAuthenticatedException;

import com.pocketpc.core.Base64Codec;
import com.pocketpc.core.Passkey;

import java.io.IOException;
import java.security.GeneralSecurityException;
import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.PrivateKey;
import java.security.PublicKey;
import java.security.Signature;
import java.security.cert.Certificate;
import java.security.spec.ECGenParameterSpec;
import java.util.Enumeration;

/**
 * The phone's passkeys, one per paired PC: ECDSA P-256 keys made inside the Android Keystore (secure hardware where
 * the phone has it). The private key never leaves it and can only sign for {@link #AUTH_VALIDITY_SECONDS} seconds after
 * the person unlocked with their fingerprint, face or screen lock. The PC keeps the public key and checks a signature
 * over a one-time challenge before it hands out a session (docs/REMOTE-API.md, "Passkey and sessions").
 * <p>
 * A key is lost for good when the phone's screen lock is removed or the app's data is cleared; the PC then has to
 * reset this phone's passkey (tray menu), never the phone alone.
 */
public final class PasskeyStore {
    private static final String KEYSTORE = "AndroidKeyStore";
    private static final String PREFIX = "pocketpc-passkey-v1-";

    /** How long one unlock lets the app sign (unlock several PCs, open the touchpad) without asking again. */
    public static final int AUTH_VALIDITY_SECONDS = 30;

    private static volatile Boolean anyKeyCache;

    private PasskeyStore() {
    }

    /** The key couldn't sign because nobody unlocked recently: ask for the fingerprint, face or screen lock. */
    public static final class NeedsUserException extends GeneralSecurityException {
        private static final long serialVersionUID = 1L;

        NeedsUserException(Throwable cause) {
            super("The passkey needs the phone's fingerprint, face or screen lock", cause);
        }
    }

    /** The key is gone or unusable (screen lock removed, app data cleared): the PC must reset this phone's passkey. */
    public static final class LostException extends GeneralSecurityException {
        private static final long serialVersionUID = 1L;

        LostException(String message, Throwable cause) {
            super(message, cause);
        }
    }

    /** Whether the phone has a screen lock (PIN, pattern, password; fingerprint and face need one too). */
    public static boolean phoneHasScreenLock(Context context) {
        KeyguardManager keyguard = context.getSystemService(KeyguardManager.class);
        return keyguard != null && keyguard.isDeviceSecure();
    }

    public static boolean hasKey(String pcId) {
        try {
            return keyStore().containsAlias(PREFIX + pcId);
        } catch (GeneralSecurityException | IOException e) {
            return false;
        }
    }

    /** Whether any PC has this phone's passkey: then the app locks itself. */
    public static boolean anyKey() {
        Boolean cached = anyKeyCache;
        if (cached != null) {
            return cached;
        }
        boolean any = false;
        try {
            Enumeration<String> aliases = keyStore().aliases();
            while (aliases.hasMoreElements()) {
                if (aliases.nextElement().startsWith(PREFIX)) {
                    any = true;
                    break;
                }
            }
        } catch (GeneralSecurityException | IOException e) {
            any = false;
        }
        anyKeyCache = any;
        return any;
    }

    /** Makes a new passkey for this PC, replacing an old one (after the PC reset it). Needs a screen lock. */
    public static Passkey.Signer create(String pcId) throws GeneralSecurityException {
        delete(pcId);
        KeyGenParameterSpec.Builder spec = new KeyGenParameterSpec.Builder(PREFIX + pcId, KeyProperties.PURPOSE_SIGN)
                .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                .setDigests(KeyProperties.DIGEST_SHA256)
                .setUserAuthenticationRequired(true);
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            spec.setUserAuthenticationParameters(AUTH_VALIDITY_SECONDS,
                    KeyProperties.AUTH_BIOMETRIC_STRONG | KeyProperties.AUTH_DEVICE_CREDENTIAL);
        } else {
            spec.setUserAuthenticationValidityDurationSeconds(AUTH_VALIDITY_SECONDS);
        }
        KeyPairGenerator generator = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_EC, KEYSTORE);
        generator.initialize(spec.build());
        generator.generateKeyPair();
        anyKeyCache = true;
        return signer(pcId);
    }

    public static void delete(String pcId) {
        try {
            KeyStore store = keyStore();
            if (store.containsAlias(PREFIX + pcId)) {
                store.deleteEntry(PREFIX + pcId);
            }
        } catch (GeneralSecurityException | IOException ignored) {
            // Nothing to delete.
        }
        anyKeyCache = null;
    }

    /**
     * The passkey of this PC as a signer. {@link Passkey.Signer#sign} throws {@link NeedsUserException} when the
     * person must unlock first, {@link LostException} when the key is gone for good.
     */
    public static Passkey.Signer signer(String pcId) throws GeneralSecurityException {
        final String alias = PREFIX + pcId;
        final KeyStore store;
        final Certificate certificate;
        try {
            store = keyStore();
            certificate = store.getCertificate(alias);
        } catch (IOException e) {
            throw new GeneralSecurityException(e);
        }
        if (certificate == null) {
            throw new LostException("This phone has no passkey for this PC", null);
        }
        final PublicKey publicKey = certificate.getPublicKey();
        return new Passkey.Signer() {
            @Override
            public String publicKey() {
                return Base64Codec.encode(publicKey.getEncoded());
            }

            @Override
            public byte[] sign(byte[] data) throws GeneralSecurityException {
                PrivateKey key = (PrivateKey) store.getKey(alias, null);
                if (key == null) {
                    throw new LostException("This phone's passkey for this PC is gone", null);
                }
                try {
                    Signature signature = Signature.getInstance("SHA256withECDSA");
                    signature.initSign(key);
                    signature.update(data);
                    return signature.sign();
                } catch (UserNotAuthenticatedException e) {
                    throw new NeedsUserException(e);
                } catch (KeyPermanentlyInvalidatedException e) {
                    throw new LostException("This phone's passkey stopped working (the screen lock was removed or changed)", e);
                }
            }
        };
    }

    private static KeyStore keyStore() throws GeneralSecurityException, IOException {
        KeyStore store = KeyStore.getInstance(KEYSTORE);
        store.load(null);
        return store;
    }
}
