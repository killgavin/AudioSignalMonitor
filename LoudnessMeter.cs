namespace AudioSignalMonitor;

/// <summary>
/// BS.1770 近似整合響度測量（單聲道）：K-weighting 濾波加上
/// 400ms block、100ms hop 的 absolute／relative gating，
/// 讓說話停頓不至於把麥克風的平均響度大幅拉低。
/// 純邏輯、不依賴 WinForms，方便以合成訊號驗證。
/// 兩台裝置使用相同濾波器時，相對差異（LU）比絕對值更可靠。
/// </summary>
internal sealed class LoudnessMeter
{
    /// <summary>整合響度至少需要的 gated block 數（約 2 秒有聲內容）。</summary>
    public const int MinimumGatedBlocks = 20;

    private const double LoudnessOffset = -0.691;
    private const double AbsoluteGateLufs = -70.0;
    private const double RelativeGateLu = -10.0;

    private readonly int sampleRate;
    private readonly int blockSize;
    private readonly int hopSize;
    private readonly object gate = new();

    // K-weighting 兩級 biquad 係數（依取樣率計算）。
    private readonly double shelfB0, shelfB1, shelfB2, shelfA1, shelfA2;
    private readonly double rlbB0, rlbB1, rlbB2, rlbA1, rlbA2;

    private double shelfX1, shelfX2, shelfY1, shelfY2;
    private double rlbX1, rlbX2, rlbY1, rlbY2;

    // 最近 400ms 的 K-weighted 平方樣本環狀緩衝，用來產生重疊 block。
    private readonly double[] ring;
    private int ringIndex;
    private double ringSumSquares;
    private long totalSamples;
    private int samplesSinceBlock;

    private readonly List<double> blockMeanSquares = new();
    private double peakHoldLinear;

    public LoudnessMeter(int sampleRate)
    {
        this.sampleRate = sampleRate;
        blockSize = (int)Math.Round(sampleRate * 0.4);
        hopSize = (int)Math.Round(sampleRate * 0.1);
        ring = new double[blockSize];

        // Stage 1：pre-filter（high shelf），參數出自 BS.1770。
        (shelfB0, shelfB1, shelfB2, shelfA1, shelfA2) = HighShelfCoefficients(sampleRate);
        // Stage 2：RLB 高通。
        (rlbB0, rlbB1, rlbB2, rlbA1, rlbA2) = RlbCoefficients(sampleRate);
    }

    /// <summary>測量期間的最高峰值（dBFS）；尚無樣本時為負無限大。</summary>
    public double PeakHoldDbfs
    {
        get
        {
            lock (gate)
            {
                return peakHoldLinear > 0
                    ? 20.0 * Math.Log10(peakHoldLinear)
                    : double.NegativeInfinity;
            }
        }
    }

    /// <summary>最近一個 400ms block 的 momentary 響度（LUFS）；尚無 block 時為 null。</summary>
    public double? MomentaryLoudness
    {
        get
        {
            lock (gate)
            {
                if (blockMeanSquares.Count == 0)
                {
                    return null;
                }

                return MeanSquareToLufs(blockMeanSquares[^1]);
            }
        }
    }

    /// <summary>
    /// gating 後的整合響度（LUFS）。有聲樣本不足
    /// （gated block 少於 <see cref="MinimumGatedBlocks"/>）時回傳 null，
    /// 避免用太短的片段給出誤導數字。
    /// </summary>
    public double? IntegratedLoudness
    {
        get
        {
            lock (gate)
            {
                return ComputeIntegratedLoudness(out _);
            }
        }
    }

    /// <summary>gating 後保留的 block 數，可換算約略有聲秒數。</summary>
    public int GatedBlockCount
    {
        get
        {
            lock (gate)
            {
                ComputeIntegratedLoudness(out int gatedBlocks);
                return gatedBlocks;
            }
        }
    }

    /// <summary>加入 16-bit PCM 樣本（錄音回呼路徑）。</summary>
    public void AddSamples(ReadOnlySpan<short> samples)
    {
        lock (gate)
        {
            foreach (short sample in samples)
            {
                AddSampleLocked(sample / 32768.0);
            }
        }
    }

    /// <summary>加入正規化 float 樣本（-1.0～1.0），供測試與其他來源使用。</summary>
    public void AddSamples(ReadOnlySpan<float> samples)
    {
        lock (gate)
        {
            foreach (float sample in samples)
            {
                AddSampleLocked(sample);
            }
        }
    }

    /// <summary>清除所有測量累積、濾波器狀態與 peak hold。</summary>
    public void Reset()
    {
        lock (gate)
        {
            shelfX1 = shelfX2 = shelfY1 = shelfY2 = 0;
            rlbX1 = rlbX2 = rlbY1 = rlbY2 = 0;
            Array.Clear(ring);
            ringIndex = 0;
            ringSumSquares = 0;
            totalSamples = 0;
            samplesSinceBlock = 0;
            blockMeanSquares.Clear();
            peakHoldLinear = 0;
        }
    }

