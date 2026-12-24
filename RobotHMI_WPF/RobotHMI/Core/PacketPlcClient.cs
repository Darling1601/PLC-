using System.IO;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace RobotHmi;

// ============================================================
//  PacketPlcClient.cs  -  Nói chuyện với PLC S7-1200 qua đúng gói tin TCP
//  của chương trình "ROBOT PLC_V20" (TSEND_C / TRCV_C). Số thực big-endian (chuẩn S7).
//
//  PLC -> PC   (DB "DATA TRUYỀN", PLC gửi 41 byte, DB dài 42)
//     0 Start Byte | 1 Control Byte | 2 Status Byte | 3 Serve Byte
//     4 X | 8 Y | 12 Z | 16 điện áp | 20 dòng điện | 24 cos fi | 28 công suất | 32 tốc độ | 36 độ mở van (Real)
//     40 End Byte
//
//  PC -> PLC   (DB "DATA NHẬN", PLC nhận 19 byte, DB dài 20)
//     0 Start Byte | 1 Control Byte
//     byte2: bit0 HMI ĐIỀU KHIỂN | bit1 X+ | bit2 X- | bit3 Y+ | bit4 Y- | bit5 Z+ | bit6 Z- | bit7 PAUSE
//     byte3: bit0 RESET TRỤC | bit1 SET HOME
//     4 TỐC ĐỘ JOG (Real) | 8 Status Byte | 9 Serve Byte | 10 TỌA ĐỘ X (Real) | 14 TỌA ĐỘ Y (Real) | 18 End Byte
//
//  Các offset trên đọc trực tiếp từ dự án TIA Portal.
// ============================================================
public sealed class PacketPlcClient : IPlcClient
{
    // ---- PLC -> PC ----
    const int TxStart = 0, TxControl = 1, TxStatus = 2;
    const int TxX = 4, TxY = 8, TxZ = 12, TxVolt = 16, TxCur = 20, TxCos = 24, TxPower = 28, TxSpeed = 32, TxValve = 36;
    const int TxEnd = 40, TxUsed = 41;

    // ---- PC -> PLC ----
    const int RxStart = 0, RxBits = 2, RxJogSpeed = 4, RxTargetX = 10, RxTargetY = 14, RxEnd = 18, RxUsed = 19;
    const int BitPause = 7, BitReset = 8, BitHome = 9;
    const int AliveTimeoutMs = 2000;

    readonly PlcConfig m;
    readonly int nAxes, nValues;
    readonly object lockObj = new();
    readonly object cmdLock = new();
    readonly RobotData latest;

    TcpClient? tcp;
    NetworkStream? ns;
    TcpListener? listener;
    Thread? th;
    volatile bool run, connected;

    // lệnh do HMI sở hữu
    ushort levelBits, pulseBits;
    long pulseTick;
    int speedPercent = 50;
    double targetX, targetY;

    byte startB, endB;
    bool learned, logged;
    readonly byte[] rx = new byte[4096];
    int rxLen;
    long lastRx = Environment.TickCount64 - 100000;

    public bool Connected => connected;
    public string Description =>
        $"TCP {m.Ip}:{m.Port}" + (m.Role == PacketRole.PcIsServer ? " (PC chờ PLC nối tới)" : "");
    public event Action<string>? Message;

    public PacketPlcClient(HmiConfig cfg)
    {
        m = cfg.Plc;
        nAxes = cfg.Axes.Count;
        nValues = cfg.Values.Count;
        latest = new RobotData(nAxes, nValues);
        startB = m.StartByte;
        endB = m.EndByte;
        targetX = m.TargetX;
        targetY = m.TargetY;
    }

    public void Connect()
    {
        if (run) return;
        run = true;
        th = new Thread(Loop) { IsBackground = true, Name = "PacketPLC" };
        th.Start();
    }

    public void Disconnect()
    {
        run = false;
        try { th?.Join(2000); } catch { }
        th = null;
        connected = false;
    }

    public void Dispose() => Disconnect();

    public void Snapshot(RobotData dest)
    {
        lock (lockObj) dest.CopyFrom(latest);
        lock (cmdLock) dest.JogSpeedPercent = speedPercent;
        dest.Connected = connected;
    }

