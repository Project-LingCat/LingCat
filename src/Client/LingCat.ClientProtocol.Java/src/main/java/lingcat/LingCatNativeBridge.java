package lingcat;

// Its platform-specific libraries are supplied by the host application.
final class LingCatNativeBridge {
    static { System.loadLibrary("sodium"); System.loadLibrary("lingcat_native"); }

    private LingCatNativeBridge() { }

    static native byte[] discoverServer(byte[] address);

    static final int EVENT_MESSAGE = 1;
    static final int EVENT_PEER_CLOSED = 2;
    static final int EVENT_TRANSPORT_ERROR = 3;
    static final int EVENT_LOCAL_CLOSED = 4;
    static final int EVENT_READER_BUSY = 5;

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