    private void AddSampleLocked(double sample)
    {
        double abs = Math.Abs(sample);
        if (abs > peakHoldLinear)
        {
            peakHoldLinear = abs;
        }

        double filtered = Biquad(sample, shelfB0, shelfB1, shelfB2, shelfA1, shelfA2,
            ref shelfX1, ref shelfX2, ref shelfY1, ref shelfY2);
        filtered = Biquad(filtered, rlbB0, rlbB1, rlbB2, rlbA1, rlbA2,
            ref rlbX1, ref rlbX2, ref rlbY1, ref rlbY2);

        double square = filtered * filtered;
        ringSumSquares += square - ring[ringIndex];
        ring[ringIndex] = square;
        ringIndex++;
        if (ringIndex >= ring.Length)
        {
            ringIndex = 0;
        }

        totalSamples++;
        samplesSinceBlock++;

        if (totalSamples >= blockSize && samplesSinceBlock >= hopSize)
        {
            // 環狀加減長時間累積可能有微小浮點誤差，避免負的 mean-square。
            blockMeanSquares.Add(Math.Max(0.0, ringSumSquares / blockSize));
            samplesSinceBlock = 0;
        }
    }

    private double? ComputeIntegratedLoudness(out int gatedBlocks)
    {
        gatedBlocks = 0;

        if (blockMeanSquares.Count == 0)
        {
            return null;
        }

        // Absolute gate：先排除 -70 LUFS 以下的近乎靜音 block。
        double absoluteThreshold = LufsToMeanSquare(AbsoluteGateLufs);
        double sum = 0;
        int count = 0;
        foreach (double meanSquare in blockMeanSquares)
        {
            if (meanSquare > absoluteThreshold)
            {
                sum += meanSquare;
                count++;
            }
        }

        if (count == 0)
        {
            return null;
        }

        // Relative gate：再排除比初步整合響度低 10 LU 以上的 block（停頓與底噪）。
        double preliminary = MeanSquareToLufs(sum / count);
        double relativeThreshold = LufsToMeanSquare(preliminary + RelativeGateLu);

        sum = 0;
        count = 0;
        foreach (double meanSquare in blockMeanSquares)
        {
            if (meanSquare > absoluteThreshold && meanSquare > relativeThreshold)
            {
                sum += meanSquare;
                count++;
            }
        }

        gatedBlocks = count;
        if (count < MinimumGatedBlocks)
        {
            return null;
        }

        return MeanSquareToLufs(sum / count);
    }

    private static double MeanSquareToLufs(double meanSquare)
    {
        return LoudnessOffset + 10.0 * Math.Log10(meanSquare);
    }

    private static double LufsToMeanSquare(double lufs)
    {
        return Math.Pow(10.0, (lufs - LoudnessOffset) / 10.0);
    }

    private static double Biquad(
        double x, double b0, double b1, double b2, double a1, double a2,
        ref double x1, ref double x2, ref double y1, ref double y2)
    {
        double y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
        x2 = x1;
        x1 = x;
        y2 = y1;
        y1 = y;
        return y;
    }

    private static (double B0, double B1, double B2, double A1, double A2)
        HighShelfCoefficients(int sampleRate)
    {
        const double f0 = 1681.974450955533;
        const double gainDb = 3.999843853973347;
        const double q = 0.7071752369554196;

        double k = Math.Tan(Math.PI * f0 / sampleRate);
        double vh = Math.Pow(10.0, gainDb / 20.0);
        double vb = Math.Pow(vh, 0.4996667741545416);
        double a0 = 1.0 + k / q + k * k;

        double b0 = (vh + vb * k / q + k * k) / a0;
        double b1 = 2.0 * (k * k - vh) / a0;
        double b2 = (vh - vb * k / q + k * k) / a0;
        double a1 = 2.0 * (k * k - 1.0) / a0;
        double a2 = (1.0 - k / q + k * k) / a0;
        return (b0, b1, b2, a1, a2);
    }

    private static (double B0, double B1, double B2, double A1, double A2)
        RlbCoefficients(int sampleRate)
    {
        const double f0 = 38.13547087602444;
        const double q = 0.5003270373238773;

        double k = Math.Tan(Math.PI * f0 / sampleRate);
        double a0 = 1.0 + k / q + k * k;

        double a1 = 2.0 * (k * k - 1.0) / a0;
        double a2 = (1.0 - k / q + k * k) / a0;
        return (1.0, -2.0, 1.0, a1, a2);
    }
}