    // ---------------- lệnh từ giao diện ----------------
    public void Send(PlcCommand cmd)
    {
        switch (cmd)
        {
            case PlcCommand.Start: if (m.StartBit >= 0 && m.StartBit < 16) Pulse(m.StartBit); break;
            case PlcCommand.Pause: Pulse(BitPause); break;
            case PlcCommand.Reset: Pulse(BitReset); break;
            case PlcCommand.Home: Pulse(BitHome); break;
        }
    }

    void Pulse(int bit)
    {
        lock (cmdLock)
        {
            pulseBits |= (ushort)(1 << bit);
            pulseTick = Environment.TickCount64;
        }
    }

    public void SetJogSpeedPercent(int percent)
    {
        lock (cmdLock) speedPercent = Math.Clamp(percent, 1, 100);
    }

    public void SetTarget(double x, double y)
    {
        lock (cmdLock) { targetX = x; targetY = y; }
    }

    public void Jog(int axis, int dir)
    {
        if (axis < 0 || axis > 2) return;   // gói tin chỉ có X, Y, Z
        ushort plus = (ushort)(1 << (1 + axis * 2));
        ushort minus = (ushort)(1 << (2 + axis * 2));
        lock (cmdLock)
        {
            levelBits = (ushort)(levelBits & ~(plus | minus));
            if (dir > 0) levelBits |= plus;
            else if (dir < 0) levelBits |= minus;
        }
    }

    // ---------------- luồng nền ----------------
    void Loop()
    {
        long lastSend = Environment.TickCount64 - 10000;
        while (run)
        {
            try
            {
                if (!EnsureLink()) { Thread.Sleep(10); continue; }

                long now = Environment.TickCount64;
                if (now - lastSend >= m.SendPeriodMs)
                {
                    lastSend = now;
                    byte[] f = BuildFrame();
                    ns!.Write(f, 0, f.Length);
                }

                ReadFrames();

                bool alive = Environment.TickCount64 - lastRx < AliveTimeoutMs;
                connected = alive;
                if (!alive)
                    lock (lockObj) latest.LastError = "Đã nối TCP nhưng chưa nhận được gói từ PLC (kiểm tra frameLength / LEN)";
                Thread.Sleep(10);
            }
            catch (Exception ex)
            {
                connected = false;
                lock (lockObj) latest.LastError = ex.Message;
                CloseSocket();
                Thread.Sleep(1000);
            }
        }

        // thoát: nhả hết bit jog/lệnh để PLC không bị kẹt
        try
        {
            if (ns != null)
            {
                lock (cmdLock) { levelBits = 0; pulseBits = 0; }
                byte[] f = BuildFrame();
                ns.Write(f, 0, f.Length);
            }
        }
        catch { }
        CloseSocket();
        try { listener?.Stop(); } catch { }
        listener = null;
        connected = false;
    }

    bool EnsureLink()
    {
        if (tcp != null && ns != null) return true;

        if (m.Role == PacketRole.PcIsClient)
        {
            var c = new TcpClient();
            var ar = c.BeginConnect(m.Ip, m.Port, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(1500))
            {
                c.Close();
                throw new TimeoutException($"Hết thời gian kết nối {m.Ip}:{m.Port}");
            }
            c.EndConnect(ar);
            Adopt(c);
            return true;
        }

        // PC là server: mở cổng và chờ PLC nối tới
        if (listener == null)
        {
            listener = new TcpListener(IPAddress.Any, m.Port);
            listener.Start();
        }
        for (int i = 0; i < 50 && run && !listener.Pending(); i++) Thread.Sleep(10);
        if (!listener.Pending())
        {
            lock (lockObj) latest.LastError = $"Đang chờ PLC nối tới cổng {m.Port}";
            return false;
        }
        Adopt(listener.AcceptTcpClient());
        return true;
    }

    void Adopt(TcpClient c)
    {
        c.NoDelay = true;
        c.ReceiveTimeout = 500;
        c.SendTimeout = 500;
        tcp = c;
        ns = c.GetStream();
        rxLen = 0;
        logged = false;
        lastRx = Environment.TickCount64 - 100000;
        Message?.Invoke("Đã mở kết nối TCP với PLC");
    }

