namespace LingCat.AndroidNativeBridge;

internal static unsafe class JniByteArray
{
    // Fixed indices in the JNI function table (jni.h / JNI specification).
    private const int GetArrayLength = 171;
    private const int GetByteArrayRegion = 200;
    private const int NewByteArray = 176;
    private const int SetByteArrayRegion = 208;
    private const int ExceptionCheck = 228;

    public static byte[]? Read(nint env, nint array, int limit)
    {
        if (array == 0) return null;
        var table = *(nint**)env;
        var exceptionCheck = (delegate* unmanaged<nint, byte>)table[ExceptionCheck];
        if (exceptionCheck(env) != 0) return null;
        var length = ((delegate* unmanaged<nint, nint, int>)table[GetArrayLength])(env, array);
        if (length <= 0 || length > limit) return null;

        var bytes = new byte[length];
        fixed (byte* buffer = bytes)
        {
            ((delegate* unmanaged<nint, nint, int, int, byte*, void>)table[GetByteArrayRegion])(env, array, 0, length, buffer);
        }
        return exceptionCheck(env) == 0 ? bytes : null;
    }

    public static nint Write(nint env, byte[] bytes)
    {
        var table = *(nint**)env;
        var array = ((delegate* unmanaged<nint, int, nint>)table[NewByteArray])(env, bytes.Length);
        if (array == 0) return 0;
        fixed (byte* buffer = bytes)
        {
            ((delegate* unmanaged<nint, nint, int, int, byte*, void>)table[SetByteArrayRegion])(env, array, 0, bytes.Length, buffer);
        }
        return ((delegate* unmanaged<nint, byte>)table[ExceptionCheck])(env) == 0 ? array : 0;
    }
}
