package com.pocketpc.core;

import java.security.GeneralSecurityException;
import java.security.KeyPair;
import java.security.KeyPairGenerator;
import java.security.Signature;
import java.security.spec.ECGenParameterSpec;

/**
 * A software passkey, like the one the phone keeps in its secure hardware (Android Keystore, unlocked by the
 * fingerprint prompt): ECDSA P-256, SHA256withECDSA.
 */
final class TestPasskey implements Passkey.Signer {
    private final KeyPair pair;

    TestPasskey() throws GeneralSecurityException {
        KeyPairGenerator generator = KeyPairGenerator.getInstance("EC");
        generator.initialize(new ECGenParameterSpec("secp256r1"));
        pair = generator.generateKeyPair();
    }

    @Override
    public String publicKey() {
        return Base64Codec.encode(pair.getPublic().getEncoded());
    }

    @Override
    public byte[] sign(byte[] data) throws GeneralSecurityException {
        Signature signature = Signature.getInstance("SHA256withECDSA");
        signature.initSign(pair.getPrivate());
        signature.update(data);
        return signature.sign();
    }

    /** Pairs with the test host's code and registers a passkey: what the app does right after pairing. */
    static CompanionClient.PairResult pairAndRegister(CompanionClient client, PairingUri uri, String name, TestPasskey passkey)
            throws Exception {
        CompanionClient.PairResult result = client.pair(uri.code, name, null);
        client.registerPasskey(result.deviceId, passkey);
        return result;
    }

    /** Pairs and registers a new passkey. */
    static CompanionClient.PairResult pairAndRegister(CompanionClient client, PairingUri uri, String name) throws Exception {
        return pairAndRegister(client, uri, name, new TestPasskey());
    }
}