    void CloseSocket()
    {
        try { ns?.Close(); } catch { }
        try { tcp?.Close(); } catch { }
        ns = null;
        tcp = null;
    }

    // ---------------- nhận ----------------
    void ReadFrames()
    {
        var c = tcp!;
        // phát hiện PLC đóng kết nối
        if (c.Client.Poll(0, SelectMode.SelectRead) && c.Client.Available == 0)
            throw new IOException("PLC đã đóng kết nối");

        int avail = c.Available;
        if (avail > 0)
        {
            if (rx.Length - rxLen <= 0) rxLen = 0;
            int n = ns!.Read(rx, rxLen, Math.Min(avail, rx.Length - rxLen));
            rxLen += n;
        }

        int fl = Math.Max(TxUsed, m.FrameLength);
        while (rxLen >= fl)
        {
            bool mark = m.CheckMarkers || learned;
            if (mark && (rx[TxStart] != startB || rx[TxEnd] != endB))
            {
                // lệch khung: trượt 1 byte để đồng bộ lại
                Buffer.BlockCopy(rx, 1, rx, 0, rxLen - 1);
                rxLen--;
                continue;
            }
            Parse(fl);
            Buffer.BlockCopy(rx, fl, rx, 0, rxLen - fl);
            rxLen -= fl;
        }
    }

    void Parse(int frameLen)
    {
        string hex = BitConverter.ToString(rx, 0, Math.Min(frameLen, TxUsed + 1));
        if (!logged)
        {
            logged = true;
            Message?.Invoke("Gói đầu tiên từ PLC: " + hex);
        }
        if (m.AutoLearnMarkers && !learned)
        {
            startB = rx[TxStart];
            endB = rx[TxEnd];
            learned = true;
            Message?.Invoke($"Đã học Start Byte = 0x{startB:X2}, End Byte = 0x{endB:X2}");
        }

        byte status = rx[TxStatus], control = rx[TxControl];
        double speed = F32(TxSpeed);

        var st = RobotState.Idle;
        int alarm = 0;
        if (m.BitError >= 0 && m.BitError < 8 && (status & (1 << m.BitError)) != 0)
        {
            st = RobotState.Error;
            alarm = m.ErrorAlarmCode;
        }
        else if (Math.Abs(speed) > m.RunSpeedThreshold) st = RobotState.Running;

        lock (lockObj)
        {
            latest.State = st;
            latest.AlarmCode = alarm;
            latest.Status = status;
            latest.Control = control;
            latest.RawHex = hex;

            double[] pos = { F32(TxX), F32(TxY), F32(TxZ) };
            for (int i = 0; i < nAxes && i < pos.Length; i++) latest.Axes[i] = pos[i];

            double[] vals = { F32(TxVolt), F32(TxCur), F32(TxCos), F32(TxPower), speed, F32(TxValve) };
            for (int k = 0; k < nValues && k < vals.Length; k++) latest.Values[k] = vals[k];
            latest.LastError = "";
        }
        lastRx = Environment.TickCount64;
    }

    double F32(int offset) => BinaryPrimitives.ReadSingleBigEndian(rx.AsSpan(offset, 4));

    // ---------------- gửi ----------------
    byte[] BuildFrame()
    {
        ushort bits;
        double speed, tx, ty;
        lock (cmdLock)
        {
            if (pulseBits != 0 && Environment.TickCount64 - pulseTick >= m.PulseMs) pulseBits = 0;
            bits = (ushort)(levelBits | pulseBits);
            speed = m.JogSpeedMax * speedPercent / 100.0;
            tx = targetX;
            ty = targetY;
        }
        var f = new byte[Math.Max(RxUsed, m.SendLength)];
        f[RxStart] = startB;
        f[RxBits] = (byte)(bits & 0xFF);
        f[RxBits + 1] = (byte)(bits >> 8);
        BinaryPrimitives.WriteSingleBigEndian(f.AsSpan(RxJogSpeed, 4), (float)speed);
        BinaryPrimitives.WriteSingleBigEndian(f.AsSpan(RxTargetX, 4), (float)tx);
        BinaryPrimitives.WriteSingleBigEndian(f.AsSpan(RxTargetY, 4), (float)ty);
        f[RxEnd] = endB;
        return f;
    }
}
