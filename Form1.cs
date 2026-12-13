using System.Runtime.InteropServices;
using NAudio.Wave;

namespace AudioSignalMonitor;

/// <summary>
/// 以 NAudio 同時監測多個輸入裝置，每台裝置各有獨立的擷取、緩衝與波形列，
/// 並以整合響度（LUFS）比較各裝置與基準裝置的音量差異，協助錄前對齊音量。
/// 將音訊擷取與 UI 繪製分離，可避免 UI 卡頓造成音訊回呼延遲或掉樣。
/// </summary>
public partial class Form1 : Form
{
    private const int SampleRate = 44100;
    private const int BitsPerSample = 16;
    private const int Channels = 1;
    private const int RingBufferSamples = 16384;

    // 音量條刻度範圍與對齊判斷門檻。
    private const double MeterMinDb = -60.0;
    private const double MeterMaxDb = 0.0;
    private const double CloseEnoughLu = 2.0;
    private const double PeakWarningDbfs = -3.0;
    private const double ClippingRiskDbfs = -1.0;

    private readonly List<DeviceMonitor> devices = new();
    private bool isMonitoring;
    private bool loadingDevices;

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
    /// 清除所有裝置的響度累積與 peak hold，重新開始測量。
    /// </summary>
    private void ResetMeasurementButton_Click(object sender, EventArgs e)
    {
        foreach (DeviceMonitor device in devices)
        {
            ResetMeasurement(device);
        }

        UpdateAlignmentLabels();
    }

    /// <summary>
    /// 以固定頻率刷新各裝置的音量條、對齊狀態與可見波形，而非每個樣本都重繪。
    /// </summary>
    private void UiTimer_Tick(object sender, EventArgs e)
    {
        foreach (DeviceMonitor device in devices)
        {
            // 音量條平滑：上升快、下降慢，讀起來穩定又能跟上變化。
            double target = device.WaveIn != null
                ? Math.Clamp(device.Meter.MomentaryLoudness ?? MeterMinDb, MeterMinDb, MeterMaxDb)
                : MeterMinDb;
            double factor = target > device.SmoothedLevelDb ? 0.65 : 0.30;
            device.SmoothedLevelDb += (target - device.SmoothedLevelDb) * factor;

            if (IsDeviceRowVisible(device))
            {
                device.MeterPanel.Invalidate();
                if (device.WaveIn != null)
                {
                    device.WaveformPanel.Invalidate();
                }
            }
        }

        UpdateAlignmentLabels();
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
        }

