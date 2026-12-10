package io.github.moonleeeaf.lingcat.prototype;

import android.app.Activity;
import android.os.Bundle;
import android.text.InputType;
import android.util.Base64;
import android.util.Log;
import android.widget.LinearLayout;
import android.widget.EditText;

import java.nio.charset.StandardCharsets;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.function.Supplier;

import lingcat.v1.RpcV1;
import trikita.anvil.Anvil;
import trikita.anvil.RenderableView;

import static trikita.anvil.DSL.*;

public final class MainActivity extends Activity {
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private EditText address;
    private EditText pinnedKey;
    private String status = "Ready";
    private boolean busy;

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(new RenderableView(this) {
            @Override public void view() {
                scrollView(() -> {
                    size(MATCH, MATCH);
                    linearLayout(() -> {
                        size(MATCH, WRAP);
                        padding(dip(16));
                        orientation(LinearLayout.VERTICAL);
                        textView(() -> text("LingCat · Android protocol probe"));
                        editText(() -> {
                            size(MATCH, WRAP);
                            hint("http(s)://server[/lingcat/]");
                            inputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
                            init(() -> address = (EditText) Anvil.currentView());
                        });
                        editText(() -> {
                            size(MATCH, WRAP);
                            hint("Trusted Noise public key (Base64)");
                            inputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
                            init(() -> pinnedKey = (EditText) Anvil.currentView());
                        });
                        button(() -> {
                            text("Test JNI and Protobuf Lite");
                            enabled(!busy);
                            onClick(v -> runProbe(MainActivity::probeNative));
                        });
                        button(() -> {
                            text("Verify Noise handshake");
                            enabled(!busy);
                            onClick(v -> {
                                String url = address.getText().toString().trim();
                                String key = pinnedKey.getText().toString().trim();
                                runProbe(() -> checkServer(url, key));
                            });
                        });
                        textView(() -> text(status));
                    });
                });
            }
        });
    }

    private static String probeNative() {
        int abi = NativeBridge.abiVersion();
        if (abi != 1) return abi == -1 ? "NativeAOT library missing or unavailable" : "Unsupported native ABI: " + abi;
        byte[] request = RpcV1.PackageRequest.newBuilder()
            .setGetMyChats(RpcV1.GetMyChatsRequest.newBuilder().setLimit(1))
            .build().toByteArray();
        int code = NativeBridge.probe(request);
        return code == 0 ? "JNI ABI 1 · Protobuf Lite → C# · libsodium OK" : "Native probe failed: " + code;
    }

    private static String checkServer(String address, String key) {
        byte[] publicKey = Base64.decode(key, Base64.DEFAULT);
        if (publicKey.length != 32 || address.isEmpty()) return "Enter a server URL and a 32-byte public key";
        int code = NativeBridge.checkServer(address.getBytes(StandardCharsets.UTF_8), publicKey);
        return code == 0 ? "Server identity verified by Noise" : "Noise check failed: " + code;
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
        worker.shutdownNow();
        super.onDestroy();
    }
}
