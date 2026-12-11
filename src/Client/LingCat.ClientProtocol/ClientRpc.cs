using LingCat.Protocol.V1;

namespace LingCat.ClientProtocol;

public delegate Task<PackageResponse> SendRpcAsync(PackageRequest request, CancellationToken cancellationToken);

public sealed class ClientRpcException(RpcError code) : IOException($"RPC failed: {code}.")
{
    public RpcError Code { get; } = code;
}

internal static class ClientRpc
{
    public static async Task<T> RequestAsync<T>(SendRpcAsync send, PackageRequest request,
        Func<PackageResponse, T?> select, CancellationToken cancellationToken) where T : class
    {
        var response = await send(request, cancellationToken).ConfigureAwait(false);
        if (response.Error is { } error) throw new ClientRpcException(error.Code);
        return select(response) ?? throw new InvalidDataException("Unexpected RPC response.");
    }
}
