namespace RobotHmi;

// ============================================================
//  RobotData.cs  -  Dữ liệu chung + giao diện PLC
//  Muốn đọc thêm giá trị từ PLC: thêm field vào RobotData + CopyFrom,
//  gán trong client (Packet / Sim), rồi hiển thị ở MainViewModel.Refresh().
//  Muốn hỗ trợ giao thức khác: viết class implement IPlcClient.
// ============================================================

public enum RobotState { Idle, Running, Paused, Homing, Error }

public enum PlcCommand { Start, Pause, Reset, Home }

public sealed class RobotData
{
    public bool Connected;
    public string LastError = "";
    public RobotState State = RobotState.Idle;
    public int AlarmCode;
    public int JogSpeedPercent = 50;
    public double[] Axes;
    public double[] Values;
    public byte Status;     // Status Byte của PLC
    public byte Control;    // Control Byte của PLC
    public string RawHex = "";

    public RobotData(int nAxes, int nValues)
    {
        Axes = new double[nAxes];
        Values = new double[nValues];
    }

    public void CopyFrom(RobotData s)
    {
        Connected = s.Connected; LastError = s.LastError; State = s.State; AlarmCode = s.AlarmCode;
        JogSpeedPercent = s.JogSpeedPercent; Status = s.Status; Control = s.Control; RawHex = s.RawHex;
        Array.Copy(s.Axes, Axes, Math.Min(Axes.Length, s.Axes.Length));
        Array.Copy(s.Values, Values, Math.Min(Values.Length, s.Values.Length));
    }
}

public interface IPlcClient : IDisposable
{
    bool Connected { get; }
    string Description { get; }
    void Connect();
    void Disconnect();
    void Snapshot(RobotData dest);
    void Send(PlcCommand cmd);
    void SetJogSpeedPercent(int percent);
    /// <summary>dir: -1, 0 (nhả), +1</summary>
    void Jog(int axis, int dir);
    void SetTarget(double x, double y);
    /// <summary>Thông báo chẩn đoán từ luồng nền (gọi từ thread khác).</summary>
    event Action<string>? Message;
}