        loadingDevices = false;
        ResizeDeviceRows();
        UpdateAlignmentLabels();
        UpdateControlsAndStatus();
    }

    /// <summary>
    /// 建立單一裝置的顯示列：上方為勾選、對齊狀態、響度與最高峰值，
    /// 中間為平滑音量條，下方為該裝置的波形。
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
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 32f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16f));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 16f));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        device.CheckBox = new CheckBox
        {
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Text = $"{device.DeviceNumber}: {device.Name}",
            TextAlign = ContentAlignment.MiddleLeft
        };
        device.CheckBox.CheckedChanged += (_, _) => DeviceCheckBox_CheckedChanged(device);

        device.StatusLabel = CreateHeaderLabel("未選取");
        device.LoudnessLabel = CreateHeaderLabel("響度：-- LUFS");
        device.PeakLabel = CreateHeaderLabel("最高峰值：--");

        header.Controls.Add(device.CheckBox, 0, 0);
        header.Controls.Add(device.StatusLabel, 1, 0);
        header.Controls.Add(device.LoudnessLabel, 2, 0);
        header.Controls.Add(device.PeakLabel, 3, 0);

        device.MeterPanel = new BufferedPanel
        {
            BackColor = Color.FromArgb(32, 32, 32),
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        device.MeterPanel.Paint += (_, e) =>
            DrawMeter(device, e.Graphics, device.MeterPanel.ClientRectangle);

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
            RowCount = 3,
            Height = 198,
            Width = 860,
            Margin = new Padding(0, 0, 0, 8),
            BorderStyle = BorderStyle.FixedSingle
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
        row.RowStyles.Add(new RowStyle(SizeType.Absolute, 28f));
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        row.Controls.Add(header, 0, 0);
        row.Controls.Add(device.MeterPanel, 0, 1);
        row.Controls.Add(device.WaveformPanel, 0, 2);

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
                // 取消勾選停止該台，但保留其測量結果供對照。
                StopDevice(device);
            }
        }

        UpdateAlignmentLabels();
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

        UpdateAlignmentLabels();
        UpdateControlsAndStatus();
    }

    /// <summary>
    /// 停止所有裝置但保留勾選與測量結果，下次按開始不用重新選取，
    /// 重新開始的裝置會清除舊測量重新累積。
    /// </summary>
    private void StopAllMonitoring()
    {
        isMonitoring = false;
        uiTimer.Stop();

        foreach (DeviceMonitor device in devices)
        {
            StopDevice(device);
            device.SmoothedLevelDb = MeterMinDb;
            device.MeterPanel.Invalidate();
        }

        UpdateAlignmentLabels();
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

        device.ErrorMessage = null;
        ResetMeasurement(device);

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
            device.ErrorMessage = ex.Message;
            return false;
        }

        return true;
    }

    /// <summary>
    /// 停止單一裝置並釋放擷取，但保留響度測量與 peak hold 顯示供對照；
    /// 重新開始該台或按「重新測量」時才清除。
    /// </summary>
    private void StopDevice(DeviceMonitor device, string? errorMessage = null)
    {
        CleanupWaveIn(device);
        device.ErrorMessage = errorMessage;
        device.WaveformPanel.Invalidate();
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
    /// 將單一裝置的樣本寫入其環狀緩衝，並餵給響度測量器
    /// （K-weighting、gating 與 peak hold 都在 LoudnessMeter 內處理）。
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
        device.Meter.AddSamples(samples);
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

        StopDevice(device, e.Exception?.Message);

        UpdateAlignmentLabels();
        UpdateControlsAndStatus();
    }

    /// <summary>
    /// 清除單一裝置的響度累積、peak hold 與波形，重新測量。
    /// </summary>
    private static void ResetMeasurement(DeviceMonitor device)
    {
        device.Meter.Reset();
        device.SmoothedLevelDb = MeterMinDb;
        device.RingBuffer.Clear();
        device.MeterPanel.Invalidate();
        device.WaveformPanel.Invalidate();
    }

    /// <summary>
    /// 更新每列的響度、最高峰值與對齊狀態。
    /// 以第一台勾選裝置為基準，其他列顯示差異與建議調整量；
    /// 停止的裝置保留測量結果，仍可對照。
    /// </summary>
    private void UpdateAlignmentLabels()
    {
        DeviceMonitor? reference = devices.FirstOrDefault(device => device.CheckBox.Checked);
        double? referenceLufs = reference?.Meter.IntegratedLoudness;

        foreach (DeviceMonitor device in devices)
        {
            double? lufs = device.Meter.IntegratedLoudness;
            double peakHold = device.Meter.PeakHoldDbfs;
            bool running = device.WaveIn != null;
            bool hasMeasurement = device.Meter.GatedBlockCount > 0;

            device.LoudnessLabel.Text = lufs.HasValue
                ? $"響度：{lufs.Value:F1} LUFS"
                : running || hasMeasurement
                    ? "響度：樣本不足"
                    : "響度：-- LUFS";

            if (double.IsFinite(peakHold))
            {
                device.PeakLabel.Text = peakHold >= ClippingRiskDbfs
                    ? $"最高峰值：{peakHold:F1} dBFS 爆音風險"
                    : $"最高峰值：{peakHold:F1} dBFS";
                device.PeakLabel.ForeColor = peakHold >= ClippingRiskDbfs
                    ? Color.OrangeRed
                    : peakHold >= PeakWarningDbfs
                        ? Color.DarkOrange
                        : SystemColors.ControlText;
            }
            else
            {
                device.PeakLabel.Text = "最高峰值：--";
                device.PeakLabel.ForeColor = SystemColors.ControlText;
            }

            string stoppedSuffix = !running && lufs.HasValue ? "（已停止）" : string.Empty;

            if (device.ErrorMessage != null)
            {
                device.StatusLabel.Text = $"錯誤：{device.ErrorMessage}";
                device.StatusLabel.ForeColor = Color.OrangeRed;
            }
            else if (reference == device)
            {
                device.StatusLabel.Text = lufs.HasValue
                    ? $"基準：{lufs.Value:F1} LUFS{stoppedSuffix}"
                    : running || hasMeasurement
                        ? "基準：樣本不足，請播放聲音／說話"
                        : "基準：待命";
                device.StatusLabel.ForeColor = Color.DarkBlue;
            }
            else if (!device.CheckBox.Checked && !lufs.HasValue)
            {
                device.StatusLabel.Text = "未選取";
                device.StatusLabel.ForeColor = SystemColors.ControlText;
            }
            else if (!running && !hasMeasurement && !lufs.HasValue)
            {
                device.StatusLabel.Text = "待命";
                device.StatusLabel.ForeColor = SystemColors.ControlText;
            }
            else if (!lufs.HasValue || !referenceLufs.HasValue)
            {
                device.StatusLabel.Text = "樣本不足，請播放聲音／說話";
                device.StatusLabel.ForeColor = SystemColors.ControlText;
            }
            else
            {
                double diff = lufs.Value - referenceLufs.Value;
                double absDiff = Math.Abs(diff);

                if (absDiff <= CloseEnoughLu)
                {
                    device.StatusLabel.Text = $"音量接近（差 {absDiff:F1} LU）{stoppedSuffix}";
                    device.StatusLabel.ForeColor = Color.Green;
                }
                else if (diff < 0)
                {
                    // 照建議調高後 peak hold 若太接近 0 dBFS，提醒不要硬調。
                    if (double.IsFinite(peakHold) && peakHold + absDiff > PeakWarningDbfs)
                    {
                        device.StatusLabel.Text = $"比基準小 {absDiff:F1} LU；調高恐爆音，先降基準{stoppedSuffix}";
                        device.StatusLabel.ForeColor = Color.OrangeRed;
                    }
                    else
                    {
                        device.StatusLabel.Text = $"比基準小 {absDiff:F1} LU，建議調高約 {absDiff:F0} dB{stoppedSuffix}";
                        device.StatusLabel.ForeColor = Color.DarkOrange;
                    }
                }
                else
                {
                    device.StatusLabel.Text = $"比基準大 {absDiff:F1} LU，建議調低約 {absDiff:F0} dB{stoppedSuffix}";
                    device.StatusLabel.ForeColor = Color.DarkOrange;
                }
            }
        }
    }

    /// <summary>
    /// 繪製平滑音量條：-60～0 dB 刻度，-9 dB 以上黃色、-3 dB 以上紅色，
    /// 白色刻線為 peak hold（接近爆音時改紅色）。
    /// </summary>
    private static void DrawMeter(DeviceMonitor device, Graphics graphics, Rectangle bounds)
    {
        graphics.Clear(Color.FromArgb(32, 32, 32));

        if (bounds.Width <= 16 || bounds.Height <= 16)
        {
            return;
        }

        const int left = 4;
        int width = bounds.Width - left * 2;
        const int barTop = 3;
        const int barHeight = 10;

        float X(double db) =>
            left + (float)((Math.Clamp(db, MeterMinDb, MeterMaxDb) - MeterMinDb)
                / (MeterMaxDb - MeterMinDb) * width);

        // 背景區段（暗色）：正常／偏大／接近爆音。
        using (var brush = new SolidBrush(Color.FromArgb(70, 0, 90, 0)))
        {
            graphics.FillRectangle(brush, X(MeterMinDb), barTop, X(-9) - X(MeterMinDb), barHeight);
        }
        using (var brush = new SolidBrush(Color.FromArgb(90, 110, 80, 0)))
        {
            graphics.FillRectangle(brush, X(-9), barTop, X(-3) - X(-9), barHeight);
        }
        using (var brush = new SolidBrush(Color.FromArgb(110, 110, 0, 0)))
        {
            graphics.FillRectangle(brush, X(-3), barTop, X(MeterMaxDb) - X(-3), barHeight);
        }

        // 目前平滑音量（亮色填滿）。
        double level = Math.Clamp(device.SmoothedLevelDb, MeterMinDb, MeterMaxDb);
        if (level > MeterMinDb)
        {
            FillMeterSegment(graphics, MeterMinDb, Math.Min(level, -9), Color.LimeGreen, X, barTop, barHeight);
            if (level > -9)
            {
                FillMeterSegment(graphics, -9, Math.Min(level, -3), Color.Gold, X, barTop, barHeight);
            }
            if (level > -3)
            {
                FillMeterSegment(graphics, -3, level, Color.OrangeRed, X, barTop, barHeight);
            }
        }

        // Peak hold 刻線。
        double peakHold = device.Meter.PeakHoldDbfs;
        if (double.IsFinite(peakHold))
        {
            using var pen = new Pen(
                peakHold >= ClippingRiskDbfs ? Color.Red : Color.White, 2f);
            float x = X(peakHold);
            graphics.DrawLine(pen, x, barTop - 1, x, barTop + barHeight + 1);
        }

        // 刻度標籤。
        using var font = new Font(FontFamily.GenericSansSerif, 7.5f);
        foreach (double tick in new[] { -60.0, -40.0, -20.0, -9.0, -3.0, 0.0 })
        {
            string text = tick.ToString("F0");
            Size textSize = TextRenderer.MeasureText(text, font);
            int x = (int)Math.Clamp(X(tick) - textSize.Width / 2f, 0, bounds.Width - textSize.Width);
            TextRenderer.DrawText(graphics, text, font,
                new Point(x, barTop + barHeight + 1), Color.LightGray);
        }
    }

    private static void FillMeterSegment(
        Graphics graphics, double fromDb, double toDb, Color color,
        Func<double, float> x, int top, int height)
    {
        if (toDb <= fromDb)
        {
            return;
        }

        using var brush = new SolidBrush(color);
        graphics.FillRectangle(brush, x(fromDb), top, x(toDb) - x(fromDb), height);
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
            ? Math.Max(198, (availableHeight - (devices.Count - 1) * 8) / devices.Count)
            : 198;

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
            Meter = new LoudnessMeter(SampleRate);
            SmoothedLevelDb = MeterMinDb;
        }

        public int DeviceNumber { get; }
        public string Name { get; }
        public SampleRingBuffer RingBuffer { get; }
        public short[] DrawBuffer { get; }

        public TableLayoutPanel Row { get; set; } = null!;
        public CheckBox CheckBox { get; set; } = null!;
        public Label StatusLabel { get; set; } = null!;
        public Label LoudnessLabel { get; set; } = null!;
        public Label PeakLabel { get; set; } = null!;
        public BufferedPanel MeterPanel { get; set; } = null!;
        public BufferedPanel WaveformPanel { get; set; } = null!;

        public WaveInEvent? WaveIn;
        public EventHandler<WaveInEventArgs>? DataAvailableHandler;
        public EventHandler<StoppedEventArgs>? RecordingStoppedHandler;

        public LoudnessMeter Meter { get; }
        public double SmoothedLevelDb;
        public string? ErrorMessage;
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
