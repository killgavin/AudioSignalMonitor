using System.Runtime.InteropServices;
using System.Threading;
using NAudio.Wave;

namespace AudioSignalMonitor;

/// <summary>
/// 以 NAudio 同時監測多個輸入裝置，每台裝置各有獨立的擷取、緩衝與波形列。
/// 將音訊擷取與 UI 繪製分離，可避免 UI 卡頓造成音訊回呼延遲或掉樣。
/// </summary>
public partial class Form1 : Form
{
    private const int SampleRate = 44100;
    private const int BitsPerSample = 16;
    private const int Channels = 1;
    private const int RingBufferSamples = 16384;
    private const float MinDbfs = -120f;
    private const float ClippingPeakDbfs = -1.0f;
    private const float TooQuietRmsDbfs = -35.0f;

    private readonly List<DeviceMonitor> devices = new();
    private bool isMonitoring;
    private bool loadingDevices;

    private enum RecordingQuality
    {
        TooQuiet,
        Optimal,
        ClippingRisk
    }

    public Form1()
    {
        InitializeComponent();
    }

    private void Form1_Load(object sender, EventArgs e)
    {
        LoadInputDevices();
    }

    /// <summary>
    /// 視窗關閉時停止所有裝置，避免背景音訊執行緒在 UI 結束後仍持續運作。
    /// </summary>
    private void Form1_FormClosing(object sender, FormClosingEventArgs e)
    {
        StopAllMonitoring();
    }

    private void StartButton_Click(object sender, EventArgs e)
    {
        StartMonitoring();
    }

    private void StopButton_Click(object sender, EventArgs e)
    {
        StopAllMonitoring();
    }

    /// <summary>
    /// 以固定頻率刷新各裝置的訊號指示與可見波形，而非每個樣本都重繪。
    /// </summary>
    private void UiTimer_Tick(object sender, EventArgs e)
    {
        foreach (DeviceMonitor device in devices)
        {
            if (device.WaveIn == null)
            {
                continue;
            }

            UpdateLevelIndicator(device);

            if (IsDeviceRowVisible(device))
            {
                device.WaveformPanel.Invalidate();
            }
        }
    }

    private void DevicesFlowPanel_Resize(object sender, EventArgs e)
    {
        ResizeDeviceRows();
    }

    /// <summary>
    /// 載入所有輸入裝置，每台建立一列勾選項目與波形。
    /// 預設勾選第一台，維持先前開啟程式即可按開始的行為。
    /// </summary>
    private void LoadInputDevices()
    {
        loadingDevices = true;
        devices.Clear();
        devicesFlowPanel.Controls.Clear();

        int count = WaveInEvent.DeviceCount;
        if (count == 0)
        {
            devicesFlowPanel.Controls.Add(new Label
            {
                AutoSize = true,
                Text = "找不到輸入裝置"
            });
            loadingDevices = false;
            UpdateControlsAndStatus();
            return;
        }

        for (int i = 0; i < count; i++)
        {
            WaveInCapabilities caps = WaveInEvent.GetCapabilities(i);
            var device = new DeviceMonitor(i, caps.ProductName);
            CreateDeviceRow(device);
            devices.Add(device);
            devicesFlowPanel.Controls.Add(device.Row);
            device.CheckBox.Checked = i == 0;
            device.StatusLabel.Text = device.CheckBox.Checked ? "狀態：待命" : "狀態：未選取";
        }

        loadingDevices = false;
        ResizeDeviceRows();
        UpdateControlsAndStatus();
    }

