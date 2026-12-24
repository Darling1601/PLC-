using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace RobotHmi;

// ============================================================
//  MainViewModel.cs  -  "Bộ não" của màn hình chính.
//   - Tạo client PLC (mô phỏng hoặc TCP) theo hmi.config.json
//   - Mỗi 50 ms lấy dữ liệu từ PLC (Snapshot) rồi cập nhật các property để XAML hiển thị
//
//  SỬA Ở ĐÂU:
//   * Hiển thị thêm một giá trị       -> thêm property + gán trong Refresh()
//   * Điều kiện bật/tắt nút            -> cuối hàm Refresh() (CanStart, CanPause...)
//   * Thêm nút lệnh                    -> thêm RelayCommand + thêm vào PlcCommand / client
// ============================================================
public sealed class MainViewModel : ObservableObject, IDisposable
{
    HmiConfig cfg;
    IPlcClient? plc;
    RobotData data;
    readonly DispatcherTimer timer;
    bool linkEnabled;   // người dùng đang muốn kết nối (nút hiển thị KẾT NỐI / NGẮT KẾT NỐI)

    RobotState lastState = RobotState.Idle;
    int lastAlarm;
    bool lastConn;
    string lastErr = "";

    public ObservableCollection<AxisVM> Axes { get; } = new();
    public ObservableCollection<ValueVM> Values { get; } = new();
    public ObservableCollection<LedVM> InputLeds { get; } = new();
    public ObservableCollection<LedVM> OutputLeds { get; } = new();
    public ObservableCollection<string> LogLines { get; } = new();

    // ---------- văn bản cấu hình ----------
    string title = "", programName = "", valuesTitle = "", startLabel = "", pauseLabel = "", resetLabel = "", homeLabel = "";
    string inputRowTitle = "", outputRowTitle = "";
    public string Title { get => title; private set => Set(ref title, value); }
    public string ProgramName { get => programName; private set => Set(ref programName, value); }
    public string ValuesTitle { get => valuesTitle; private set => Set(ref valuesTitle, value); }
    public string StartLabel { get => startLabel; private set => Set(ref startLabel, value); }
    public string PauseLabel { get => pauseLabel; private set => Set(ref pauseLabel, value); }
    public string ResetLabel { get => resetLabel; private set => Set(ref resetLabel, value); }
    public string HomeLabel { get => homeLabel; private set => Set(ref homeLabel, value); }
    public string InputRowTitle { get => inputRowTitle; private set => Set(ref inputRowTitle, value); }
    public string OutputRowTitle { get => outputRowTitle; private set => Set(ref outputRowTitle, value); }

    // ---------- trạng thái hiển thị ----------
    string clockText = "";
    public string ClockText { get => clockText; private set => Set(ref clockText, value); }

    string connectionText = "CHƯA KẾT NỐI";
    public string ConnectionText { get => connectionText; private set => Set(ref connectionText, value); }

    Brush connectionBrush = Theme.DangerBrush;
    public Brush ConnectionBrush { get => connectionBrush; private set => Set(ref connectionBrush, value); }

    string connectButtonText = "KẾT NỐI";
    public string ConnectButtonText { get => connectButtonText; private set => Set(ref connectButtonText, value); }

    string stateText = "OFFLINE";
    public string StateText { get => stateText; private set => Set(ref stateText, value); }

    Brush stateBrush = Theme.OfflineBrush;
    public Brush StateBrush { get => stateBrush; private set => Set(ref stateBrush, value); }

    string alarmText = "";
    public string AlarmText { get => alarmText; private set => Set(ref alarmText, value); }

    Brush alarmBrush = Theme.OkDarkBrush;
    public Brush AlarmBrush { get => alarmBrush; private set => Set(ref alarmBrush, value); }

    string jogSpeedText = "50%";
    public string JogSpeedText { get => jogSpeedText; private set => Set(ref jogSpeedText, value); }

    string rawHexText = "";
    public string RawHexText { get => rawHexText; private set => Set(ref rawHexText, value); }

    // ---------- toạ độ đích (gửi trong gói) ----------
    string targetXText = "0", targetYText = "0";
    public string TargetXText { get => targetXText; set { if (Set(ref targetXText, value)) PushTarget(); } }
    public string TargetYText { get => targetYText; set { if (Set(ref targetYText, value)) PushTarget(); } }

    // ---------- cho phép / khoá nút ----------
    bool canStart, canPause, canReset, canHome, canJog, canConnectedOnly;
    public bool CanStart { get => canStart; private set => Set(ref canStart, value); }
    public bool CanPause { get => canPause; private set => Set(ref canPause, value); }
    public bool CanReset { get => canReset; private set => Set(ref canReset, value); }
    public bool CanHome { get => canHome; private set => Set(ref canHome, value); }
    public bool CanJog { get => canJog; private set => Set(ref canJog, value); }
    public bool IsConnected { get => canConnectedOnly; private set => Set(ref canConnectedOnly, value); }

