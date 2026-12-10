package io.github.moonleeeaf.lingcat.prototype;

import android.app.Activity;
import android.os.Bundle;
import android.text.InputType;
import android.util.Base64;
import android.util.Log;
import android.app.AlertDialog;
import android.widget.LinearLayout;
import android.widget.EditText;

import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.function.Supplier;

import lingcat.v1.RpcV1;
import trikita.anvil.Anvil;
import trikita.anvil.RenderableView;

import static trikita.anvil.DSL.*;

public final class MainActivity extends Activity {
    // Serializes teardown and connection attempts even across Activity recreation.
    private static final ExecutorService worker = Executors.newSingleThreadExecutor();
    private final AccountSession session = new AccountSession();
    private final ExecutorService eventReader = Executors.newSingleThreadExecutor();
    private long eventGeneration;
    private AccountStore store;
    private EditText address;
    private EditText pinnedKey;
    private EditText userId;
    private EditText loginKey;
    private List<AccountStore.Account> accounts = Collections.emptyList();
    private List<RpcV1.MyChatInfo> chats = Collections.emptyList();
    private AccountStore.Account active;
    private String status = "Ready";
    private boolean busy;

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        store = new AccountStore(this);
        setContentView(new RenderableView(this) {
            @Override public void view() {
                scrollView(() -> {
                    size(MATCH, MATCH);
                    linearLayout(() -> {
                        size(MATCH, WRAP);
                        padding(dip(16));
                        orientation(LinearLayout.VERTICAL);
                        textView(() -> text("LingCat · Accounts"));
                        textView(() -> text(active == null ? "No active account" : "Active: " + active.userId()));
                        for (var account : accounts) {
                            button(() -> {
                                text("Switch · " + account.userId() + "\n" + account.address());
                                enabled(!busy);
                                onClick(v -> activate(account, null));
                            });
                        }
                        editText(() -> {
                            size(MATCH, WRAP);
                            hint("http(s)://server[/lingcat/]");
                            inputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
                            init(() -> address = (EditText) Anvil.currentView());
                        });
                        editText(() -> {
                            size(MATCH, WRAP);
                            hint("Trusted Noise public key (Base64)");
                            inputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
                                | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
                            init(() -> pinnedKey = (EditText) Anvil.currentView());
                        });
                        editText(() -> {
                            size(MATCH, WRAP);
                            hint("User UUID");
                            inputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD);
                            init(() -> userId = (EditText) Anvil.currentView());
                        });
                        editText(() -> {
                            size(MATCH, WRAP);
                            hint("Login Key (Base64)");
                            inputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
                            init(() -> {
                                loginKey = (EditText) Anvil.currentView();
                                loginKey.setSaveEnabled(false);
                            });
                        });
                        button(() -> {
                            text("Add and sign in");
                            enabled(!busy);
                            onClick(v -> addAccount());
                        });
                        button(() -> {
                            text("Refresh chats");
                            enabled(!busy && active != null);
                            onClick(v -> {
                                if (active != null) activate(active, null);
                            });
                        });
                        button(() -> {
                            text("Forget saved account");
                            enabled(!busy && !accounts.isEmpty());
                            onClick(v -> chooseAccountToForget());
                        });
                        button(() -> {
                            text("Test JNI and Protobuf Lite");
                            enabled(!busy && active == null);
                            onClick(v -> runProbe(MainActivity::probeNative));
                        });
                        button(() -> {
                            text("Verify Noise handshake");
                            enabled(!busy && active == null);
                            onClick(v -> {
                                String url = address.getText().toString().trim();
                                String key = pinnedKey.getText().toString().trim();
                                runProbe(() -> checkServer(url, key));
                            });
                        });
                        textView(() -> text(status));
                        for (var chat : chats) textView(() -> {
                            size(MATCH, WRAP);
                            padding(dip(8));
                            String label = chat.hasGroup() ? chat.getGroup().getName()
                                : chat.hasDirect() && active != null && chat.getDirect().getPeerUserId().equals(active.userId())
                                    ? "Saved messages" : chat.hasDirect() ? "Direct · " + chat.getDirect().getPeerUserId() : "Chat";
                            text(label + "\n" + chat.getChatId() + " · #" + chat.getLastMessageSequence());
                        });
                    });
                });
            }
        });
        runAccountWork(() -> new Screen(store.list(), null, Collections.emptyList(), "Choose or add an account.", 0));
    }

    private void addAccount() {
        if (busy) return;
        try {
            var account = AccountStore.Account.create(address.getText().toString().trim(), userId.getText().toString().trim(),
                pinnedKey.getText().toString().trim());
            byte[] secret = AccountStore.decodeKey(loginKey.getText().toString());
            loginKey.getText().clear();
            activate(account, secret);
        } catch (Exception ex) {
            loginKey.getText().clear();
            status = "Enter a valid server URL, user UUID, public key and login key.";
        }
    }

    private void activate(AccountStore.Account account, byte[] newKey) {
        if (busy) {
            if (newKey != null) Arrays.fill(newKey, (byte) 0);
            return;
        }
        runAccountWork(() -> {
            byte[] secret = newKey;
            try {
                session.close();
                store.verifyPin(account);
                if (secret == null) secret = store.load(account);
                session.connect(account, secret);
                if (newKey != null) store.save(account, secret);
                var saved = store.list();
                try {
                    long events = session.openEvents(account, secret);
                    var rows = session.chats();
                    return new Screen(saved, account, rows, "Chats: " + rows.size() + (events > 0
                        ? " · Live" : " · Live unavailable (" + events + ")"), events);
                } catch (Exception ex) {
                    session.close();
                    return new Screen(saved, null, Collections.emptyList(), "Could not load chats. Select the account to retry.", 0);
                }
            } finally {
                if (secret != null) Arrays.fill(secret, (byte) 0);
            }
        });
    }

    private void chooseAccountToForget() {
        var choices = accounts;
        var labels = choices.stream().map(account -> account.userId() + "\n" + account.address()).toArray(String[]::new);
        new AlertDialog.Builder(this).setTitle("Forget saved account").setItems(labels, (dialog, index) -> {
            if (busy || isDestroyed()) return;
            runAccountWork(() -> {
                session.close();
                store.remove(choices.get(index));
                return new Screen(store.list(), null, Collections.emptyList(), "Account removed from this device.", 0);
            });
            Anvil.render();
        }).show();
    }

    private void runAccountWork(java.util.concurrent.Callable<Screen> work) {
        busy = true;
        long generation = ++eventGeneration;
        active = null;
        chats = Collections.emptyList();
        status = "Connecting…";
        var previous = accounts;
        worker.execute(() -> {
            Screen result;
            try { result = work.call(); }
            catch (Exception | LinkageError ex) {
                session.close();
                String reason = ex instanceof java.io.IOException || ex instanceof IllegalArgumentException
                    ? ex.getMessage() : "Could not access the account or native library.";
                result = new Screen(previous, null, Collections.emptyList(), reason, 0);
            }
            Screen ready = result;
            runOnUiThread(() -> {
                if (isDestroyed() || generation != eventGeneration) return;
                accounts = ready.accounts();
                active = ready.active();
                chats = ready.chats();
                status = ready.status();
                busy = false;
                Anvil.render();
                if (ready.events() > 0) readEvents(ready.events(), generation);
            });
        });
    }

    private record Screen(List<AccountStore.Account> accounts, AccountStore.Account active,
        List<RpcV1.MyChatInfo> chats, String status, long events) { }

    private void readEvents(long handle, long generation) {
        eventReader.execute(() -> {
            try {
                byte[] data;
                while ((data = NativeBridge.receiveEvent(handle)) != null) {
                    var packet = RpcV1.PackageEvent.parseFrom(data);
                    if (!packet.hasChatMessageCreated() || !packet.getChatMessageCreated().hasMessage()) continue;
                    var message = packet.getChatMessageCreated().getMessage();
                    runOnUiThread(() -> applyEvent(generation, message));
                }
            } catch (com.google.protobuf.InvalidProtocolBufferException | LinkageError ex) {
                Log.w("LingCatPrototype", "Realtime event reader stopped", ex);
            } finally {
                NativeBridge.closeWebSocketSession(handle);
                runOnUiThread(() -> {
                    if (isDestroyed() || generation != eventGeneration) return;
                    status = "Live connection closed. Refresh chats to reconnect.";
                    Anvil.render();
                });
            }
        });
    }

    private void applyEvent(long generation, RpcV1.ChatMessageInfo message) {
        if (isDestroyed() || generation != eventGeneration || active == null) return;
        var updated = new ArrayList<>(chats);
        for (int i = 0; i < updated.size(); i++) {
            var chat = updated.get(i);
            if (!chat.getChatId().equals(message.getChatId())) continue;
            if (message.getSequence() <= chat.getLastMessageSequence()) return;
            updated.set(i, chat.toBuilder().setLastMessageSequence(message.getSequence())
                .setLastActivityAtUnixMs(Math.max(chat.getLastActivityAtUnixMs(), message.getCreatedAtUnixMs())).build());
            updated.sort((a, b) -> Long.compare(b.getLastActivityAtUnixMs(), a.getLastActivityAtUnixMs()));
            chats = updated;
            Anvil.render();
            return;
        }
        status = "New conversation. Refresh chats to discover it.";
        Anvil.render();
    }

    private static String probeNative() {
        int abi = NativeBridge.abiVersion();
        if (abi != 3) return "Unsupported native ABI: " + abi;
        byte[] request = RpcV1.PackageRequest.newBuilder()
            .setGetMyChats(RpcV1.GetMyChatsRequest.newBuilder().setLimit(1))
            .build().toByteArray();
        int code = NativeBridge.probe(request);
        return code == 0 ? "JNI ABI 3 · Protobuf Lite → C# · libsodium OK" : "Native probe failed: " + code;
    }

    private static String checkServer(String address, String key) {
        byte[] publicKey = Base64.decode(key, Base64.DEFAULT);
        if (publicKey.length != 32 || address.isEmpty()) return "Enter a server URL and a 32-byte public key";
        long session = NativeBridge.openHttpSession(address.getBytes(StandardCharsets.UTF_8), publicKey);
        if (session <= 0) return "Noise check failed: " + session;
        byte[] request = RpcV1.PackageRequest.newBuilder()
            .setGetMyChats(RpcV1.GetMyChatsRequest.newBuilder().setLimit(1))
            .build().toByteArray();
        try {
            byte[] response = NativeBridge.sendHttpRequest(session, request);
            if (response == null) return "Noise verified, but encrypted RPC failed";
            var packet = RpcV1.PackageResponse.parseFrom(response);
            if (!packet.hasError() || packet.getError().getCode() != RpcV1.RpcError.RPC_ERROR_UNAUTHENTICATED)
                return "Unexpected response to unauthenticated probe";
        } catch (com.google.protobuf.InvalidProtocolBufferException ex) {
            return "Invalid Protobuf response";
        } finally {
            NativeBridge.closeHttpSession(session);
        }
        return NativeBridge.sendHttpRequest(session, request) == null
            ? "Server identity verified by Noise · encrypted RPC OK"
            : "Closed session unexpectedly accepted a request";
    }

    private void runProbe(Supplier<String> probe) {
        busy = true;
        status = "Running…";
        worker.execute(() -> {
            String result;
            try { result = probe.get(); }
            catch (IllegalArgumentException ex) { result = "Invalid server address or Base64 key"; }
            catch (LinkageError ex) {
                Log.e("LingCatPrototype", "JNI probe failed", ex);
                result = "JNI library could not be loaded: " + ex.getMessage();
            }
            String finalResult = result;
            runOnUiThread(() -> {
                if (isDestroyed()) return;
                status = finalResult;
                busy = false;
                Anvil.render();
            });
        });
    }

    @Override protected void onDestroy() {
        ++eventGeneration;
        worker.execute(session::close);
        eventReader.shutdownNow();
        super.onDestroy();
    }
}