    /// <summary>
    /// 建立單一裝置的顯示列：上方為勾選、狀態與 Peak／RMS，下方為該裝置的波形。
    /// </summary>
    private void CreateDeviceRow(DeviceMonitor device)
    {
        var header = new TableLayoutPanel
        {
            ColumnCount = 4,
            RowCount = 1,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(4, 0, 4, 0)
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 18f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 20f));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        device.CheckBox = new CheckBox
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Text = $"{device.DeviceNumber}: {device.Name}",
            TextAlign = ContentAlignment.MiddleLeft
        };
        device.CheckBox.CheckedChanged += (_, _) => DeviceCheckBox_CheckedChanged(device);

        device.StatusLabel = CreateHeaderLabel("狀態：未選取");
        device.PeakLabel = CreateHeaderLabel($"Peak：{MinDbfs:F1} dBFS");
        device.RmsLabel = CreateHeaderLabel($"RMS：{MinDbfs:F1} dBFS");

        header.Controls.Add(device.CheckBox, 0, 0);
        header.Controls.Add(device.StatusLabel, 1, 0);
        header.Controls.Add(device.PeakLabel, 2, 0);
        header.Controls.Add(device.RmsLabel, 3, 0);

        device.WaveformPanel = new BufferedPanel
        {
            BackColor = Color.Black,
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        device.WaveformPanel.Paint += (_, e) =>
            DrawWaveform(device, e.Graphics, device.WaveformPanel.ClientRectangle);

        var row = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 2,
            Height = 170,
            Width = 860,
            Margin = new Padding(0, 0, 0, 8),
            BorderStyle = BorderStyle.FixedSingle
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        row.Controls.Add(header, 0, 0);
        row.Controls.Add(device.WaveformPanel, 0, 1);

        device.Row = row;
    }

    private static Label CreateHeaderLabel(string text)
    {
        return new Label
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Text = text,
            TextAlign = ContentAlignment.MiddleLeft
        };
    }

    /// <summary>
    /// 未監測時勾選只是選取；監測中勾選立即加入，取消勾選立即停止該台。
    /// </summary>
    private void DeviceCheckBox_CheckedChanged(DeviceMonitor device)
    {
        if (loadingDevices)
        {
            return;
        }

        if (isMonitoring)
        {
            if (device.CheckBox.Checked)
            {
                StartDevice(device);
                if (device.WaveIn != null)
                {
                    uiTimer.Start();
                }
            }
            else
            {
                StopDevice(device, "狀態：已停止");
            }
        }
        else
        {
            device.StatusLabel.Text = device.CheckBox.Checked ? "狀態：待命" : "狀態：未選取";
            device.StatusLabel.ForeColor = SystemColors.ControlText;
        }

        UpdateControlsAndStatus();
    }

    /// <summary>
    /// 開始監測所有已勾選裝置。單台啟動失敗只標示在該列，不影響其他裝置。
    /// </summary>
    private void StartMonitoring()
    {
        if (isMonitoring || !devices.Any(device => device.CheckBox.Checked))
        {
            return;
        }

        isMonitoring = true;

        foreach (DeviceMonitor device in devices.Where(device => device.CheckBox.Checked))
        {
            StartDevice(device);
        }

        if (devices.Any(device => device.WaveIn != null))
        {
            uiTimer.Start();
        }
        else
        {
            // 全部啟動失敗時回到待命，讓使用者修正後可直接再按開始。
            isMonitoring = false;
            uiTimer.Stop();
        }

        UpdateControlsAndStatus();
    }

    /// <summary>
    /// 停止所有裝置但保留勾選，下次按開始不用重新選取。
    /// </summary>
    private void StopAllMonitoring()
    {
        isMonitoring = false;
        uiTimer.Stop();

        foreach (DeviceMonitor device in devices)
        {
            StopDevice(device, device.CheckBox.Checked ? "狀態：待命" : "狀態：未選取");
        }

        UpdateControlsAndStatus();
    }

    /// <summary>
    /// 以固定格式啟動單一裝置擷取。緩衝大小兼顧低延遲、CPU 負擔與抖動容忍度。
    /// </summary>
    private bool StartDevice(DeviceMonitor device)
    {
        if (device.WaveIn != null)
        {
            return true;
        }

        ResetDeviceLevels(device);
        device.RingBuffer.Clear();

        var waveIn = new WaveInEvent
        {
            DeviceNumber = device.DeviceNumber,
            WaveFormat = new WaveFormat(SampleRate, BitsPerSample, Channels),
            BufferMilliseconds = 30,
            NumberOfBuffers = 3
        };

        device.WaveIn = waveIn;
        device.DataAvailableHandler = (sender, e) => OnDataAvailable(device, sender, e);
        device.RecordingStoppedHandler = (sender, e) => OnRecordingStopped(device, sender, e);
        waveIn.DataAvailable += device.DataAvailableHandler;
        waveIn.RecordingStopped += device.RecordingStoppedHandler;

        try
        {
            waveIn.StartRecording();
        }
        catch (Exception ex)
        {
            CleanupWaveIn(device);
            device.StatusLabel.Text = $"狀態：錯誤：{ex.Message}";
            device.StatusLabel.ForeColor = Color.OrangeRed;
            return false;
        }

        device.StatusLabel.Text = "狀態：監測中";
        device.StatusLabel.ForeColor = SystemColors.ControlText;
        return true;
    }

    private void StopDevice(DeviceMonitor device, string statusText, bool isError = false)
    {
        CleanupWaveIn(device);
        ResetDeviceLevels(device);
        device.RingBuffer.Clear();
        device.WaveformPanel.Invalidate();
        device.StatusLabel.Text = statusText;
        device.StatusLabel.ForeColor = isError ? Color.OrangeRed : SystemColors.ControlText;
    }

    /// <summary>
    /// 先解除裝置參照再停止擷取，遲到的回呼會因參照不符而被忽略，
    /// 避免已停止或重新啟動的裝置被舊事件干擾。
    /// </summary>
    private static void CleanupWaveIn(DeviceMonitor device)
    {
        WaveInEvent? current = device.WaveIn;
        if (current == null)
        {
            return;
        }

        device.WaveIn = null;

        if (device.DataAvailableHandler != null)
        {
            current.DataAvailable -= device.DataAvailableHandler;
            device.DataAvailableHandler = null;
        }

        if (device.RecordingStoppedHandler != null)
        {
            current.RecordingStopped -= device.RecordingStoppedHandler;
            device.RecordingStoppedHandler = null;
        }

        try
        {
            current.StopRecording();
        }
        catch
        {
            // 裝置可能已被移除；停止失敗不應阻止釋放與其他裝置繼續監測。
        }
        finally
        {
            current.Dispose();
        }
    }

    /// <summary>
    /// 將單一裝置的樣本寫入其環狀緩衝，並在同一次迴圈計算 Peak 與 RMS。
    /// </summary>
    private static void OnDataAvailable(DeviceMonitor device, object? sender, WaveInEventArgs e)
    {
        if (!ReferenceEquals(device.WaveIn, sender))
        {
            return;
        }

        int sampleCount = e.BytesRecorded / 2;
        if (sampleCount <= 0)
        {
            return;
        }

        ReadOnlySpan<byte> bytes = e.Buffer.AsSpan(0, sampleCount * 2);
        ReadOnlySpan<short> samples = MemoryMarshal.Cast<byte, short>(bytes);

        device.RingBuffer.Write(samples);

        float peakLinear = 0f;
        double sumSquares = 0d;

        for (int i = 0; i < samples.Length; i++)
        {
            float normalized = samples[i] / 32768f;
            float abs = MathF.Abs(normalized);
            if (abs > peakLinear)
            {
                peakLinear = abs;
            }

            sumSquares += normalized * normalized;
        }

        float rmsLinear = MathF.Sqrt((float)(sumSquares / sampleCount));
        float peakDbfs = ToDbfs(peakLinear);
        float rmsDbfs = ToDbfs(rmsLinear);
        RecordingQuality quality = EvaluateQuality(peakDbfs, rmsDbfs);

        Volatile.Write(ref device.LastPeakDbfs, peakDbfs);
        Volatile.Write(ref device.LastRmsDbfs, rmsDbfs);
        Volatile.Write(ref device.LastQuality, (int)quality);
    }

    /// <summary>
    /// 裝置異常停止時只更新該列，其他裝置繼續監測。
    /// </summary>
    private void OnRecordingStopped(DeviceMonitor device, object? sender, StoppedEventArgs e)
    {
        if (!ReferenceEquals(device.WaveIn, sender))
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => OnRecordingStopped(device, sender, e)));
            return;
        }

        if (e.Exception == null)
        {
            StopDevice(device, "狀態：已停止");
        }
        else
        {
            StopDevice(device, $"狀態：錯誤：{e.Exception.Message}", isError: true);
        }

        UpdateControlsAndStatus();
    }

    private static void ResetDeviceLevels(DeviceMonitor device)
    {
        Volatile.Write(ref device.LastPeakDbfs, MinDbfs);
        Volatile.Write(ref device.LastRmsDbfs, MinDbfs);
        Volatile.Write(ref device.LastQuality, (int)RecordingQuality.TooQuiet);
        device.PeakLabel.Text = $"Peak：{MinDbfs:F1} dBFS";
        device.RmsLabel.Text = $"RMS：{MinDbfs:F1} dBFS";
    }

    /// <summary>
    /// 更新單一裝置的 Peak／RMS 與錄音品質狀態。
    /// </summary>
    private static void UpdateLevelIndicator(DeviceMonitor device)
    {
        float peakDbfs = Volatile.Read(ref device.LastPeakDbfs);
        float rmsDbfs = Volatile.Read(ref device.LastRmsDbfs);
        var quality = (RecordingQuality)Volatile.Read(ref device.LastQuality);

        device.PeakLabel.Text = $"Peak：{peakDbfs:F1} dBFS";
        device.RmsLabel.Text = $"RMS：{rmsDbfs:F1} dBFS";

        switch (quality)
        {
            case RecordingQuality.ClippingRisk:
                device.StatusLabel.Text = "狀態：Clipping";
                device.StatusLabel.ForeColor = Color.OrangeRed;
                break;
            case RecordingQuality.Optimal:
                device.StatusLabel.Text = "狀態：Optimal";
                device.StatusLabel.ForeColor = Color.Green;
                break;
            default:
                device.StatusLabel.Text = "狀態：Too Quiet";
                device.StatusLabel.ForeColor = Color.DarkRed;
                break;
        }
    }

    private void UpdateControlsAndStatus()
    {
        int checkedCount = devices.Count(device => device.CheckBox.Checked);
        int runningCount = devices.Count(device => device.WaveIn != null);

        startButton.Enabled = !isMonitoring && checkedCount > 0;
        stopButton.Enabled = isMonitoring;

        if (devices.Count == 0)
        {
            overallStatusLabel.Text = "狀態：無裝置";
        }
        else if (!isMonitoring)
        {
            overallStatusLabel.Text = $"狀態：待命，已勾選 {checkedCount} 台";
        }
        else if (runningCount > 0)
        {
            overallStatusLabel.Text = $"狀態：監測中 {runningCount} 台";
        }
        else if (checkedCount > 0)
        {
            overallStatusLabel.Text = "狀態：監測中斷，請停止後重新開始";
        }
        else
        {
            overallStatusLabel.Text = "狀態：監測中（未勾選裝置）";
        }
    }

    private void ResizeDeviceRows()
    {
        int width = Math.Max(320, devicesFlowPanel.ClientSize.Width - devicesFlowPanel.Padding.Horizontal - 2);

        // 一至兩台時用滿可用高度；三台以上固定列高並捲動，避免波形被壓得太扁。
        int availableHeight = devicesFlowPanel.ClientSize.Height - devicesFlowPanel.Padding.Vertical;
        int height = devices.Count is >= 1 and <= 2
            ? Math.Max(170, (availableHeight - (devices.Count - 1) * 8) / devices.Count)
            : 170;

        foreach (DeviceMonitor device in devices)
        {
            device.Row.Width = width;
            device.Row.Height = height;
        }
    }

    private bool IsDeviceRowVisible(DeviceMonitor device)
    {
        if (!device.Row.Visible)
        {
            return false;
        }

        Rectangle viewport = devicesFlowPanel.RectangleToScreen(devicesFlowPanel.ClientRectangle);
        Rectangle row = device.Row.RectangleToScreen(device.Row.ClientRectangle);
        return viewport.IntersectsWith(row);
    }

    private static RecordingQuality EvaluateQuality(float peakDbfs, float rmsDbfs)
    {
        if (peakDbfs >= ClippingPeakDbfs)
        {
            return RecordingQuality.ClippingRisk;
        }

        if (rmsDbfs < TooQuietRmsDbfs)
        {
            return RecordingQuality.TooQuiet;
        }

        return RecordingQuality.Optimal;
    }

    private static float ToDbfs(float linear)
    {
        float safe = MathF.Max(linear, 1e-9f);
        return MathF.Max(20f * MathF.Log10(safe), MinDbfs);
    }

    /// <summary>
    /// 以每像素最小／最大值方式繪製單一裝置的近期樣本，
    /// 避免建立大量點列，降低 GC 壓力並保持低 CPU 使用率。
    /// </summary>
    private static void DrawWaveform(DeviceMonitor device, Graphics graphics, Rectangle bounds)
    {
        graphics.Clear(Color.Black);

        if (bounds.Width <= 1 || bounds.Height <= 1)
        {
            return;
        }

        int sampleCount = device.RingBuffer.CopyLatest(device.DrawBuffer);
        float centerY = bounds.Height / 2f;

        using Pen midlinePen = new(Color.FromArgb(64, 255, 255, 255));
        graphics.DrawLine(midlinePen, 0, centerY, bounds.Width, centerY);

        if (sampleCount == 0)
        {
            return;
        }

        int samplesPerPixel = Math.Max(1, sampleCount / bounds.Width);
        using Pen wavePen = new(Color.Lime, 1f);

        for (int x = 0; x < bounds.Width; x++)
        {
            int start = x * samplesPerPixel;
            if (start >= sampleCount)
            {
                break;
            }

            int end = Math.Min(start + samplesPerPixel, sampleCount);
            short min = short.MaxValue;
            short max = short.MinValue;

            for (int i = start; i < end; i++)
            {
                short sample = device.DrawBuffer[i];
                if (sample < min)
                {
                    min = sample;
                }
                if (sample > max)
                {
                    max = sample;
                }
            }

            float minY = centerY - (min / 32768f) * centerY;
            float maxY = centerY - (max / 32768f) * centerY;

            graphics.DrawLine(wavePen, x, minY, x, maxY);
        }
    }

    /// <summary>
    /// 單一輸入裝置的擷取狀態、緩衝與顯示控制項。
    /// </summary>
    private sealed class DeviceMonitor
    {
        public DeviceMonitor(int deviceNumber, string name)
        {
            DeviceNumber = deviceNumber;
            Name = name;
            RingBuffer = new SampleRingBuffer(RingBufferSamples);
            DrawBuffer = new short[RingBufferSamples];
            LastPeakDbfs = MinDbfs;
            LastRmsDbfs = MinDbfs;
            LastQuality = (int)RecordingQuality.TooQuiet;
        }

        public int DeviceNumber { get; }
        public string Name { get; }
        public SampleRingBuffer RingBuffer { get; }
        public short[] DrawBuffer { get; }

        public TableLayoutPanel Row { get; set; } = null!;
        public CheckBox CheckBox { get; set; } = null!;
        public Label StatusLabel { get; set; } = null!;
        public Label PeakLabel { get; set; } = null!;
        public Label RmsLabel { get; set; } = null!;
        public BufferedPanel WaveformPanel { get; set; } = null!;

        public WaveInEvent? WaveIn;
        public EventHandler<WaveInEventArgs>? DataAvailableHandler;
        public EventHandler<StoppedEventArgs>? RecordingStoppedHandler;

        public float LastPeakDbfs;
        public float LastRmsDbfs;
        public int LastQuality;
    }
}

