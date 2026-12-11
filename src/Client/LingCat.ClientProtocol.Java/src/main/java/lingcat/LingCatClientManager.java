package lingcat;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.TimeUnit;
import java.util.logging.Level;
import java.util.logging.Logger;

import lingcat.v1.RpcV1;

// Session commands and connection callbacks run on the serial account worker.
public final class LingCatClientManager implements AutoCloseable {
    public interface WebSocketListener {
        void onConnected();
        void onEvent(RpcV1.PackageEvent event);
        void onDisconnected(DisconnectReason reason);
        void onRetryScheduled(long delaySeconds);
        void onConnectionFailed(long code);
    }

    public enum DisconnectReason { PEER_CLOSED, TRANSPORT_ERROR, LOCAL_CLOSED, READER_BUSY }
    public record Account(String address, String userId, byte[] publicKey) {
        public Account { publicKey = publicKey.clone(); }
        @Override public byte[] publicKey() { return publicKey.clone(); }
    }
    @FunctionalInterface public interface CredentialSource { byte[] load() throws Exception; }

    private final ExecutorService eventReader = Executors.newSingleThreadExecutor();
    private final ScheduledExecutorService worker;
    private long handle;
    private long events;
    private Watch watch;
    private ScheduledFuture<?> retry;
    private int failures;

    private record Watch(Account account, CredentialSource credentials, WebSocketListener listener) { }

    public LingCatClientManager(ScheduledExecutorService worker) { this.worker = worker; }

    public void connect(Account account, byte[] loginKey) throws Exception {
        close();
        connectHttp(account, loginKey);
    }

    public static String discoverServer(String address) throws IOException {
        byte[] result = LingCatNativeBridge.discoverServer(address.getBytes(StandardCharsets.UTF_8));
        if (result == null) throw new IOException("Could not discover LingCat at this address.");
        return new String(result, StandardCharsets.UTF_8);
    }

    public void openVerifiedHttpSession(Account account) throws IOException {
        close();
        openHttp(account);
    }

    private void connectHttp(Account account, byte[] loginKey) throws Exception {
        openHttp(account);
        try {
            UserApi.login(this, account.userId(), loginKey);
        } catch (Exception ex) {
            closeHttp();
            throw ex;
        }
    }

    private void openHttp(Account account) throws IOException {
        handle = LingCatNativeBridge.openHttpSession(account.address().getBytes(StandardCharsets.UTF_8),
            account.publicKey());
        if (handle <= 0) throw new IOException("Could not verify the server or open the encrypted session (" + handle + ").");
    }

    // Only API methods with no side effects should opt into replay after reconnecting.
    RpcV1.PackageResponse requestReadOnly(RpcV1.PackageRequest request) throws Exception {
        try { return request(request); }
        catch (HttpSessionEndedException ex) {
            if (watch == null) throw ex;
            byte[] key = watch.credentials().load();
            try { connectHttp(watch.account(), key); }
            finally { java.util.Arrays.fill(key, (byte) 0); }
            return request(request);
        }
    }

    public void subscribe(Account account, CredentialSource credentials, WebSocketListener listener) {
        stopEvents();
        watch = new Watch(account, credentials, listener);
        attempt(watch);
    }

    private void attempt(Watch target) {
        if (watch != target) return;
        retry = null;
        long result;
        try {
            byte[] key = target.credentials().load();
            try { result = openEvents(target.account(), key); }
            finally { java.util.Arrays.fill(key, (byte) 0); }
        } catch (Exception | LinkageError ex) {
            target.listener().onConnectionFailed(-7);
            return;
        }
        if (result > 0) {
            events = result;
            failures = 0;
            target.listener().onConnected();
            listen(result, target);
        } else if (shouldRetryOpen(result)) scheduleRetry(target);
        else target.listener().onConnectionFailed(result);
    }

    static long retryDelaySeconds(int failures) { return Math.min(30, 1L << Math.min(failures, 5)); }

    static boolean shouldRetryOpen(long result) { return result == -3 || result == -4; }

    private void scheduleRetry(Watch target) {
        long delay = retryDelaySeconds(failures);
        if (failures < 5) failures++;
        retry = worker.schedule(() -> attempt(target), delay, TimeUnit.SECONDS);
        target.listener().onRetryScheduled(delay);
    }

