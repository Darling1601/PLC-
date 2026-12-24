using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RobotHmi;

// ============================================================
//  HmiConfig.cs  -  Cấu hình HMI, đọc/ghi từ file hmi.config.json
//  Thêm 1 mục cấu hình mới: thêm property vào class tương ứng,
//  (JSON tự có thêm khoá mới), rồi dùng ở nơi cần.
// ============================================================

public enum PacketRole { PcIsClient, PcIsServer }

public class AxisConfig
{
    public string Name { get; set; } = "X";
    public string Unit { get; set; } = "mm";
    public double Min { get; set; } = 0;
    public double Max { get; set; } = 500;
    public int Decimals { get; set; } = 2;
    /// <summary>Tốc độ jog khi chạy mô phỏng (đơn vị/giây, ở 100%)</summary>
    public double SimJogSpeed { get; set; } = 50;
}

public class ValueConfig
{
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public int Decimals { get; set; } = 1;
}

public class AlarmConfig
{
    public int Code { get; set; }
    public string Text { get; set; } = "";
}

public class PlcConfig
{
    public PacketRole Role { get; set; } = PacketRole.PcIsClient;
    public string Ip { get; set; } = "192.168.0.1";
    public int Port { get; set; } = 2000;
    public int FrameLength { get; set; } = 42;
    public int SendLength { get; set; } = 20;
    public int SendPeriodMs { get; set; } = 100;
    public int PulseMs { get; set; } = 300;
    public bool CheckMarkers { get; set; } = false;
    public bool AutoLearnMarkers { get; set; } = true;
    public byte StartByte { get; set; } = 0;
    public byte EndByte { get; set; } = 0;
    public int StartBit { get; set; } = 0;
    public int BitError { get; set; } = -1;
    public int ErrorAlarmCode { get; set; } = 2;
    public double RunSpeedThreshold { get; set; } = 0.5;
    public double JogSpeedMax { get; set; } = 100;
    public double TargetX { get; set; } = 0;
    public double TargetY { get; set; } = 0;
}

public class ThemeConfig
{
    public string Background { get; set; } = "#0D1218";
    public string Header { get; set; } = "#151C25";
    public string Panel { get; set; } = "#1A222D";
    public string Card { get; set; } = "#232E3B";
    public string Line { get; set; } = "#2E3A4A";
    public string Text { get; set; } = "#E8EEF4";
    public string Muted { get; set; } = "#8A97A6";
    public string Accent { get; set; } = "#00B4D8";
    public string Ok { get; set; } = "#2ECC71";
    public string Warn { get; set; } = "#F39C12";
    public string Danger { get; set; } = "#E74C3C";
    public string Info { get; set; } = "#3B82F6";
    public string Neutral { get; set; } = "#4B5B70";
    public string LedOff { get; set; } = "#2B3644";
}

public class HmiConfig
{
    public string Title { get; set; } = "ROBOT XYZ - HMI";
    public string ProgramName { get; set; } = "XYZ GANTRY";
    public string ValuesTitle { get; set; } = "THÔNG SỐ VẬN HÀNH";
    public string StartLabel { get; set; } = "START";
    public string PauseLabel { get; set; } = "PAUSE";
    public string ResetLabel { get; set; } = "RESET";
    public string HomeLabel { get; set; } = "HOME";
    public string InputRowTitle { get; set; } = "Status Byte (PLC → PC)";
    public string OutputRowTitle { get; set; } = "Control Byte (PLC → PC)";
    public bool UseSimulation { get; set; } = true;

    public List<AxisConfig> Axes { get; set; } = new()
    {
        new AxisConfig { Name = "X", Unit = "mm", Min = 0, Max = 500, SimJogSpeed = 50 },
        new AxisConfig { Name = "Y", Unit = "mm", Min = 0, Max = 500, SimJogSpeed = 50 },
        new AxisConfig { Name = "Z", Unit = "mm", Min = 0, Max = 200, SimJogSpeed = 30 },
    };

