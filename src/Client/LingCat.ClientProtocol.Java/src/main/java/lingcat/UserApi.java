package lingcat;

import com.google.protobuf.ByteString;

import java.io.IOException;

import lingcat.v1.RpcV1;

/** User RPCs to be called on the client's serial session worker. */
public final class UserApi {
    private UserApi() { }

    public static RpcV1.UserLoginResponse login(LingCatClientManager client, String userId, byte[] loginKey)
        throws IOException {
        var response = client.request(RpcV1.PackageRequest.newBuilder().setUserLogin(loginRequest(userId, loginKey)).build());
        if (!response.hasUserLogin() || !userId.equals(response.getUserLogin().getUserId()))
            throw new IOException("Unexpected login response.");
        return response.getUserLogin();
    }

    static RpcV1.UserLoginRequest loginRequest(String userId, byte[] loginKey) {
        return RpcV1.UserLoginRequest.newBuilder().setUserId(userId).setLoginKey(ByteString.copyFrom(loginKey)).build();
    }
}
