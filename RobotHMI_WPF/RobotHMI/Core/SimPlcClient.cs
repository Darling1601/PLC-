namespace RobotHmi;

// ============================================================
//  SimPlcClient.cs  -  PLC giả lập để xem thử giao diện khi chưa có PLC.
//  Mô phỏng robot XYZ: jog, home, chạy quỹ đạo, pause, reset và các thông số điện.
// ============================================================
public sealed class SimPlcClient : IPlcClient
{
    readonly HmiConfig cfg;
    readonly RobotData d;
    readonly object lk = new();
    Thread? th;
    volatile bool run, connected;

    RobotState state = RobotState.Idle;
    int jogAxis = -1, jogDir, jogPercent = 50;
    double pathT, targetX, targetY, pathSpeed;
    byte ctrlBits;
    long ctrlTick;

    public bool Connected => connected;
    public string Description => "MÔ PHỎNG";
    public event Action<string>? Message;

    public SimPlcClient(HmiConfig config)
    {
        cfg = config;
        d = new RobotData(cfg.Axes.Count, cfg.Values.Count);
    }

    public void Connect()
    {
        if (run) return;
        run = true;
        connected = true;
        th = new Thread(Loop) { IsBackground = true, Name = "SimPLC" };
        th.Start();
    }

    public void Disconnect()
    {
        run = false;
        try { th?.Join(1000); } catch { }
        th = null;
        connected = false;
    }

    public void Dispose() => Disconnect();

    void Loop()
    {
        long last = Environment.TickCount64;
        while (run)
        {
            long now = Environment.TickCount64;
            double dt = Math.Min(0.2, (now - last) / 1000.0);
            last = now;
            lock (lk) Step(dt);
            Thread.Sleep(20);
        }
    }

    static double Toward(double cur, double target, double maxStep)
    {
        double diff = target - cur;
        return Math.Abs(diff) <= maxStep ? target : cur + Math.Sign(diff) * maxStep;
    }

    void Step(double dt)
    {
        int n = d.Axes.Length;
        double[] before = (double[])d.Axes.Clone();
        double speedK = jogPercent / 100.0;

        switch (state)
        {
            case RobotState.Running:
                pathT += dt * (0.3 + speedK);
                for (int i = 0; i < n; i++)
                {
                    var a = cfg.Axes[i];
                    double c = (a.Min + a.Max) / 2, h = (a.Max - a.Min) / 2 * 0.7;
                    double target = c + h * Math.Sin(pathT * (i == 0 ? 1.0 : i == 1 ? 2.0 : 0.5) + i);
                    d.Axes[i] = Toward(d.Axes[i], target, (a.Max - a.Min) * 0.4 * dt);
                }
                break;

            case RobotState.Homing:
                bool done = true;
                for (int i = 0; i < n; i++)
                {
                    var a = cfg.Axes[i];
                    d.Axes[i] = Toward(d.Axes[i], a.Min, (a.Max - a.Min) * 0.25 * dt);
                    if (Math.Abs(d.Axes[i] - a.Min) > 1e-6) done = false;
                }
                if (done) { state = RobotState.Idle; Message?.Invoke("Home xong"); }
                break;

            case RobotState.Idle:
                if (jogAxis >= 0 && jogAxis < n)
                {
                    var a = cfg.Axes[jogAxis];
                    d.Axes[jogAxis] = Math.Clamp(d.Axes[jogAxis] + jogDir * a.SimJogSpeed * speedK * dt, a.Min, a.Max);
                }
                break;
        }

        // tốc độ đường đi (mm/s) từ độ dịch chuyển thực
        double dist = 0;
        for (int i = 0; i < n; i++) dist += Math.Pow(d.Axes[i] - before[i], 2);
        pathSpeed = dt > 0 ? Math.Sqrt(dist) / dt : 0;

        // thông số điện giả lập
        double load = Math.Min(1.0, pathSpeed / 150.0);
        double volt = 220 + 2 * Math.Sin(pathT * 3 + 1);
        double cur = 0.4 + 3.2 * load;
        double cos = 0.82 + 0.12 * load;
        double[] vals = { volt, cur, cos, volt * cur * cos, pathSpeed, n >= 3 ? 100.0 * (d.Axes[2] - cfg.Axes[2].Min) / (cfg.Axes[2].Max - cfg.Axes[2].Min) : 0 };
        for (int k = 0; k < d.Values.Length && k < vals.Length; k++) d.Values[k] = vals[k];

        if (Environment.TickCount64 - ctrlTick > 400) ctrlBits &= 0xF0;
        byte status = 0;
        if (state != RobotState.Error) status |= 1;
        if (state == RobotState.Running) status |= 2;
        if (state == RobotState.Paused) status |= 16;
        if (state == RobotState.Error) status |= 8;

        d.State = state;
        d.AlarmCode = state == RobotState.Error ? cfg.Plc.ErrorAlarmCode : 0;
        d.Status = status;
        d.Control = ctrlBits;
        d.JogSpeedPercent = jogPercent;
        d.RawHex = "(mô phỏng - không có gói thô)";
    }

    public void Snapshot(RobotData dest)
    {
        lock (lk) dest.CopyFrom(d);
        dest.Connected = connected;
    }

    public void Send(PlcCommand cmd)
    {
        lock (lk)
        {
            ctrlTick = Environment.TickCount64;
            switch (cmd)
            {
                case PlcCommand.Start:
                    ctrlBits |= 1;
                    if (state == RobotState.Idle || state == RobotState.Paused) state = RobotState.Running;
                    break;
                case PlcCommand.Pause:
                    ctrlBits |= 2;
                    if (state == RobotState.Running || state == RobotState.Homing) state = RobotState.Paused;
                    break;
                case PlcCommand.Reset:
                    ctrlBits |= 4;
                    if (state == RobotState.Error || state == RobotState.Paused) state = RobotState.Idle;
                    break;
                case PlcCommand.Home:
                    ctrlBits |= 8;
                    if (state == RobotState.Idle || state == RobotState.Paused) state = RobotState.Homing;
                    break;
            }
        }
    }

    public void SetJogSpeedPercent(int percent) { lock (lk) jogPercent = Math.Clamp(percent, 1, 100); }

    public void SetTarget(double x, double y) { lock (lk) { targetX = x; targetY = y; } }

    public void Jog(int axis, int dir)
    {
        lock (lk)
        {
            jogAxis = dir == 0 ? -1 : axis;
            jogDir = dir;
        }
    }
}
