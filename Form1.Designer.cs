namespace AudioSignalMonitor;

partial class Form1
{
    /// <summary>
    ///  設計工具需要的變數。
    /// </summary>
    private System.ComponentModel.IContainer components = null;

    private Panel topPanel;
    private Button startButton;
    private Button stopButton;
    private Button resetMeasurementButton;
    private Label overallStatusLabel;
    private FlowLayoutPanel devicesFlowPanel;
    private System.Windows.Forms.Timer uiTimer;

    /// <summary>
    ///  清理使用中的資源。
    /// </summary>
    /// <param name="disposing">如果需要釋放受控資源則為 true，否則為 false。</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && (components != null))
        {
            components.Dispose();
        }
        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code

    /// <summary>
    ///  設計工具需要的方法，請勿使用程式碼編輯器修改其內容。
    /// </summary>
    private void InitializeComponent()
    {
        this.components = new System.ComponentModel.Container();
        this.topPanel = new System.Windows.Forms.Panel();
        this.startButton = new System.Windows.Forms.Button();
        this.stopButton = new System.Windows.Forms.Button();
        this.resetMeasurementButton = new System.Windows.Forms.Button();
        this.overallStatusLabel = new System.Windows.Forms.Label();
        this.devicesFlowPanel = new System.Windows.Forms.FlowLayoutPanel();
        this.uiTimer = new System.Windows.Forms.Timer(this.components);
        this.topPanel.SuspendLayout();
        this.SuspendLayout();
        //
        // topPanel
        //
        this.topPanel.Controls.Add(this.overallStatusLabel);
        this.topPanel.Controls.Add(this.resetMeasurementButton);
        this.topPanel.Controls.Add(this.stopButton);
        this.topPanel.Controls.Add(this.startButton);
        this.topPanel.Dock = System.Windows.Forms.DockStyle.Top;
        this.topPanel.Location = new System.Drawing.Point(0, 0);
        this.topPanel.Name = "topPanel";
        this.topPanel.Size = new System.Drawing.Size(900, 42);
        this.topPanel.TabIndex = 0;
        //
        // startButton
        //
        this.startButton.Location = new System.Drawing.Point(12, 9);
        this.startButton.Name = "startButton";
        this.startButton.Size = new System.Drawing.Size(90, 24);
        this.startButton.TabIndex = 0;
        this.startButton.Text = "開始";
        this.startButton.UseVisualStyleBackColor = true;
        this.startButton.Click += new System.EventHandler(this.StartButton_Click);
        //
        // stopButton
        //
        this.stopButton.Enabled = false;
        this.stopButton.Location = new System.Drawing.Point(110, 9);
        this.stopButton.Name = "stopButton";
        this.stopButton.Size = new System.Drawing.Size(90, 24);
        this.stopButton.TabIndex = 1;
        this.stopButton.Text = "停止";
        this.stopButton.UseVisualStyleBackColor = true;
        this.stopButton.Click += new System.EventHandler(this.StopButton_Click);
        //
        // resetMeasurementButton
        //
        this.resetMeasurementButton.Location = new System.Drawing.Point(208, 9);
        this.resetMeasurementButton.Name = "resetMeasurementButton";
        this.resetMeasurementButton.Size = new System.Drawing.Size(90, 24);
        this.resetMeasurementButton.TabIndex = 2;
        this.resetMeasurementButton.Text = "重新測量";
        this.resetMeasurementButton.UseVisualStyleBackColor = true;
        this.resetMeasurementButton.Click += new System.EventHandler(this.ResetMeasurementButton_Click);
        //
        // overallStatusLabel
        //
        this.overallStatusLabel.AutoSize = true;
        this.overallStatusLabel.Location = new System.Drawing.Point(310, 13);
        this.overallStatusLabel.Name = "overallStatusLabel";
        this.overallStatusLabel.Size = new System.Drawing.Size(63, 15);
        this.overallStatusLabel.TabIndex = 3;
        this.overallStatusLabel.Text = "狀態：未知";
        //
        // devicesFlowPanel
        //
        this.devicesFlowPanel.AutoScroll = true;
        this.devicesFlowPanel.Dock = System.Windows.Forms.DockStyle.Fill;
        this.devicesFlowPanel.FlowDirection = System.Windows.Forms.FlowDirection.TopDown;
        this.devicesFlowPanel.Location = new System.Drawing.Point(0, 42);
        this.devicesFlowPanel.Name = "devicesFlowPanel";
        this.devicesFlowPanel.Padding = new System.Windows.Forms.Padding(12);
        this.devicesFlowPanel.Size = new System.Drawing.Size(900, 518);
        this.devicesFlowPanel.TabIndex = 1;
        this.devicesFlowPanel.WrapContents = false;
        this.devicesFlowPanel.Resize += new System.EventHandler(this.DevicesFlowPanel_Resize);
        //
        // uiTimer
        //
        this.uiTimer.Interval = 250; // 約 4 FPS 更新頻率
        this.uiTimer.Tick += new System.EventHandler(this.UiTimer_Tick);
        this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Font;
        this.ClientSize = new System.Drawing.Size(900, 560);
        this.Controls.Add(this.devicesFlowPanel);
        this.Controls.Add(this.topPanel);
        this.MinimumSize = new System.Drawing.Size(700, 420);
        this.Name = "Form1";
        this.Text = "音訊訊號監測";
        this.FormClosing += new System.Windows.Forms.FormClosingEventHandler(this.Form1_FormClosing);
        this.Load += new System.EventHandler(this.Form1_Load);
        this.topPanel.ResumeLayout(false);
        this.topPanel.PerformLayout();
        this.ResumeLayout(false);
    }

    #endregion
}
