// Derived from Better Continents 10 (LGPL-2.1).

using System;

namespace BetterWorlds.Locations.Core;

/// <summary>
/// The legacy subtractive generator behind <c>System.Random(int seed)</c> (Knuth's, as .NET Framework, Mono and .NET 5+ seeded instances all have it), written out so that the pins dealt from a location map are the
/// same on every runtime and in every offline test: Better Continents deals them with <c>new System.Random(0x0BC10)</c> and its golden tests depend on the sequence. Pure.
/// </summary>
internal sealed class NetRandom
{
    private const int MBIG = int.MaxValue;
    private const int MSEED = 161803398;

    private readonly int[] seedArray = new int[56];
    private int inext, inextp;

    public NetRandom(int seed)
    {
        int subtraction = seed == int.MinValue ? int.MaxValue : Math.Abs(seed);
        int mj = MSEED - subtraction;
        seedArray[55] = mj;
        int mk = 1;
        for (int i = 1; i < 55; i++)
        {
            int ii = 21 * i % 55;
            seedArray[ii] = mk;
            mk = mj - mk;
            if (mk < 0) mk += MBIG;
            mj = seedArray[ii];
        }
        for (int k = 1; k < 5; k++)
        {
            for (int i = 1; i < 56; i++)
            {
                seedArray[i] -= seedArray[1 + (i + 30) % 55];
                if (seedArray[i] < 0) seedArray[i] += MBIG;
            }
        }
        inext = 0;
        inextp = 21;
    }

    private int InternalSample()
    {
        int locINext = inext;
        int locINextp = inextp;
        if (++locINext >= 56) locINext = 1;
        if (++locINextp >= 56) locINextp = 1;
        int retVal = seedArray[locINext] - seedArray[locINextp];
        if (retVal == MBIG) retVal--;
        if (retVal < 0) retVal += MBIG;
        seedArray[locINext] = retVal;
        inext = locINext;
        inextp = locINextp;
        return retVal;
    }

    /// <summary><c>Random.Next(maxValue)</c>: 0 up to maxValue - 1 (<c>(int)(Sample() * maxValue)</c>). maxValue must be above 0.</summary>
    public int Next(int maxValue)
    {
        if (maxValue <= 0) throw new ArgumentOutOfRangeException(nameof(maxValue));
        return (int)(InternalSample() * (1.0 / MBIG) * maxValue);
    }
}