/// <summary>
/// 提供固定大小的 16-bit PCM 環狀緩衝。
/// 以單一鎖確保寫入與複製一致性，避免資料撕裂造成波形異常。
/// </summary>
internal sealed class SampleRingBuffer
{
    private readonly short[] buffer;
    private readonly object gate = new();
    private int writeIndex;
    private bool wrapped;

    /// <summary>
    /// 建立固定容量的環狀緩衝，避免長時間監測導致記憶體無限制成長。
    /// </summary>
    /// <param name="capacity">可容納的樣本數量。</param>
    public SampleRingBuffer(int capacity)
    {
        buffer = new short[capacity];
    }

    /// <summary>
    /// 清除緩衝區狀態，讓後續讀取以新資料為準。
    /// </summary>
    public void Clear()
    {
        lock (gate)
        {
            Array.Clear(buffer, 0, buffer.Length);
            writeIndex = 0;
            wrapped = false;
        }
    }

    /// <summary>
    /// 寫入樣本到環狀緩衝並覆寫最舊資料，維持固定延遲並避免額外配置。
    /// </summary>
    /// <param name="samples">要寫入的樣本。</param>
    public void Write(ReadOnlySpan<short> samples)
    {
        lock (gate)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                buffer[writeIndex] = samples[i];
                writeIndex++;
                if (writeIndex >= buffer.Length)
                {
                    writeIndex = 0;
                    wrapped = true;
                }
            }
        }
    }

    /// <summary>
    /// 依時間順序複製最新樣本到目的陣列，縮短鎖定時間以利 UI 繪製。
    /// </summary>
    /// <param name="destination">接收樣本的緩衝區。</param>
    /// <returns>實際複製的樣本數。</returns>
    public int CopyLatest(Span<short> destination)
    {
        lock (gate)
        {
            int available = wrapped ? buffer.Length : writeIndex;
            if (available == 0)
            {
                return 0;
            }

            int count = Math.Min(destination.Length, available);
            int start = writeIndex - count;
            if (start < 0)
            {
                start += buffer.Length;
            }

            int firstPart = Math.Min(count, buffer.Length - start);
            buffer.AsSpan(start, firstPart).CopyTo(destination);

            int remaining = count - firstPart;
            if (remaining > 0)
            {
                buffer.AsSpan(0, remaining).CopyTo(destination.Slice(firstPart));
            }

            return count;
        }
    }
}

/// <summary>
/// 啟用雙重緩衝的 Panel，可在高頻重繪時降低閃爍。
/// </summary>
internal sealed class BufferedPanel : Panel
{
    public BufferedPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }
}
