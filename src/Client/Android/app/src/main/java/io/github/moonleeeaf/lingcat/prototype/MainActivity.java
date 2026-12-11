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
import java.util.UUID;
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
    private ChatScreen conversation;

    private static final class ChatScreen {
        final String id;
        final String title;
        final ChatTimeline timeline;
        EditText input;
        boolean loading;
        boolean sending;
        boolean more;
        String notice = "";
        PendingText pending;

        ChatScreen(String id, String title) {
            this.id = id;
            this.title = title;
            timeline = new ChatTimeline(id);
        }
    }

    private record PendingText(String id, String text) { }

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        store = new AccountStore(this);
        setContentView(new RenderableView(this) {
            @Override public void view() {
                var opened = conversation;
                if (opened != null) {
                    renderChat(opened);
                    return;
                }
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
                        for (var chat : chats) button(() -> {
                            size(MATCH, WRAP);
                            padding(dip(8));
                            String label = chatTitle(chat);
                            text(label + "\n" + chat.getChatId() + " · #" + chat.getLastMessageSequence());
                            enabled(!busy && active != null);
                            onClick(v -> {
                                if (busy || active == null) return;
                                conversation = new ChatScreen(chat.getChatId(), label);
                                loadHistory(conversation, false);
                            });
                        });
                    });
                });
            }
        });
        runAccountWork(() -> new Screen(store.list(), null, Collections.emptyList(), "Choose or add an account.", 0));
    }

    private String chatTitle(RpcV1.MyChatInfo chat) {
        if (chat.hasGroup()) return chat.getGroup().getName();
        if (!chat.hasDirect()) return "Chat";
        String peer = chat.getDirect().getPeerUserId();
        return active != null && peer.equals(active.userId()) ? "Saved messages" : "Direct · " + peer;
    }

    private void renderChat(ChatScreen page) {
        linearLayout(() -> {
            size(MATCH, MATCH);
            padding(dip(12));
            orientation(LinearLayout.VERTICAL);
            button(() -> { text("Back to chats"); onClick(v -> leaveChat()); });
            textView(() -> text(page.title));
            textView(() -> text(page.notice.isEmpty() ? status : page.notice));
            button(() -> {
                text("Reconnect and sync");
                enabled(!busy && !page.sending && active != null);
                onClick(v -> { if (!busy && !page.sending && active != null) activate(active, null, page); });
            });
            button(() -> {
                text(page.loading ? "Loading…" : page.more ? "Load next page" : "Sync history");
                enabled(!busy && !page.loading && active != null);
                onClick(v -> loadHistory(page, false));
            });
            scrollView(() -> {
                size(MATCH, 0);
                weight(1);
                linearLayout(() -> {
                    size(MATCH, WRAP);
                    orientation(LinearLayout.VERTICAL);
                    for (var message : page.timeline.messages()) textView(() -> {
                        size(MATCH, WRAP);
                        padding(dip(6));
                        String sender = active != null && active.userId().equals(message.getSenderId()) ? "You" : message.getSenderId();
                        text("#" + message.getSequence() + " · " + sender + "\n" + message.getText());
                    });
                });
            });
            editText(() -> {
                size(MATCH, WRAP);
                hint("Message");
                enabled(!busy && active != null && page.pending == null);
                init(() -> page.input = (EditText) Anvil.currentView());
            });
            button(() -> {
                text(page.pending == null ? "Send" : "Retry send");
                enabled(!busy && !page.sending && active != null);
                onClick(v -> sendMessage(page));
            });
            if (page.pending != null && !page.sending) button(() -> {
                text("Discard pending message");
                enabled(!busy);
                onClick(v -> {
                    page.pending = null;
                    page.notice = "";
                    page.input.getText().clear();
                });
            });
        });
    }

    private void leaveChat() {
        if (busy) return;
        conversation = null;
        Anvil.render();
    }

    @Override public void onBackPressed() {
        if (conversation != null) leaveChat();
        else super.onBackPressed();
    }

    private boolean isCurrent(ChatScreen page, long generation) {
        return !isDestroyed() && conversation == page && eventGeneration == generation && active != null;
    }

    private void loadHistory(ChatScreen page, boolean catchUp) {
        if (page.loading || busy || active == null || conversation != page) return;
        long generation = eventGeneration;
        long after = page.timeline.cursor();
        page.loading = true;
        worker.execute(() -> {
            try {
                var batch = session.history(page.id, after);
                runOnUiThread(() -> {
                    if (!isCurrent(page, generation)) return;
                    page.loading = false;
                    try {
                        page.timeline.mergePage(after, batch);
                        page.more = batch.getHasMore();
                        if (page.timeline.cursor() > after && (page.timeline.hasGap() || (catchUp && page.more)))
                            loadHistory(page, catchUp);
                    } catch (java.io.IOException ex) { page.notice = ex.getMessage(); }
                    Anvil.render();
                });
            } catch (Exception ex) {
                runOnUiThread(() -> {
                    if (!isCurrent(page, generation)) return;
                    page.loading = false;
                    page.notice = "History could not be loaded. Sync again or reconnect.";
                    Anvil.render();
                });
            }
        });
    }

    private void sendMessage(ChatScreen page) {
        if (busy || active == null || page.sending || conversation != page) return;
        if (page.pending == null) {
            String value = page.input.getText().toString();
            if (value.trim().isEmpty() || value.getBytes(StandardCharsets.UTF_8).length > 1536) {
                page.notice = "Enter a message of up to 1536 UTF-8 bytes.";
                return;
            }
            page.pending = new PendingText(UUID.randomUUID().toString(), value);
        }
        var pending = page.pending;
        page.sending = true;
        page.notice = "Sending…";
        long generation = eventGeneration;
        worker.execute(() -> {
            try {
                var message = session.sendText(page.id, pending.id(), pending.text());
                runOnUiThread(() -> {
                    if (!isDestroyed() && generation == eventGeneration) applyEvent(generation, message);
                    if (!isCurrent(page, generation)) return;
                    page.sending = false;
                    clearPending(page);
                    Anvil.render();
                });
            } catch (Exception ex) {
                runOnUiThread(() -> {
                    if (!isCurrent(page, generation)) return;
                    page.sending = false;
                    if (page.pending != null) page.notice = "Send not confirmed. Retry the same message or reconnect.";
                    Anvil.render();
                });
            }
        });
    }

    private void clearPending(ChatScreen page) {
        page.pending = null;
        page.notice = "";
        page.input.getText().clear();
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
        activate(account, newKey, null);
    }

    private void activate(AccountStore.Account account, byte[] newKey, ChatScreen resume) {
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
        }, resume);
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
        runAccountWork(work, null);
    }

    private void runAccountWork(java.util.concurrent.Callable<Screen> work, ChatScreen resume) {
        busy = true;
        long generation = ++eventGeneration;
        active = null;
        conversation = resume;
        if (resume != null) {
            resume.loading = false;
            resume.notice = "";
        }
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
                if (resume != null && active != null && chats.stream().noneMatch(chat -> chat.getChatId().equals(resume.id)))
                    conversation = null;
                status = ready.status();
                busy = false;
                if (ready.events() > 0) readEvents(ready.events(), generation);
                if (conversation != null && active != null) loadHistory(conversation, true);
                Anvil.render();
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
        var page = conversation;
        if (page != null && page.id.equals(message.getChatId())) {
            page.timeline.merge(message);
            if (page.pending != null && active.userId().equals(message.getSenderId())
                && page.pending.id().equals(message.getClientMessageId())) clearPending(page);
            if (page.timeline.hasGap()) loadHistory(page, true);
            Anvil.render();
        }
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
