package io.github.moonleeeaf.lingcat.prototype;

import android.app.Activity;
import android.os.Bundle;
import android.text.InputType;
import android.util.Log;
import android.widget.LinearLayout;
import android.widget.EditText;
import com.google.android.material.dialog.MaterialAlertDialogBuilder;
import com.google.android.material.textfield.TextInputEditText;
import com.google.android.material.textfield.TextInputLayout;
import org.json.JSONObject;

import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.function.Supplier;

import lingcat.ChatApi;
import lingcat.LingCatClientManager;
import lingcat.UserApi;
import lingcat.v1.RpcV1;
import trikita.anvil.Anvil;
import trikita.anvil.RenderableView;

import static trikita.anvil.DSL.*;

public final class MainActivity extends Activity {
    // Serializes teardown and connection attempts even across Activity recreation.
    private static final ScheduledExecutorService worker = Executors.newSingleThreadScheduledExecutor();
    private final LingCatClientManager session = new LingCatClientManager(worker);
    private long eventGeneration;
    private boolean refreshingChats;
    private boolean refreshAgain;
    private AccountStore store;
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
        boolean catchUpRequested;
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
                        button(() -> {
                            text("Add server and sign in");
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
        runAccountWork(() -> new Screen(store.list(), null, Collections.emptyList(), "Choose or add an account."));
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
        if (busy || active == null || conversation != page) return;
        if (page.loading) {
            page.catchUpRequested |= catchUp;
            return;
        }
        page.catchUpRequested = false;
        long generation = eventGeneration;
        long after = page.timeline.cursor();
        page.loading = true;
        worker.execute(() -> {
            try {
                var batch = ChatApi.getChatMessages(session, page.id, after);
                runOnUiThread(() -> {
                    if (!isCurrent(page, generation)) return;
                    page.loading = false;
                    boolean keepSyncing = catchUp || page.catchUpRequested;
                    boolean runAgain = page.catchUpRequested;
                    page.catchUpRequested = false;
                    try {
                        page.timeline.mergePage(after, batch);
                        page.more = batch.getHasMore();
                        if (runAgain || (page.timeline.cursor() > after && (page.timeline.hasGap() || (keepSyncing && page.more))))
                            loadHistory(page, keepSyncing);
                    } catch (java.io.IOException ex) { page.notice = ex.getMessage(); }
                    Anvil.render();
                });
            } catch (Exception ex) {
                runOnUiThread(() -> {
                    if (!isCurrent(page, generation)) return;
                    page.loading = false;
                    if (page.catchUpRequested) loadHistory(page, true);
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
                var message = ChatApi.sendChatMessage(session, page.id, pending.id(), pending.text());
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

    private LinearLayout dialogFields() {
        var fields = new LinearLayout(this);
        fields.setOrientation(LinearLayout.VERTICAL);
        int inset = Math.round(24 * getResources().getDisplayMetrics().density);
        fields.setPadding(inset, inset / 2, inset, 0);
        return fields;
    }

    private EditText addField(LinearLayout fields, String label, int inputType) {
        var wrapper = new TextInputLayout(this);
        wrapper.setHint(label);
        var field = new TextInputEditText(wrapper.getContext());
        field.setSingleLine(true);
        field.setInputType(InputType.TYPE_CLASS_TEXT | inputType);
        field.setSaveEnabled(false);
        wrapper.addView(field, new LinearLayout.LayoutParams(MATCH, WRAP));
        fields.addView(wrapper, new LinearLayout.LayoutParams(MATCH, WRAP));
        return field;
    }

    private record Candidate(String address, String deployment, String publicKey, String fingerprint) { }

    private void addAccount() {
        if (busy) return;
        var fields = dialogFields();
        var address = addField(fields, "http(s)://server[/lingcat/]", InputType.TYPE_TEXT_VARIATION_URI);
        new MaterialAlertDialogBuilder(this).setTitle("Add server").setView(fields)
            .setNegativeButton("Cancel", null).setPositiveButton("Discover", (dialog, button) -> {
                String input = address.getText().toString().trim();
                busy = true;
                status = "Discovering server…";
                Anvil.render();
                worker.execute(() -> {
                    try {
                        String url = AccountStore.normalizeAddress(input);
                        var result = new JSONObject(LingCatClientManager.discoverServer(url));
                        String deployment = AccountStore.normalizeAddress(result.getString("address"));
                        String pin = result.getString("publicKey");
                        store.verifyServerPin(url, pin);
                        store.verifyServerPin(deployment, pin);
                        var candidate = new Candidate(url, deployment, pin, result.getString("fingerprint"));
                        runOnUiThread(() -> {
                            if (isDestroyed()) return;
                            busy = false;
                            status = "Confirm the server fingerprint to continue.";
                            Anvil.render();
                            confirmServer(candidate);
                        });
                    } catch (Exception | LinkageError ex) {
                        runOnUiThread(() -> {
                            if (isDestroyed()) return;
                            busy = false;
                            status = ex instanceof IllegalArgumentException ? ex.getMessage() : "Could not discover LingCat at this address.";
                            Anvil.render();
                        });
                    }
                });
            }).show();
    }

    private void confirmServer(Candidate candidate) {
        new MaterialAlertDialogBuilder(this).setTitle("Verify server fingerprint")
            .setMessage(candidate.deployment() + "\n\nSHA-256\n" + candidate.fingerprint()
                + "\n\nCompare this fingerprint with the one provided by your server administrator through a trusted channel.")
            .setNegativeButton("Cancel", null).setPositiveButton("Trust and continue", (dialog, button) -> signIn(candidate)).show();
    }

    private void signIn(Candidate candidate) {
        var fields = dialogFields();
        var user = addField(fields, "User UUID", InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD);
        var key = addField(fields, "Login Key (Base64)", InputType.TYPE_TEXT_VARIATION_PASSWORD);
        var dialog = new MaterialAlertDialogBuilder(this).setTitle("Sign in").setView(fields)
            .setNegativeButton("Cancel", null).setPositiveButton("Sign in", null).create();
        dialog.setOnDismissListener(ignored -> key.getText().clear());
        dialog.show();
        dialog.getButton(android.content.DialogInterface.BUTTON_POSITIVE).setOnClickListener(button -> {
            try {
                var account = AccountStore.Account.create(candidate.deployment(), user.getText().toString().trim(), candidate.publicKey());
                byte[] secret = AccountStore.decodeKey(key.getText().toString());
                dialog.dismiss();
                activate(account, secret, null, candidate);
                Anvil.render();
            } catch (Exception ex) {
                key.setError("Enter a valid user UUID and login key.");
            }
        });
    }

    private void activate(AccountStore.Account account, byte[] newKey) {
        activate(account, newKey, null);
    }

    private void activate(AccountStore.Account account, byte[] newKey, ChatScreen resume) {
        activate(account, newKey, resume, null);
    }

    private void activate(AccountStore.Account account, byte[] newKey, ChatScreen resume, Candidate candidate) {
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
                if (candidate == null) session.connect(clientAccount(account), secret);
                else {
                    store.verifyServerPin(candidate.address(), candidate.publicKey());
                    session.openVerifiedHttpSession(clientAccount(account));
                    store.rememberServer(candidate.address(), candidate.deployment(), candidate.publicKey());
                    UserApi.login(session, account.userId(), secret);
                }
                if (newKey != null) store.save(account, secret);
                var saved = store.list();
                try {
                    var rows = ChatApi.getMyChats(session);
                    return new Screen(saved, account, rows, "Chats: " + rows.size() + " · Connecting live…");
                } catch (Exception ex) {
                    session.close();
                    return new Screen(saved, null, Collections.emptyList(), "Could not load chats. Select the account to retry.");
                }
            } finally {
                if (secret != null) Arrays.fill(secret, (byte) 0);
            }
        }, resume);
    }

    private void chooseAccountToForget() {
        var choices = accounts;
        var labels = choices.stream().map(account -> account.userId() + "\n" + account.address()).toArray(String[]::new);
        new MaterialAlertDialogBuilder(this).setTitle("Forget saved account").setItems(labels, (dialog, index) -> {
            if (busy || isDestroyed()) return;
            runAccountWork(() -> {
                session.close();
                store.remove(choices.get(index));
                return new Screen(store.list(), null, Collections.emptyList(), "Account removed from this device.");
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
        refreshingChats = false;
        refreshAgain = false;
        active = null;
        conversation = resume;
        if (resume != null) {
            resume.loading = false;
            resume.catchUpRequested = false;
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
                result = new Screen(previous, null, Collections.emptyList(), reason);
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
                if (ready.active() != null) subscribe(ready.active(), generation);
                if (conversation != null && active != null) loadHistory(conversation, true);
                Anvil.render();
            });
        });
    }

    private record Screen(List<AccountStore.Account> accounts, AccountStore.Account active,
        List<RpcV1.MyChatInfo> chats, String status) { }

    private static LingCatClientManager.Account clientAccount(AccountStore.Account account) {
        return new LingCatClientManager.Account(account.address(), account.userId(), AccountStore.decodeKey(account.publicKey()));
    }

    private void subscribe(AccountStore.Account account, long generation) {
        worker.execute(() -> session.subscribe(clientAccount(account), () -> store.load(account), new LingCatClientManager.WebSocketListener() {
            @Override public void onConnected() {
                runOnUiThread(() -> {
                    if (isDestroyed() || generation != eventGeneration) return;
                    status = "Chats: " + chats.size() + " · Live";
                    syncChats(generation);
                });
            }

            @Override public void onEvent(RpcV1.PackageEvent packet) {
                if (!packet.hasChatMessageCreated() || !packet.getChatMessageCreated().hasMessage()) return;
                var message = packet.getChatMessageCreated().getMessage();
                runOnUiThread(() -> applyEvent(generation, message));
            }

            @Override public void onDisconnected(LingCatClientManager.DisconnectReason reason) {
                runOnUiThread(() -> {
                    if (isDestroyed() || generation != eventGeneration) return;
                    status = "Live connection closed (" + reason + ").";
                    Anvil.render();
                });
            }

            @Override public void onRetryScheduled(long delaySeconds) {
                showConnectionStatus(generation, "Reconnecting in " + delaySeconds + " s…");
            }

            @Override public void onConnectionFailed(long code) {
                showConnectionStatus(generation, switch ((int) code) {
                    case -2, -6 -> "Server identity verification failed. Check the trusted key.";
                    case -5 -> "Live login rejected. Check the account credentials.";
                    default -> "Live connection unavailable (" + code + ").";
                });
            }
        }));
    }

    private void showConnectionStatus(long generation, String value) {
        runOnUiThread(() -> {
            if (isDestroyed() || generation != eventGeneration) return;
            status = value;
            Anvil.render();
        });
    }

    private void syncChats(long generation) {
        if (active == null || generation != eventGeneration) return;
        if (refreshingChats) {
            refreshAgain = true;
            return;
        }
        refreshingChats = true;
        refreshAgain = false;
        worker.execute(() -> {
            try {
                var rows = ChatApi.getMyChats(session);
                runOnUiThread(() -> {
                    if (isDestroyed() || generation != eventGeneration) return;
                    refreshingChats = false;
                    // An event can reach the UI before this snapshot. Keep its newer summary.
                    var current = new java.util.HashMap<String, RpcV1.MyChatInfo>();
                    for (var chat : chats) current.put(chat.getChatId(), chat);
                    for (int i = 0; i < rows.size(); i++) {
                        var old = current.get(rows.get(i).getChatId());
                        if (old != null && old.getLastMessageSequence() > rows.get(i).getLastMessageSequence()) rows.set(i, old);
                    }
                    rows.sort((a, b) -> Long.compare(b.getLastActivityAtUnixMs(), a.getLastActivityAtUnixMs()));
                    chats = rows;
                    if (conversation != null) loadHistory(conversation, true);
                    if (refreshAgain) syncChats(generation);
                    Anvil.render();
                });
            } catch (Exception ex) {
                runOnUiThread(() -> {
                    if (isDestroyed() || generation != eventGeneration) return;
                    refreshingChats = false;
                    status = "Could not sync chats. Try refreshing.";
                    if (refreshAgain) syncChats(generation);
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
        syncChats(generation);
    }

    private static String probeNative() {
        int abi = LingCatClientManager.abiVersion();
        if (abi != 6) return "Unsupported native ABI: " + abi;
        byte[] request = RpcV1.PackageRequest.newBuilder()
            .setGetMyChats(RpcV1.GetMyChatsRequest.newBuilder().setLimit(1))
            .build().toByteArray();
        int code = LingCatClientManager.probe(request);
        return code == 0 ? "JNI ABI 6 · Protobuf Lite → C# · libsodium OK" : "Native probe failed: " + code;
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
        worker.execute(session::shutdown);
        super.onDestroy();
    }
}
