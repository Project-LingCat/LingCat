using LingCat.Protocol.V1;

namespace LingCat.ClientProtocol;

public static class UserApi
{
    public static async Task<UserLoginResponse> LoginAsync(SendRpcAsync send, UserLoginRequest login,
        CancellationToken cancellationToken = default)
    {
        var result = await ClientRpc.RequestAsync(send, new PackageRequest { UserLogin = login },
            reply => reply.UserLogin, cancellationToken).ConfigureAwait(false);
        if (!Guid.TryParse(login.UserId, out var expected) || !Guid.TryParse(result.UserId, out var actual) || expected != actual)
            throw new InvalidDataException("Unexpected login identity.");
        return result;
    }
}