    // ---------- lệnh ----------
    public RelayCommand ConnectCommand { get; }
    public RelayCommand StartCommand { get; }
    public RelayCommand PauseCommand { get; }
    public RelayCommand ResetCommand { get; }
    public RelayCommand HomeCommand { get; }
    public RelayCommand SpeedUpCommand { get; }
    public RelayCommand SpeedDownCommand { get; }

    public MainViewModel()
    {
        cfg = ConfigStore.Current;
        data = new RobotData(cfg.Axes.Count, cfg.Values.Count);

        ConnectCommand = new RelayCommand(ToggleConnection);
        StartCommand = new RelayCommand(() => Cmd(PlcCommand.Start, "Lệnh " + cfg.StartLabel));
        PauseCommand = new RelayCommand(() => Cmd(PlcCommand.Pause, "Lệnh " + cfg.PauseLabel));
        ResetCommand = new RelayCommand(() => Cmd(PlcCommand.Reset, "Lệnh " + cfg.ResetLabel));
        HomeCommand = new RelayCommand(() => Cmd(PlcCommand.Home, "Lệnh " + cfg.HomeLabel));
        SpeedUpCommand = new RelayCommand(() => ChangeSpeed(+10));
        SpeedDownCommand = new RelayCommand(() => ChangeSpeed(-10));

        Rebuild();

        timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) => Refresh();
        timer.Start();

