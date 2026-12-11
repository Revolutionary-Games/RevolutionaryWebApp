namespace RevolutionaryWebApp.Shared.Utilities;

/// <summary>
///   Deterministic string hashing. <see cref="string.GetHashCode()"/> is randomized per process, so it must not be
///   used for values that need to stay the same between runs or between the server and the client.
/// </summary>
public static class StableHash
{
    private const ulong FnvOffsetBasis = 14695981039346656037;
    private const ulong FnvPrime = 1099511628211;

    /// <summary>
    ///   64-bit FNV-1a hash of the UTF-16 code units of the text
    /// </summary>
    public static long Hash(string text)
    {
        ulong hash = FnvOffsetBasis;

        foreach (var character in text)
        {
            hash ^= (byte)character;
            hash *= FnvPrime;
            hash ^= (byte)(character >> 8);
            hash *= FnvPrime;
        }

        return unchecked((long)hash);
    }
}
