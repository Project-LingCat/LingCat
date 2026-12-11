package io.github.moonleeeaf.lingcat.prototype;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;

import org.json.JSONObject;

import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;
import java.util.UUID;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

final class AccountStore {
    private static final String ALIAS = "lingcat.account-credentials.v1";
    private final SharedPreferences preferences;
    private final SharedPreferences pins;

    AccountStore(Context context) {
        preferences = context.getSharedPreferences("accounts", Context.MODE_PRIVATE);
        pins = context.getSharedPreferences("server-pins", Context.MODE_PRIVATE);
    }

    record Account(String address, String userId, String publicKey) {
        String id() { return address + "|" + userId; }

        static Account create(String address, String user, String key) throws Exception {
            var id = UUID.fromString(user);
            if (!id.toString().equalsIgnoreCase(user) || id.equals(new UUID(0, 0)))
                throw new IllegalArgumentException("Enter the account UUID.");
            return new Account(normalizeAddress(address), id.toString(), encode(decodeKey(key)));
        }
    }

    static String normalizeAddress(String address) throws Exception {
        var uri = URI.create(address);
        String scheme = uri.getScheme() == null ? "" : uri.getScheme().toLowerCase(Locale.ROOT);
        if ((!scheme.equals("https") && !scheme.equals("http")) || uri.getHost() == null
            || uri.getRawUserInfo() != null || uri.getRawQuery() != null || uri.getRawFragment() != null)
            throw new IllegalArgumentException("Enter an HTTP(S) server URL.");
        int port = uri.getPort();
        if ((scheme.equals("http") && port == 80) || (scheme.equals("https") && port == 443)) port = -1;
        String path = uri.getRawPath();
        if (!path.endsWith("/")) path += "/";
        var normalized = new URI(scheme, null, uri.getHost().toLowerCase(Locale.ROOT), port, path, null, null);
        return normalized.toASCIIString();
    }

    static byte[] decodeKey(String value) {
        byte[] key = Base64.decode(value, Base64.DEFAULT);
        if (key.length != 32) {
            java.util.Arrays.fill(key, (byte) 0);
            throw new IllegalArgumentException("Keys must be 32 bytes encoded as Base64.");
        }
        return key;
    }

    private static String encode(byte[] data) { return Base64.encodeToString(data, Base64.NO_WRAP); }

    List<Account> list() throws Exception {
        var accounts = new ArrayList<Account>();
        for (var entry : preferences.getAll().entrySet()) {
            var json = new JSONObject((String) entry.getValue());
            var account = new Account(json.getString("address"), json.getString("user"), json.getString("pin"));
            if (!account.id().equals(entry.getKey())) throw new IllegalStateException("Invalid saved account.");
            accounts.add(account);
        }
        accounts.sort(Comparator.comparing(Account::id));
        return accounts;
    }

    void verifyPin(Account candidate) throws Exception {
        verifyServerPin(candidate.address(), candidate.publicKey());
    }

    void verifyServerPin(String address, String publicKey) throws Exception {
        String saved = pins.getString(address, null);
        if (saved != null && !saved.equals(publicKey)) throw new IllegalArgumentException("Server key differs from the saved pin.");
        for (var account : list()) {
            if (account.address().equals(address) && !account.publicKey().equals(publicKey))
                throw new IllegalArgumentException("Server key differs from the saved account pin.");
        }
    }

    void rememberServer(String address, String deployment, String key) throws Exception {
        verifyServerPin(address, key);
        verifyServerPin(deployment, key);
        if (!pins.edit().putString(address, key).putString(deployment, key).commit())
            throw new IllegalStateException("Could not save the server key.");
    }

    void save(Account account, byte[] loginKey) throws Exception {
        var cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, key(true));
        cipher.updateAAD(aad(account));
        var json = new JSONObject().put("address", account.address()).put("user", account.userId())
            .put("pin", account.publicKey()).put("iv", encode(cipher.getIV())).put("secret", encode(cipher.doFinal(loginKey)));
        if (!preferences.edit().putString(account.id(), json.toString()).commit())
            throw new IllegalStateException("Could not save the account.");
    }

    byte[] load(Account account) throws Exception {
        var json = new JSONObject(preferences.getString(account.id(), ""));
        var cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE, key(false), new GCMParameterSpec(128, Base64.decode(json.getString("iv"), Base64.DEFAULT)));
        cipher.updateAAD(aad(account));
        return cipher.doFinal(Base64.decode(json.getString("secret"), Base64.DEFAULT));
    }

    void remove(Account account) {
        if (!preferences.edit().remove(account.id()).commit()) throw new IllegalStateException("Could not remove the account.");
    }

    private static byte[] aad(Account account) {
        return (account.id() + "|" + account.publicKey()).getBytes(StandardCharsets.UTF_8);
    }

    private static synchronized SecretKey key(boolean create) throws Exception {
        var store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        if (store.getKey(ALIAS, null) instanceof SecretKey existing) return existing;
        if (!create) throw new IllegalStateException("The saved credential is no longer available.");
        var generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        generator.init(new KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
            .setKeySize(256).setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build());
        return generator.generateKey();
    }
}
