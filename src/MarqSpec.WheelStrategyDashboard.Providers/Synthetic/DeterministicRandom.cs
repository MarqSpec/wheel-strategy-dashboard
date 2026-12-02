namespace MarqSpec.WheelStrategyDashboard.Providers.Synthetic;

/// <summary>
/// Stateless, seed-keyed random numbers (NFR-5): the same seed, key and index give the same draw on every
/// machine and in every order, so any date range of the synthetic market can be generated on its own.
/// </summary>
internal static class DeterministicRandom
{
    public static ulong Key(int seed, string name)
    {
        // FNV-1a: string.GetHashCode is randomised per process.
        var hash = 14695981039346656037UL;
        foreach (var c in name)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        return Mix(Mix((ulong)(uint)seed) ^ hash);
    }

    /// <summary>A uniform draw in [0, 1).</summary>
    public static double Uniform(ulong key, long index, int stream) =>
        (Mix(key ^ Mix(((ulong)index * 0x9E3779B97F4A7C15UL) + (ulong)stream)) >> 11) * (1.0 / (1UL << 53));

    /// <summary>A standard normal draw (Box-Muller).</summary>
    public static double Normal(ulong key, long index, int stream)
    {
        var u1 = Math.Max(Uniform(key, index, stream), double.Epsilon);
        var u2 = Uniform(key, index, stream + 1);
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }

    // SplitMix64's finaliser.
    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }
}