    private long openEvents(Account account, byte[] loginKey) {
        byte[] login = UserApi.loginRequest(account.userId(), loginKey).toByteArray();
        try {
            return LingCatNativeBridge.openWebSocketSession(account.address().getBytes(StandardCharsets.UTF_8),
                account.publicKey(), login);
        } finally { java.util.Arrays.fill(login, (byte) 0); }
    }

    private void listen(long eventHandle, Watch target) {
        eventReader.execute(() -> {
            var reason = DisconnectReason.TRANSPORT_ERROR;
            try {
                while (true) {
                    byte[] frame = LingCatNativeBridge.receiveEvent(eventHandle);
                    if (frame == null || frame.length == 0) break;
                    if (frame[0] == LingCatNativeBridge.EVENT_MESSAGE) {
                        var packet = RpcV1.PackageEvent.parser().parseFrom(frame, 1, frame.length - 1);
                        worker.execute(() -> {
                            if (watch == target && events == eventHandle) target.listener().onEvent(packet);
                        });
                        continue;
                    }
                    reason = switch (frame[0]) {
                        case LingCatNativeBridge.EVENT_PEER_CLOSED -> DisconnectReason.PEER_CLOSED;
                        case LingCatNativeBridge.EVENT_LOCAL_CLOSED -> DisconnectReason.LOCAL_CLOSED;
                        case LingCatNativeBridge.EVENT_READER_BUSY -> DisconnectReason.READER_BUSY;
                        default -> DisconnectReason.TRANSPORT_ERROR;
                    };
                    break;
                }
            } catch (com.google.protobuf.InvalidProtocolBufferException | LinkageError ex) {
                Logger.getLogger(LingCatClientManager.class.getName()).log(Level.WARNING, "Realtime event reader stopped", ex);
            } finally {
                if (reason != DisconnectReason.READER_BUSY) LingCatNativeBridge.closeWebSocketSession(eventHandle);
                var ended = reason;
                worker.execute(() -> {
                    if (watch != target || events != eventHandle) return;
                    events = 0;
                    target.listener().onDisconnected(ended);
                    if (ended == DisconnectReason.PEER_CLOSED || ended == DisconnectReason.TRANSPORT_ERROR)
                        scheduleRetry(target);
                });
            }
        });
    }

    public void shutdown() {
        close();
        eventReader.shutdownNow();
    }

    RpcV1.PackageResponse request(RpcV1.PackageRequest request) throws IOException {
        byte[] bytes = request.toByteArray();
        byte[] reply;
        try { reply = LingCatNativeBridge.sendHttpRequest(handle, bytes); }
        finally { java.util.Arrays.fill(bytes, (byte) 0); }
        if (reply == null) {
            closeHttp();
            throw new HttpSessionEndedException();
        }
        var response = RpcV1.PackageResponse.parseFrom(reply);
        if (response.hasError()) throw new IOException("Server rejected request: " + response.getError().getCode());
        return response;
    }

    @Override public void close() {
        stopEvents();
        closeHttp();
    }

    private void stopEvents() {
        watch = null;
        if (retry != null) retry.cancel(false);
        retry = null;
        failures = 0;
        long eventHandle = events;
        events = 0;
        if (eventHandle > 0) LingCatNativeBridge.closeWebSocketSession(eventHandle);
    }

    private void closeHttp() {
        long current = handle;
        handle = 0;
        if (current > 0) LingCatNativeBridge.closeHttpSession(current);
    }

    private static final class HttpSessionEndedException extends IOException {
        HttpSessionEndedException() { super("Encrypted HTTP session ended."); }
    }

    public static int abiVersion() { return LingCatNativeBridge.abiVersion(); }
    public static int probe(byte[] request) { return LingCatNativeBridge.probe(request); }
    public static long openProbe(byte[] address, byte[] key) { return LingCatNativeBridge.openHttpSession(address, key); }
    public static byte[] sendProbe(long handle, byte[] request) { return LingCatNativeBridge.sendHttpRequest(handle, request); }
    public static void closeProbe(long handle) { LingCatNativeBridge.closeHttpSession(handle); }
}
