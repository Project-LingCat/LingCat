package io.github.moonleeeaf.lingcat.prototype;

final class NativeBridge {
    static { System.loadLibrary("sodium"); System.loadLibrary("lingcat_native"); }

    private NativeBridge() { }

    static native int abiVersion();
    static native int probe(byte[] request);
    static native int checkServer(byte[] address, byte[] pinnedPublicKey);
    static native long openHttpSession(byte[] address, byte[] pinnedPublicKey);
    static native byte[] sendHttpRequest(long handle, byte[] request);
    static native void closeHttpSession(long handle);
    static native long openWebSocketSession(byte[] address, byte[] pinnedPublicKey, byte[] login);
    static native byte[] receiveEvent(long handle);
    static native void closeWebSocketSession(long handle);
}