        if (ConfigStore.LoadError != null) Log(ConfigStore.LoadError);
        StartClient();
    }

    // =========================================================
    //  Dựng lại giao diện theo cấu hình
    // =========================================================
    void Rebuild()
    {
        Title = cfg.Title;
        ProgramName = cfg.ProgramName;
        ValuesTitle = cfg.ValuesTitle;
        StartLabel = cfg.StartLabel;
        PauseLabel = cfg.PauseLabel;
        ResetLabel = cfg.ResetLabel;
        HomeLabel = cfg.HomeLabel;
        InputRowTitle = cfg.InputRowTitle;
        OutputRowTitle = cfg.OutputRowTitle;

        Axes.Clear();
        for (int i = 0; i < cfg.Axes.Count; i++) Axes.Add(new AxisVM(cfg.Axes[i], i));
        Values.Clear();
        foreach (var v in cfg.Values) Values.Add(new ValueVM(v));
        InputLeds.Clear();
        OutputLeds.Clear();
        for (int i = 0; i < 8; i++)
        {
            InputLeds.Add(new LedVM(cfg.InputLabels[i], Theme.OkBrush));
            OutputLeds.Add(new LedVM(cfg.OutputLabels[i], Theme.WarnBrush));
        }

        data = new RobotData(cfg.Axes.Count, cfg.Values.Count);
        targetXText = cfg.Plc.TargetX.ToString(CultureInfo.InvariantCulture);
        targetYText = cfg.Plc.TargetY.ToString(CultureInfo.InvariantCulture);
        Raise(nameof(TargetXText));
        Raise(nameof(TargetYText));
    }

    void StartClient()
    {
        plc = cfg.UseSimulation ? new SimPlcClient(cfg) : new PacketPlcClient(cfg);
        plc.Message += OnPlcMessage;
        plc.Connect();
        linkEnabled = true;
        Log("Khởi động: " + plc.Description);
    }

    void StopClient()
    {
        if (plc == null) return;
        plc.Message -= OnPlcMessage;
        plc.Dispose();
        plc = null;
    }

    void OnPlcMessage(string msg)
    {
        // gọi từ luồng nền -> chuyển về luồng giao diện
        Application.Current?.Dispatcher.BeginInvoke(new Action(() => Log(msg)));
    }

    /// <summary>Áp dụng cấu hình mới (từ cửa sổ cài đặt hoặc nạp lại file).</summary>
    public void ApplyConfig(HmiConfig newCfg)
    {
        StopClient();
        cfg = newCfg;
        Rebuild();
        lastState = RobotState.Idle;
        lastAlarm = 0;
        lastConn = false;
        lastErr = "";
        StartClient();
    }

    public void ReloadFromFile()
    {
        ConfigStore.Reload();
        if (ConfigStore.LoadError != null) Log(ConfigStore.LoadError);
        ApplyConfig(ConfigStore.Current);
        Log("Đã nạp lại hmi.config.json (màu giao diện cần khởi động lại ứng dụng)");
    }

    // =========================================================
    //  Cập nhật giao diện từ dữ liệu PLC (50 ms/lần)
    //  >>> Muốn hiển thị thêm gì từ PLC thì sửa ở đây <<<
    // =========================================================
    void Refresh()
    {
        ClockText = DateTime.Now.ToString("dd/MM/yyyy   HH:mm:ss");
        if (plc == null) return;

        plc.Snapshot(data);
        bool conn = data.Connected;
        RobotState st = data.State;
        bool blink = (Environment.TickCount64 / 350) % 2 == 0;

        // --- nhật ký thay đổi ---
        if (conn != lastConn) { Log(conn ? "Đã kết nối PLC" : "Mất kết nối PLC"); lastConn = conn; }
        if (!conn && !string.IsNullOrEmpty(data.LastError) && data.LastError != lastErr)
        {
            lastErr = data.LastError;
            Log("Lỗi: " + (lastErr.Length > 90 ? lastErr[..90] : lastErr));
        }
        if (conn && st != lastState) { Log("Trạng thái: " + StateName(st)); }
        lastState = st;
        if (data.AlarmCode != lastAlarm)
        {
            if (data.AlarmCode != 0) Log($"CẢNH BÁO {data.AlarmCode}: {cfg.AlarmText(data.AlarmCode)}");
            lastAlarm = data.AlarmCode;
        }

        // --- kết nối ---
        IsConnected = conn;
        ConnectionBrush = conn ? Theme.OkBrush : Theme.DangerBrush;
        ConnectionText = conn ? "ĐÃ KẾT NỐI  " + plc.Description : "CHƯA KẾT NỐI  " + plc.Description;
        ConnectButtonText = linkEnabled ? "NGẮT KẾT NỐI" : "KẾT NỐI";

        // --- trạng thái ---
        StateText = conn ? StateName(st) : "OFFLINE";
        if (!conn) StateBrush = Theme.OfflineBrush;
        else StateBrush = st switch
        {
            RobotState.Running => Theme.OkBrush,
            RobotState.Paused => Theme.WarnBrush,
            RobotState.Homing => Theme.AccentBrush,
            RobotState.Error => blink ? Theme.DangerBrush : Theme.DangerDarkBrush,
            _ => Theme.NeutralBrush,
        };

        JogSpeedText = data.JogSpeedPercent + "%";

        // --- trục, thông số, LED ---
        for (int i = 0; i < Axes.Count && i < data.Axes.Length; i++) Axes[i].Update(data.Axes[i]);
        for (int k = 0; k < Values.Count && k < data.Values.Length; k++) Values[k].Update(data.Values[k]);
        for (int b = 0; b < 8; b++)
        {
            InputLeds[b].Update((data.Status & (1 << b)) != 0);
            OutputLeds[b].Update((data.Control & (1 << b)) != 0);
        }

        // --- cảnh báo ---
        if (data.AlarmCode != 0)
        {
            AlarmBrush = blink ? Theme.DangerBrush : Theme.DangerDarkBrush;
            AlarmText = $"[{data.AlarmCode}]  {cfg.AlarmText(data.AlarmCode)}";
        }
        else
        {
            AlarmBrush = Theme.OkDarkBrush;
            AlarmText = cfg.AlarmText(0);
        }

        RawHexText = string.IsNullOrEmpty(data.RawHex) ? "" : "Gói thô PLC → PC:  " + data.RawHex;

        // --- cho phép / khoá nút theo trạng thái (sửa điều kiện ở đây) ---
        CanStart = conn && (st == RobotState.Idle || st == RobotState.Paused) && data.AlarmCode == 0;
        CanPause = conn && (st == RobotState.Running || st == RobotState.Homing);
        CanReset = conn;
        CanHome = conn && st == RobotState.Idle;
        CanJog = conn && st == RobotState.Idle;
    }

    static string StateName(RobotState s) => s switch
    {
        RobotState.Idle => "SẴN SÀNG",
        RobotState.Running => "ĐANG CHẠY",
        RobotState.Paused => "TẠM DỪNG",
        RobotState.Homing => "VỀ HOME",
        RobotState.Error => "LỖI",
        _ => "?",
    };

    // =========================================================
    //  Xử lý lệnh
    // =========================================================
    void Cmd(PlcCommand c, string logMsg)
    {
        if (plc == null) return;
        plc.Send(c);
        Log(logMsg);
    }

    void ToggleConnection()
    {
        if (plc == null) { StartClient(); return; }
        if (linkEnabled) { plc.Disconnect(); linkEnabled = false; Log("Ngắt kết nối thủ công"); }
        else { plc.Connect(); linkEnabled = true; Log("Đang kết nối..."); }
    }

    void ChangeSpeed(int delta)
    {
        if (plc == null) return;
        plc.SetJogSpeedPercent(Math.Clamp(data.JogSpeedPercent + delta, 10, 100));
    }

    public void JogStart(AxisVM axis, int dir)
    {
        if (plc == null || !CanJog) return;
        plc.Jog(axis.Index, dir);
    }

    public void JogStop(AxisVM axis) => plc?.Jog(axis.Index, 0);

    public void StopAllJog()
    {
        if (plc == null) return;
        for (int i = 0; i < Axes.Count; i++) plc.Jog(i, 0);
    }

    void PushTarget()
    {
        if (plc == null) return;
        if (TryParse(targetXText, out double x) && TryParse(targetYText, out double y)) plc.SetTarget(x, y);
    }

    static bool TryParse(string s, out double v) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.CurrentCulture, out v) ||
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    public void Log(string msg)
    {
        LogLines.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + msg);
        while (LogLines.Count > 12) LogLines.RemoveAt(0);
    }

    public void Dispose()
    {
        timer.Stop();
        StopClient();
    }
}