    public List<ValueConfig> Values { get; set; } = new()
    {
        new ValueConfig { Name = "Điện áp", Unit = "V", Decimals = 1 },
        new ValueConfig { Name = "Dòng điện", Unit = "A", Decimals = 2 },
        new ValueConfig { Name = "cos φ", Unit = "", Decimals = 2 },
        new ValueConfig { Name = "Công suất", Unit = "W", Decimals = 1 },
        new ValueConfig { Name = "Tốc độ", Unit = "mm/s", Decimals = 1 },
        new ValueConfig { Name = "Độ mở van", Unit = "%", Decimals = 1 },
    };

    public List<AlarmConfig> Alarms { get; set; } = new()
    {
        new AlarmConfig { Code = 1, Text = "Dừng khẩn cấp" },
        new AlarmConfig { Code = 2, Text = "Lỗi servo / driver trục" },
        new AlarmConfig { Code = 3, Text = "Vượt giới hạn hành trình" },
        new AlarmConfig { Code = 4, Text = "Mất tín hiệu an toàn" },
    };

    public string[] InputLabels { get; set; } = { "0", "1", "2", "3", "4", "5", "6", "7" };
    public string[] OutputLabels { get; set; } = { "0", "1", "2", "3", "4", "5", "6", "7" };

    public PlcConfig Plc { get; set; } = new();
    public ThemeConfig Theme { get; set; } = new();

    public string AlarmText(int code)
    {
        if (code == 0) return "Không có cảnh báo";
        foreach (var a in Alarms) if (a.Code == code) return a.Text;
        return $"Lỗi không xác định ({code})";
    }

    /// <summary>Đảm bảo dữ liệu hợp lệ sau khi đọc từ file.</summary>
    public void Normalize()
    {
        Axes ??= new();
        if (Axes.Count == 0) Axes.Add(new AxisConfig());
        if (Axes.Count > 8) Axes.RemoveRange(8, Axes.Count - 8);
        foreach (var a in Axes) if (a.Max <= a.Min) a.Max = a.Min + 1;
        Values ??= new();
        if (Values.Count > 6) Values.RemoveRange(6, Values.Count - 6);
        Alarms ??= new();
        Plc ??= new();
        Theme ??= new();
        if (Plc.FrameLength < 41) Plc.FrameLength = 41;
        if (Plc.SendLength < 19) Plc.SendLength = 19;
        if (Plc.SendPeriodMs < 10) Plc.SendPeriodMs = 10;
        if (Plc.PulseMs < 50) Plc.PulseMs = 50;
        InputLabels = Fix8(InputLabels);
        OutputLabels = Fix8(OutputLabels);
    }

    static string[] Fix8(string[]? src)
    {
        var r = new string[8];
        for (int i = 0; i < 8; i++)
            r[i] = (src != null && i < src.Length && !string.IsNullOrEmpty(src[i])) ? src[i] : i.ToString();
        return r;
    }
}

public static class ConfigStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string FilePath => System.IO.Path.Combine(AppContext.BaseDirectory, "hmi.config.json");

    /// <summary>Thông báo lỗi nếu file cấu hình đọc không được (đã dùng cấu hình mặc định).</summary>
    public static string? LoadError { get; private set; }

    static HmiConfig? current;
    public static HmiConfig Current => current ??= Load();

    public static HmiConfig Load()
    {
        LoadError = null;
        try
        {
            if (File.Exists(FilePath))
            {
                var cfg = JsonSerializer.Deserialize<HmiConfig>(File.ReadAllText(FilePath), Options) ?? new HmiConfig();
                cfg.Normalize();
                return cfg;
            }
        }
        catch (Exception ex)
        {
            LoadError = "Không đọc được hmi.config.json: " + ex.Message + "\nĐang dùng cấu hình mặc định.";
        }
        var def = new HmiConfig();
        def.Normalize();
        return def;
    }

    public static void Save(HmiConfig cfg)
    {
        cfg.Normalize();
        try { if (File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bak", true); } catch { }
        File.WriteAllText(FilePath, JsonSerializer.Serialize(cfg, Options));
        current = cfg;
    }

    public static void Reload() { current = Load(); }

    public static HmiConfig Clone(HmiConfig cfg)
    {
        var c = JsonSerializer.Deserialize<HmiConfig>(JsonSerializer.Serialize(cfg, Options), Options) ?? new HmiConfig();
        c.Normalize();
        return c;
    }
}
