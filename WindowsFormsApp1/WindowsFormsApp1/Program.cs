// PlcMonitor - bản cho .NET Framework 4.8 (C# 7.3), dùng trong project "Windows Forms App (.NET Framework)".
//
// Mô hình: PLC là SERVER (TSEND_C/TRCV_C, BỎ tick "Active connection establishment"),
//          PC là CLIENT (TcpClient) chủ động nối tới IP:cổng của PLC và tự nối lại.
//
//   PLC -> PC : DB1 "Data_gui"  41 byte  (TSEND_C, LEN = 41)
//   PC  -> PLC: DB2 "Data_nhan" 13 byte  (TRCV_C,  LEN = 13)
//
// Mọi số nhiều byte là BIG-ENDIAN (S7 lưu byte cao trước).
//
// CÁCH DÙNG: xóa toàn bộ nội dung Program.cs của template rồi dán file này vào.
// Form1 của template không dùng nữa, có thể xóa. Lưu file ở dạng UTF-8.

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PlcMonitor
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }

    }

    // Double-buffered panel to reduce flicker during custom drawing
    sealed class DoubleBufferedPanel : Panel
    {
        public DoubleBufferedPanel()
        {
            this.DoubleBuffered = true;
            this.SetStyle(System.Windows.Forms.ControlStyles.AllPaintingInWmPaint | System.Windows.Forms.ControlStyles.UserPaint |
                          System.Windows.Forms.ControlStyles.OptimizedDoubleBuffer, true);
            this.UpdateStyles();
        }
    }

    // ======================================================================
    //  Định nghĩa khung dữ liệu (phải khớp từng byte với DB trong TIA)
    // ======================================================================
    static class Protocol
    {
        // ---- DB1 "Data_gui" (PLC -> PC), 41 byte ----
        //  0: Start Byte    1: Control Byte   2: Status Byte   3: Serve Byte
        //  4..39: 9 giá trị 4 byte (pressure, volume, negative pressure, votage,
        //         current, cosfi, power, speed, valve open value), kiểu Real hoặc DInt
        //  40: End Byte
        public const int RxLen = 41;
        public const int ValueCount = 9;

        // ---- DB2 "Data_nhan" (PC -> PLC), 13 byte ----
        //  0: Start Byte   1: Control   2: Status   3: Serve
        //  4..7: Preset pressure   8..11: Preset volume   12: End Byte
        public const int TxLen = 13;

        public const byte StartByte = 27;   // 16#1B, đúng với giá trị khởi tạo trong DB
        public const byte EndByte = 0;      // đổi nếu bạn đặt giá trị khác cho End Byte

        public static readonly string[] RxNames =
        {
            "VỊ TRÍ HIỆN TẠI X", "VỊ TRÍ HIỆN TẠI Y", "VỊ TRÍ HIỆN TẠI Z", "votage", "current",
            "cosfi", "power", "speed", "valve open value"
        };

        // ---- Đọc/ghi số big-endian (thay cho BinaryPrimitives, không có trên .NET Framework) ----
        public static int ReadInt32BE(byte[] b, int off)
        {
            return (b[off] << 24) | (b[off + 1] << 16) | (b[off + 2] << 8) | b[off + 3];
        }

        public static float ReadSingleBE(byte[] b, int off)
        {
            byte[] t = new byte[4];
            Array.Copy(b, off, t, 0, 4);
            if (BitConverter.IsLittleEndian) Array.Reverse(t);
            return BitConverter.ToSingle(t, 0);
        }

        public static void WriteInt32BE(byte[] b, int off, int v)
        {
            b[off] = (byte)(v >> 24);
            b[off + 1] = (byte)(v >> 16);
            b[off + 2] = (byte)(v >> 8);
            b[off + 3] = (byte)v;
        }

        public static void WriteSingleBE(byte[] b, int off, float v) 
        {
            byte[] t = BitConverter.GetBytes(v);
            if (BitConverter.IsLittleEndian) Array.Reverse(t);
            Array.Copy(t, 0, b, off, 4);
        }

        /// <summary>Đọc giá trị thứ index (0..8) của khung nhận; real=true: Real, false: DInt.</summary>
        public static string FormatValue(byte[] f, int index, bool real)
        {
            int off = 4 + 4 * index;
            if (real)
                return ReadSingleBE(f, off).ToString("G7", CultureInfo.InvariantCulture);
            return ReadInt32BE(f, off).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>Đóng khung 13 byte gửi xuống PLC (DB2 Data_nhan).</summary>
        public static byte[] EncodeTx(byte control, byte status, byte serve,
                                      double pressure, double volume, bool real)
        {
            byte[] b = new byte[TxLen];
            b[0] = StartByte;
            b[1] = control;
            b[2] = status;
            b[3] = serve;
            if (real)
            {
                WriteSingleBE(b, 4, (float)pressure);
                WriteSingleBE(b, 8, (float)volume);
            }
            else
            {
                WriteInt32BE(b, 4, (int)Math.Round(pressure));
                WriteInt32BE(b, 8, (int)Math.Round(volume));
            }
            b[12] = EndByte;
            return b;
        }
    }

    // ======================================================================
    //  Lớp mạng: PC chủ động nối tới PLC, tự nối lại khi mất kết nối
    // ======================================================================
    // ============================================================
    // MAPPING LỆNH ROBOT - DB5 DATA NHAN
    // ============================================================

    static class RobotCommandMap
    {
        // Byte 2: Jog và Stop
        public const int JogXPlus = 1;
        public const int JogXMinus = 2;
        public const int JogYPlus = 3;
        public const int JogYMinus = 4;
        public const int JogZPlus = 5;
        public const int JogZMinus = 6;

        public const byte StopMask = 0x80;

        // Byte 3: Reset và Home
        public const byte ResetMask = 0x01;
        public const byte HomeMask = 0x02;

        public static byte BuildStatus(
            int activeJogBit,
            byte pulseMask)
        {
            byte result = pulseMask;

            if (activeJogBit >= 1 && activeJogBit <= 6)
            {
                result |= (byte)(1 << activeJogBit);
            }

            return result;
        }
    }
    sealed class PlcClient : IDisposable
    {
        const int ConnectTimeoutMs = 3000;
        const int ReconnectDelayMs = 2000;

        TcpClient _client;
        NetworkStream _stream;
        CancellationTokenSource _cts;
        readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);

        public event Action<string> Log;
        public event Action<bool> ConnectionChanged;   // true = vừa nối được, false = vừa mất kết nối
        public event Action<byte[]> FrameReceived;     // đúng 41 byte mỗi lần

        public void Start(string host, int port)
        {
            Stop();
            _cts = new CancellationTokenSource();
            Task ignored = RunLoop(host, port, _cts.Token);
        }

        public void Stop()
        {
            try { if (_cts != null) _cts.Cancel(); } catch { }
            _cts = null;
            CloseClient();
        }

        async Task RunLoop(string host, int port, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient c = new TcpClient();
                c.NoDelay = true;                              // tắt Nagle để gói nhỏ đi ngay
                bool connected = false;
                try
                {
                    Log?.Invoke($"Đang kết nối {host}:{port} ...");

                    // .NET Framework không có ConnectAsync nhận CancellationToken nên tự làm timeout.
                    Task connectTask = c.ConnectAsync(host, port);
                    Task first = await Task.WhenAny(connectTask, Task.Delay(ConnectTimeoutMs, ct));
                    if (ct.IsCancellationRequested) throw new OperationCanceledException();
                    if (first != connectTask) throw new TimeoutException("Hết thời gian chờ PLC trả lời");
                    await connectTask;                         // ném lại lỗi nếu nối thất bại

                    connected = true;
                    EnableKeepAlive(c);
                    _client = c;
                    _stream = c.GetStream();
                    Log?.Invoke("Đã kết nối PLC");
                    ConnectionChanged?.Invoke(true);
                    await ReadLoop(_stream, ct);               // chạy đến khi mất kết nối
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested) Log?.Invoke("Lỗi: " + ex.Message);
                }

                if (ReferenceEquals(_client, c)) CloseClient();
                else { try { c.Close(); } catch { } }

                if (ct.IsCancellationRequested) break;
                if (connected) ConnectionChanged?.Invoke(false);

                try { await Task.Delay(ReconnectDelayMs, ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        async Task ReadLoop(NetworkStream s, CancellationToken ct)
        {
            byte[] buf = new byte[Protocol.RxLen];
            while (!ct.IsCancellationRequested)
            {
                await ReadExactAsync(s, buf, ct);              // luôn đọc ĐỦ 41 byte
                FrameReceived?.Invoke((byte[])buf.Clone());
            }
        }

        // TCP là dòng byte: một lần ReadAsync có thể trả về nửa khung, nên phải đọc cho đủ.
        // Khi Stop() đóng socket thì ReadAsync ném lỗi và vòng đọc kết thúc.
        static async Task ReadExactAsync(NetworkStream s, byte[] buf, CancellationToken ct)
        {
            int n = 0;
            while (n < buf.Length)
            {
                int r = await s.ReadAsync(buf, n, buf.Length - n, ct);
                if (r == 0) throw new IOException("PLC đã đóng kết nối");
                n += r;
            }
        }

        // Giúp phát hiện kết nối "nửa mở" (rút dây mạng, PLC mất điện) sau vài giây (chỉ Windows).
        // Đây chỉ là lớp phụ; muốn chắc chắn vẫn cần heartbeat ở tầng ứng dụng.
        static void EnableKeepAlive(TcpClient c)
        {
            try
            {
                byte[] v = new byte[12];
                BitConverter.GetBytes(1u).CopyTo(v, 0);      // bật keep-alive
                BitConverter.GetBytes(5000u).CopyTo(v, 4);   // sau 5 s rảnh thì bắt đầu thăm dò
                BitConverter.GetBytes(2000u).CopyTo(v, 8);   // mỗi 2 s thăm dò một lần
                c.Client.IOControl(IOControlCode.KeepAliveValues, v, null);
            }
            catch { /* không hỗ trợ thì bỏ qua */ }
        }

        public async Task SendAsync(byte[] data)
        {
            NetworkStream s = _stream;
            if (s == null) throw new InvalidOperationException("Chưa có kết nối PLC");
            await _sendLock.WaitAsync();
            try
            {
                await s.WriteAsync(data, 0, data.Length);
                await s.FlushAsync();
            }
            finally { _sendLock.Release(); }
        }

        void CloseClient()
        {
            TcpClient c = _client;
            _client = null;
            _stream = null;
            try { if (c != null) c.Close(); } catch { }
        }

        public void Dispose()
        {
            Stop();
            _sendLock.Dispose();
        }
    }

    // ======================================================================
    //  Giao diện
    // ======================================================================
    sealed class MainForm : Form
    {
        readonly PlcClient _plc = new PlcClient();
        bool _running;
        int _rxCount;

        // --- thanh trên cùng
        readonly TextBox _ip = new TextBox { Text = "192.168.0.1", Width = 120 };
        readonly NumericUpDown _port = new NumericUpDown { Minimum = 1, Maximum = 65535, Value = 2000, Width = 70 };
        readonly Button _btnConnect = new Button { Text = "Kết nối", AutoSize = true };
        readonly Label _lblConn = new Label { Text = "Chưa kết nối", AutoSize = true, ForeColor = Color.Firebrick, Margin = new Padding(12, 6, 12, 0) };
        readonly CheckBox _rxReal = new CheckBox { Text = "Nhận: giá trị là Real (bỏ tick = DInt)", Checked = true, AutoSize = true };
        readonly CheckBox _txReal = new CheckBox
        {
            Text = "Gửi: REAL (bỏ tick = DInt)",
            Checked = true,
            AutoSize = true
        };

        // --- PLC -> PC
        readonly TextBox _rxStart = RO(), _rxControl = RO(), _rxStatus = RO(), _rxServe = RO(), _rxEnd = RO();
        readonly TextBox[] _rxVals = new TextBox[Protocol.ValueCount];
        readonly TextBox _rxHex = new TextBox { ReadOnly = true, Multiline = true, Height = 60, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };
        readonly Label _lblStat = new Label { AutoSize = true, Text = "Chưa nhận khung nào" };

        // --- PC -> PLC
        readonly NumericUpDown _txControl = ByteBox(), _txStatus = ByteBox(), _txServe = ByteBox();
        // input boxes for coordinates X and Y; values only accepted on Enter
        readonly TextBox _txX = new TextBox { Text = "0", Dock = DockStyle.Fill };
        readonly TextBox _txY = new TextBox { Text = "0", Dock = DockStyle.Fill };
        // backing numeric values used when sending to PLC (updated only on Enter)
        double _txXVal = 0.0;
        double _txYVal = 0.0;
        readonly Button _btnSend = new Button { Text = "Gửi 1 lần", AutoSize = true };
        readonly CheckBox _chkPeriodic = new CheckBox { Text = "Gửi định kỳ mỗi", AutoSize = true };
        readonly NumericUpDown _periodMs = new NumericUpDown { Minimum = 20, Maximum = 10000, Value = 200, Width = 70 };
        readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer();
        readonly TextBox _txHex = new TextBox { ReadOnly = true, Dock = DockStyle.Fill };

        // --- nhật ký
        readonly TextBox _log = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill };

        // --- tabs & simple chart (custom drawing to avoid extra references)
        TabControl _tabs;
        Panel _chartPanel;
        // panning state
        bool _panning = false;
        Point _panStart;
        double _panStartOffsetSeconds = 0;
        double _panOffsetSeconds = 0; // 0 = follow latest, >0 = show older history
        readonly System.Collections.Generic.List<Tuple<DateTime, double>> _dX = new System.Collections.Generic.List<Tuple<DateTime, double>>();
        readonly System.Collections.Generic.List<Tuple<DateTime, double>> _dY = new System.Collections.Generic.List<Tuple<DateTime, double>>();
        readonly System.Collections.Generic.List<Tuple<DateTime, double>> _dZ = new System.Collections.Generic.List<Tuple<DateTime, double>>();
        readonly int _maxPoints = 300; // max points to keep on chart
        double _zoom = 1.0; // 1.0 = normal, <1 zoom in, >1 zoom out
        // chart sampling
        readonly System.Windows.Forms.Timer _chartTimer = new System.Windows.Forms.Timer();
        readonly NumericUpDown _chartInterval = new NumericUpDown { Minimum = 50, Maximum = 2000, Value = 300, Width = 70 };
        double _lastX, _lastY, _lastZ;
        bool _hasNewChartValue;
        readonly object _lastLock = new object();
        // ============================================================
        // ROBOT CONTROL
        // ============================================================

        readonly CheckBox _chkEnableRobotControl =
            new CheckBox
            {
                Text = "Cho phép điều khiển robot",
                AutoSize = true
            };

        // DB5.DBD4 là REAL đưa vào Velocity của MC_MoveJog.
        // Giới hạn giao diện tạm thời 0.1 - 10.0.
        // Đơn vị và giới hạn thực tế phải đối chiếu với TO/Drive.
        readonly NumericUpDown _jogSpeed =
            new NumericUpDown
            {
                Minimum = 0.1m,
                Maximum = 10.0m,
                Value = 1.0m,
                DecimalPlaces = 1,
                Increment = 0.5m,
                Width = 90
            };

        readonly Button _btnStopCycle =
            new Button { Text = "STOP CYCLE", Width = 130, Height = 42 };

        readonly Button _btnResetAxes =
            new Button { Text = "RESET 3 TRỤC", Width = 130, Height = 42 };

        readonly Button _btnHomeAxes =
            new Button { Text = "HOME 3 TRỤC", Width = 130, Height = 42 };

        readonly System.Windows.Forms.Timer _jogTimer =
            new System.Windows.Forms.Timer();

        readonly System.Windows.Forms.Timer _rxWatchdogTimer =
            new System.Windows.Forms.Timer();

        readonly System.Collections.Generic.List<Button> _jogButtons =
            new System.Collections.Generic.List<Button>();

        int _activeJogBit = 0;

        byte _pulseStatusMask = 0;
        byte _pulseServeMask = 0;

        bool _pulseBusy = false;
        bool _connected = false;

        DateTime _connectedAt = DateTime.MinValue;
        DateTime _lastFrameAt = DateTime.MinValue;

        // ============================================================
        // ROBOT MONITOR
        // ============================================================

        readonly Label _mX = new Label { Text = "---", AutoSize = true };
        readonly Label _mY = new Label { Text = "---", AutoSize = true };
        readonly Label _mZ = new Label { Text = "---", AutoSize = true };

        readonly Label _mVoltage = new Label { Text = "---", AutoSize = true };
        readonly Label _mCurrent = new Label { Text = "---", AutoSize = true };
        readonly Label _mCosFi = new Label { Text = "---", AutoSize = true };
        readonly Label _mPower = new Label { Text = "---", AutoSize = true };
        readonly Label _mSpeed = new Label { Text = "---", AutoSize = true };
        readonly Label _mValve = new Label { Text = "---", AutoSize = true };

        readonly Label _mHeader = new Label
        {
            Text = "Chưa nhận dữ liệu",
            AutoSize = true
        };

        readonly Label _mLastUpdate = new Label
        {
            Text = "Chưa có dữ liệu",
            AutoSize = true
        };

        // ============================================================
        // ALARM & WARNING
        // ============================================================

        readonly DataGridView _alarmGrid = new DataGridView
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            RowHeadersVisible = false,
            AutoSizeColumnsMode =
                DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode =
                DataGridViewSelectionMode.FullRowSelect
        };

        readonly System.Collections.Generic.Dictionary<string, bool>
            _alarmStates =
            new System.Collections.Generic.Dictionary<string, bool>();
        public MainForm()
        {
            Text = "Kiểm tra truyền thông PLC ↔ PC  (PLC là server, PC là client)";
            Width = 1000;
            Height = 720;
            Font = new Font("Segoe UI", 9f);

            // ---- hàng trên cùng
            FlowLayoutPanel top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
            top.Controls.Add(new Label { Text = "IP PLC:", AutoSize = true, Margin = new Padding(0, 6, 4, 0) });
            top.Controls.Add(_ip);
            top.Controls.Add(new Label { Text = "Cổng:", AutoSize = true, Margin = new Padding(8, 6, 4, 0) });
            top.Controls.Add(_port);
            top.Controls.Add(_btnConnect);
            top.Controls.Add(_lblConn);
            top.Controls.Add(_rxReal);
            top.Controls.Add(_txReal);
            // chart refresh controls
            top.Controls.Add(new Label { Text = "Chart ms:", AutoSize = true, Margin = new Padding(12, 6, 4, 0) });
            top.Controls.Add(_chartInterval);

            // ---- nhóm nhận (PLC -> PC)
            TableLayoutPanel rxTable = NewTable();
            AddRow(rxTable, "Start Byte", _rxStart);
            AddRow(rxTable, "Control Byte", _rxControl);
            AddRow(rxTable, "Status Byte", _rxStatus);
            AddRow(rxTable, "Serve Byte", _rxServe);
            for (int i = 0; i < Protocol.ValueCount; i++)
            {
                _rxVals[i] = RO();
                AddRow(rxTable, Protocol.RxNames[i], _rxVals[i]);
            }
            AddRow(rxTable, "End Byte", _rxEnd);
            AddRow(rxTable, "Hex thô", _rxHex);
            AddRow(rxTable, "", _lblStat);
            GroupBox rxGroup = new GroupBox { Text = "PLC → PC   (DB1 Data_gui, 41 byte)", Dock = DockStyle.Fill };
            rxGroup.Controls.Add(rxTable);

            // ---- nhóm gửi (PC -> PLC)
            TableLayoutPanel txTable = NewTable();
            AddRow(txTable, "Start Byte", new Label { Text = Protocol.StartByte.ToString(), AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
            AddRow(txTable, "Control Byte", _txControl);
            AddRow(txTable, "Status Byte", _txStatus);
            AddRow(txTable, "Serve Byte", _txServe);
            AddRow(
    txTable,
    "REAL 1 - DB5.DBD4",
    _txX);

            AddRow(
                txTable,
                "REAL 2 - DB5.DBD8",
                _txY);
            AddRow(txTable, "End Byte", new Label { Text = Protocol.EndByte.ToString(), AutoSize = true, Margin = new Padding(3, 6, 3, 3) });
            FlowLayoutPanel sendRow = new FlowLayoutPanel { AutoSize = true };
            sendRow.Controls.Add(_btnSend);
            sendRow.Controls.Add(_chkPeriodic);
            sendRow.Controls.Add(_periodMs);
            sendRow.Controls.Add(new Label { Text = "ms", AutoSize = true, Margin = new Padding(0, 6, 0, 0) });
            AddRow(txTable, "", sendRow);
            AddRow(txTable, "Hex vừa gửi", _txHex);
            GroupBox txGroup = new GroupBox { Text = "PC → PLC   (DB2 Data_nhan, 13 byte)", Dock = DockStyle.Fill };
            txGroup.Controls.Add(txTable);

            // wire Enter handling: update backing values only when user finishes editing and presses Enter
            _txX.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    try { _txXVal = ParseDouble(_txX.Text); }
                    catch { /* ignore parse errors */ }
                    e.SuppressKeyPress = true; // prevent ding
                }
            };
            _txY.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    try { _txYVal = ParseDouble(_txY.Text); }
                    catch { /* ignore parse errors */ }
                    e.SuppressKeyPress = true;
                }
            };

            // ---- bố cục chính
            TableLayoutPanel main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 75));
            main.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
            main.Controls.Add(rxGroup, 0, 0);
            main.Controls.Add(txGroup, 1, 0);
            main.Controls.Add(_log, 0, 1);
            main.SetColumnSpan(_log, 2);

            // create tabs: Monitor (existing UI) and Charts
            _tabs = new TabControl { Dock = DockStyle.Fill };
            var monitorTab = new TabPage("Monitor");
            monitorTab.Controls.Add(main);
            main.Dock = DockStyle.Fill;

            // setup chart tab (custom drawing)
            var chartsTab = new TabPage("Charts");
            _chartPanel = new DoubleBufferedPanel { Dock = DockStyle.Fill, BackColor = Color.White };
            _chartPanel.TabStop = true;
            _chartPanel.MouseEnter += (s, e) => { try { _chartPanel.Focus(); } catch { } };
            _chartPanel.MouseWheel += (s, e) =>
            {
                // mouse wheel: zoom in/out horizontally
                if (e.Delta > 0) _zoom = Math.Max(0.05, _zoom / 1.25);
                else _zoom = Math.Min(20.0, _zoom * 1.25);
                InvalidateChartPlot();
            };
            _chartPanel.DoubleClick += (s, e) => { _zoom = 1.0; InvalidateChartPlot(); };
            _chartPanel.Paint += (s, e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int w = _chartPanel.ClientSize.Width;
                int h = _chartPanel.ClientSize.Height;
                if (w <= 20 || h <= 20) return;

                // compute time range from data (use X series if available)
                var allX = _dX.Count > 0 ? _dX : _dY.Count > 0 ? _dY : _dZ;
                if (allX.Count == 0) return;
                DateTime t0 = allX[0].Item1;
                DateTime t1 = allX[allX.Count - 1].Item1;

                // prepare layout metrics
                int left = 50, right = 10, padTop = 10, bottom = 30;
                var plotW = w - left - right;
                var plotH = h - padTop - bottom;

                // horizontal compression policy:
                // try to compress (expand shown time span) up to maxCompressFactor to keep minimal pixel spacing
                int N = allX.Count;
                const int minPx = 2; // desired minimal pixel spacing between consecutive points
                const double maxCompressFactor = 5.0; // allow up to 5x compression
                double requiredWidth = (N - 1) * (double)minPx;
                // if even after max compression it's too wide, drop oldest points (shift left)
                double maxAllowedPoints = Math.Floor(plotW * maxCompressFactor / minPx) + 1;
                if (N > maxAllowedPoints)
                {
                    int keep = Math.Max(2, (int)maxAllowedPoints);
                    int remove = N - keep;
                    // remove oldest entries
                    if (remove > 0)
                    {
                        _dX.RemoveRange(0, remove);
                        _dY.RemoveRange(0, remove);
                        _dZ.RemoveRange(0, remove);
                        allX = _dX.Count > 0 ? _dX : _dY.Count > 0 ? _dY : _dZ;
                    }
                    N = allX.Count;
                }

                // recompute times
                t0 = allX[0].Item1;
                t1 = allX[allX.Count - 1].Item1;
                var span = t1 - t0;
                if (span.TotalSeconds <= 0) span = TimeSpan.FromSeconds(1);

                double scaleFactor = Math.Max(1.0, ((N - 1) * (double)minPx) / (double)plotW);
                scaleFactor = Math.Min(scaleFactor, maxCompressFactor);
                var scaledSpan = TimeSpan.FromTicks((long)(span.Ticks * scaleFactor * _zoom));
                DateTime xminDt = t1 - scaledSpan;
                double xmin = xminDt.ToOADate();
                double xmax = t1.ToOADate();

                // compute Y range
                double ymin = double.MaxValue, ymax = double.MinValue;
                Action<System.Collections.Generic.List<Tuple<DateTime,double>>> scan = list => { foreach(var p in list) { ymin = Math.Min(ymin, p.Item2); ymax = Math.Max(ymax, p.Item2); } };
                scan(_dX); scan(_dY); scan(_dZ);
                if (ymin == double.MaxValue) { ymin = 0; ymax = 1; }
                if (ymin == ymax) { ymin -= 1; ymax += 1; }

                // layout variables already computed above

                // draw grid
                using (var pen = new Pen(Color.LightGray))
                {
                    for (int i = 0; i <= 4; i++)
                    {
                        int yy = padTop + i * plotH / 4;
                        g.DrawLine(pen, left, yy, left + plotW, yy);
                    }
                }

                // helper to map
                Func<double, double> mapX = ox => left + (ox - xmin) / (xmax - xmin) * plotW;
                Func<double, double> mapY = oy => padTop + (1 - (oy - ymin) / (ymax - ymin)) * plotH;

                // draw series
                void drawList(System.Collections.Generic.List<Tuple<DateTime,double>> list, Color c)
                {
                    if (list.Count < 1) return;
                    using (var pen = new Pen(c, 2))
                    {
                        for (int i = 1; i < list.Count; i++)
                        {
                            double x0 = list[i - 1].Item1.ToOADate(); double y0 = list[i - 1].Item2;
                            double x1 = list[i].Item1.ToOADate(); double y1 = list[i].Item2;
                            g.DrawLine(pen, (float)mapX(x0), (float)mapY(y0), (float)mapX(x1), (float)mapY(y1));
                        }
                    }
                }

                drawList(_dX, Color.Red);
                drawList(_dY, Color.Green);
                drawList(_dZ, Color.Blue);

                // draw Y labels
                    using (var f = new Font(Font.FontFamily, 8))
                    using (var brush = new SolidBrush(Color.Black))
                    {
                        for (int i = 0; i <= 4; i++)
                        {
                            double vy = ymin + (ymax - ymin) * (4 - i) / 4.0;
                            string lbl = vy.ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
                            int yy = padTop + i * plotH / 4 - 6;
                            g.DrawString(lbl, f, brush, 2, yy);
                        }

                        // X labels (start and end)
                        g.DrawString(t0.ToString("HH:mm:ss"), f, brush, left, padTop + plotH + 2);
                        g.DrawString(t1.ToString("HH:mm:ss"), f, brush, left + plotW - 60, padTop + plotH + 2);
                    }

                // draw overlay: current Y min/max, zoom, points
                try
                {
                    using (var f2 = new Font(Font.FontFamily, 9, FontStyle.Bold))
                    using (var brush2 = new SolidBrush(Color.Black))
                    {
                        string info = $"Pts:{allX.Count} Zoom:{_zoom:0.##}";
                        string yinfo = $"Y: {ymin:G4} .. {ymax:G4}";
                        var sz = g.MeasureString(info, f2);
                        using (var bg = new SolidBrush(Color.FromArgb(200, Color.White)))
                        {
                            g.FillRectangle(bg, w - (int)sz.Width - 8, 4, (int)sz.Width + 6, (int)sz.Height + 4);
                        }
                        g.DrawString(info, f2, brush2, w - sz.Width - 6, 6);
                        g.DrawString(yinfo, f2, brush2, w - sz.Width - 6, 6 + sz.Height);
                    }
                }
                catch { }
            };
            chartsTab.Controls.Add(_chartPanel);

            // Tạo các trang mới
            TabPage robotTab = BuildRobotControlTab();

            TabPage robotMonitorTab =
                BuildRobotMonitorTab();

            TabPage alarmTab =
                BuildAlarmTab();

            // Giữ nguyên Monitor và Charts cũ
            _tabs.TabPages.Add(monitorTab);

            _tabs.TabPages.Add(robotTab);

            _tabs.TabPages.Add(robotMonitorTab);

            _tabs.TabPages.Add(alarmTab);

            _tabs.TabPages.Add(chartsTab);

            Controls.Add(_tabs);   // add tab control (fills form)

            Controls.Add(top);    // then add top bar
            _btnSend.Enabled = false;
            SetRobotButtons();
            // ---- sự kiện
            _btnConnect.Click += (s, e) => ToggleConnect();
            _btnSend.Click += async (s, e) => await SendFrameAsync();
            _chkPeriodic.CheckedChanged += (s, e) =>
            {
                _timer.Interval = (int)_periodMs.Value;
                _timer.Enabled = _chkPeriodic.Checked;
            };
            _timer.Tick += async (s, e) => await SendFrameAsync();

            _plc.Log += msg => UI(() =>
            {
                AppendLog(msg);

                if (msg.StartsWith("Lỗi:") ||
                    msg.StartsWith("Hết thời gian"))
                {
                    AddAlarmRow(
                        "WARNING",
                        "TCP",
                        msg);
                }
            });
            _plc.ConnectionChanged += ok => UI(() => OnConnection(ok));
            // ============================================================
            // ROBOT CONTROL EVENTS
            // ============================================================

            _chkEnableRobotControl.CheckedChanged +=
                async (s, e) =>
                {
                    if (_chkEnableRobotControl.Checked)
                    {
                        if (!_connected)
                        {
                            _chkEnableRobotControl.Checked = false;
                            return;
                        }

                        DialogResult result = MessageBox.Show(
                "Bạn đang bật quyền gửi lệnh điều khiển robot.\n\n" +
                "Chỉ tiếp tục khi vùng làm việc đã được kiểm tra " +
                "và các liên động PLC đã được xác nhận.\n\n" +
                "Đây không phải xác nhận an toàn phần cứng.",
                "Xác nhận điều khiển",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

                        if (result != DialogResult.Yes)
                        {
                            _chkEnableRobotControl.Checked = false;
                            return;
                        }
                    }
                    else
                    {
                        await EndJogAsync();
                    }

                    SetRobotButtons();
                };

            // STOP CYCLE
            _btnStopCycle.Click += async (s, e) =>
            {
                await SendPulseAsync(
                    RobotCommandMap.StopMask,
                    0,
                    "STOP CYCLE");
            };

            // RESET 3 TRỤC
            _btnResetAxes.Click += async (s, e) =>
            {
                await SendPulseAsync(
                    0,
                    RobotCommandMap.ResetMask,
                    "RESET 3 TRỤC");
            };

            // HOME 3 TRỤC
            _btnHomeAxes.Click += async (s, e) =>
            {
                await SendPulseAsync(
                    0,
                    RobotCommandMap.HomeMask,
                    "HOME 3 TRỤC");
            };

            // Duy trì Jog mỗi 100 ms
            _jogTimer.Interval = 100;

            _jogTimer.Tick += async (s, e) =>
            {
                if (!_connected ||
                    !_chkEnableRobotControl.Checked ||
                    _activeJogBit == 0)
                {
                    _jogTimer.Stop();
                    return;
                }

                try
                {
                    await SendRobotCommandFrameAsync();
                }
                catch (Exception ex)
                {
                    _jogTimer.Stop();
                    _activeJogBit = 0;

                    AddAlarmRow(
                        "CRITICAL",
                        "Jog",
                        "Lỗi duy trì lệnh Jog: " + ex.Message);
                }
            };

            // Theo dõi dữ liệu nhận
            _rxWatchdogTimer.Interval = 500;

            _rxWatchdogTimer.Tick += (s, e) =>
            {
                CheckReceiveWatchdog();
            };

            _rxWatchdogTimer.Start();
            // chart timer: sample latest values at interval to avoid excessive redraw
            _chartTimer.Interval = (int)_chartInterval.Value;
            _chartTimer.Tick += (s, e) => { SampleChartFromLast(); };
            _chartInterval.ValueChanged += (s, e) => { _chartTimer.Interval = (int)_chartInterval.Value; };
            _chartTimer.Start();

            _plc.FrameReceived += f => UI(() =>
            {
                // Khung lỗi thì không đưa dữ liệu lên biểu đồ
                if (!ShowFrame(f))
                    return;

                try
                {
                    bool real = _rxReal.Checked;

                    double vx = real
                        ? Protocol.ReadSingleBE(f, 4)
                        : Protocol.ReadInt32BE(f, 4);

                    double vy = real
                        ? Protocol.ReadSingleBE(f, 8)
                        : Protocol.ReadInt32BE(f, 8);

                    double vz = real
                        ? Protocol.ReadSingleBE(f, 12)
                        : Protocol.ReadInt32BE(f, 12);

                    lock (_lastLock)
                    {
                        _lastX = vx;
                        _lastY = vy;
                        _lastZ = vz;
                        _hasNewChartValue = true;
                    }
                }
                catch (Exception ex)
                {
                    AppendLog("Lỗi cập nhật Charts: " + ex.Message);
                }
            });
            // Khi mất focus, tự nhả nút Jog
            Deactivate += async (s, e) =>
            {
                await EndJogAsync();
            };
            FormClosing += (s, e) =>
            {
                _timer.Stop();
                _chartTimer.Stop();

                _jogTimer.Stop();
                _rxWatchdogTimer.Stop();

                // Xóa các bit điều khiển trước khi đóng ứng dụng
                _activeJogBit = 0;

                _pulseStatusMask = 0;
                _pulseServeMask = 0;

                if (_connected)
                {
                    try
                    {
                        byte[] releaseFrame = BuildRobotCommandFrame();

                        _plc.SendAsync(releaseFrame)
                            .GetAwaiter()
                            .GetResult();
                    }
                    catch { }
                }

                _plc.Dispose();
            };
        }

        // ------------------------------------------------------------------
        // ============================================================
        // TẠO TAB ROBOT CONTROL
        // ============================================================

        TabPage BuildRobotControlTab()
        {
            TabPage page = new TabPage("Robot Control");

            TableLayoutPanel root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(12)
            };

            root.RowStyles.Add(
                new RowStyle(SizeType.AutoSize));

            root.RowStyles.Add(
                new RowStyle(SizeType.AutoSize));

            root.RowStyles.Add(
                new RowStyle(SizeType.AutoSize));

            root.RowStyles.Add(
                new RowStyle(SizeType.Percent, 100));

            // Enable control + tốc độ
            FlowLayoutPanel setting = new FlowLayoutPanel
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                Padding = new Padding(3)
            };

            setting.Controls.Add(_chkEnableRobotControl);

            setting.Controls.Add(new Label
            {
                Text = "Jog Velocity:",
                AutoSize = true,
                Margin = new Padding(15, 6, 3, 3)
            });

            setting.Controls.Add(_jogSpeed);

            setting.Controls.Add(new Label
            {
                Text = "REAL - DB5.DBD4",
                AutoSize = true,
                ForeColor = Color.Gray,
                Margin = new Padding(5, 6, 3, 3)
            });

            // Nhóm Jog
            GroupBox jogGroup = new GroupBox
            {
                Text = "MANUAL JOG - GIỮ CHUỘT ĐỂ DI CHUYỂN",
                Dock = DockStyle.Fill,
                Height = 210,
                Padding = new Padding(10)
            };

            FlowLayoutPanel jogPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = true
            };

            jogPanel.Controls.Add(
                CreateJogButton("X +", RobotCommandMap.JogXPlus));

            jogPanel.Controls.Add(
                CreateJogButton("X -", RobotCommandMap.JogXMinus));

            jogPanel.Controls.Add(
                CreateJogButton("Y +", RobotCommandMap.JogYPlus));

            jogPanel.Controls.Add(
                CreateJogButton("Y -", RobotCommandMap.JogYMinus));

            jogPanel.Controls.Add(
                CreateJogButton("Z +", RobotCommandMap.JogZPlus));

            jogPanel.Controls.Add(
                CreateJogButton("Z -", RobotCommandMap.JogZMinus));

            jogGroup.Controls.Add(jogPanel);

            // Nhóm lệnh
            FlowLayoutPanel actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                Padding = new Padding(3)
            };

            actions.Controls.Add(_btnStopCycle);
            actions.Controls.Add(_btnResetAxes);
            actions.Controls.Add(_btnHomeAxes);

            Label note = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(800, 0),
                Text =
                    "Lưu ý: STOP CYCLE là dừng chuyển động có kiểm soát, " +
                    "không phải Emergency Stop. Khi Jog, phải giữ chuột. " +
                    "Không dùng chức năng này trên robot thật trước khi " +
                    "xác nhận liên động, giới hạn tốc độ và watchdog PLC.",
                ForeColor = Color.Firebrick
            };

            root.Controls.Add(setting, 0, 0);
            root.Controls.Add(jogGroup, 0, 1);
            root.Controls.Add(actions, 0, 2);
            root.Controls.Add(note, 0, 3);

            page.Controls.Add(root);

            return page;
        }

        // ============================================================
        // TẠO NÚT JOG
        // ============================================================

        Button CreateJogButton(string caption, int bit)
        {
            Button button = new Button
            {
                Text = caption,
                Width = 105,
                Height = 65,
                Font = new Font("Segoe UI", 11, FontStyle.Bold)
            };

            _jogButtons.Add(button);

            button.MouseDown += async (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    await BeginJogAsync(bit);
            };

            button.MouseUp += async (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    await EndJogAsync();
            };

            return button;
        }
        // ============================================================
        // TẠO TAB ROBOT MONITOR
        // ============================================================

        TabPage BuildRobotMonitorTab()
        {
            TabPage page = new TabPage("Robot Monitor");

            TableLayoutPanel root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(10)
            };

            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            GroupBox positionGroup = new GroupBox
            {
                Text = "VỊ TRÍ ROBOT",
                Dock = DockStyle.Fill,
                Height = 160
            };

            TableLayoutPanel positionTable = NewTable();

            AddRow(positionTable, "X", _mX);
            AddRow(positionTable, "Y", _mY);
            AddRow(positionTable, "Z", _mZ);

            positionGroup.Controls.Add(positionTable);

            GroupBox processGroup = new GroupBox
            {
                Text = "THÔNG SỐ VẬN HÀNH",
                Dock = DockStyle.Fill,
                Height = 250
            };

            TableLayoutPanel processTable = NewTable();

            AddRow(processTable, "Voltage", _mVoltage);
            AddRow(processTable, "Current", _mCurrent);
            AddRow(processTable, "CosFi", _mCosFi);
            AddRow(processTable, "Power", _mPower);
            AddRow(processTable, "Speed", _mSpeed);
            AddRow(processTable, "Valve Open", _mValve);

            processGroup.Controls.Add(processTable);

            GroupBox communicationGroup = new GroupBox
            {
                Text = "DỮ LIỆU TRẠNG THÁI PLC",
                Dock = DockStyle.Fill,
                Height = 100
            };

            FlowLayoutPanel statusPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.TopDown
            };

            statusPanel.Controls.Add(_mHeader);
            statusPanel.Controls.Add(_mLastUpdate);

            communicationGroup.Controls.Add(statusPanel);

            root.Controls.Add(positionGroup, 0, 0);
            root.Controls.Add(processGroup, 0, 1);
            root.Controls.Add(communicationGroup, 0, 2);

            page.Controls.Add(root);

            return page;
        }
        // ============================================================
        // TẠO TAB ALARM
        // ============================================================

        TabPage BuildAlarmTab()
        {
            TabPage page = new TabPage("Alarm & Warning");

            TableLayoutPanel root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Padding = new Padding(8)
            };

            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            FlowLayoutPanel top = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true
            };

            Button clear = new Button
            {
                Text = "Xóa lịch sử hiển thị",
                AutoSize = true
            };

            clear.Click += (s, e) =>
            {
                _alarmGrid.Rows.Clear();
            };

            top.Controls.Add(clear);

            _alarmGrid.Columns.Clear();

            _alarmGrid.Columns.Add("Time", "Thời gian");
            _alarmGrid.Columns.Add("Level", "Mức độ");
            _alarmGrid.Columns.Add("Source", "Nguồn");
            _alarmGrid.Columns.Add("Message", "Nội dung");

            _alarmGrid.Columns["Time"].FillWeight = 22;
            _alarmGrid.Columns["Level"].FillWeight = 15;
            _alarmGrid.Columns["Source"].FillWeight = 20;
            _alarmGrid.Columns["Message"].FillWeight = 43;

            root.Controls.Add(top, 0, 0);
            root.Controls.Add(_alarmGrid, 0, 1);

            page.Controls.Add(root);

            return page;
        }
        // ============================================================
        // QUẢN LÝ ALARM
        // ============================================================

        void AddAlarmRow(
            string level,
            string source,
            string message)
        {
            if (_alarmGrid == null || _alarmGrid.IsDisposed)
                return;

            int index = _alarmGrid.Rows.Add(
                DateTime.Now.ToString("HH:mm:ss.fff"),
                level,
                source,
                message);

            DataGridViewRow row = _alarmGrid.Rows[index];

            if (level == "ERROR" || level == "CRITICAL")
                row.DefaultCellStyle.BackColor = Color.MistyRose;

            else if (level == "WARNING")
                row.DefaultCellStyle.BackColor = Color.LemonChiffon;

            else
                row.DefaultCellStyle.BackColor = Color.Honeydew;

            if (_alarmGrid.Rows.Count > 1000)
                _alarmGrid.Rows.RemoveAt(0);

            _alarmGrid.FirstDisplayedScrollingRowIndex = index;
        }

        void SetAlarmState(
            string key,
            bool active,
            string level,
            string source,
            string activeMessage,
            string clearMessage)
        {
            bool wasActive = false;

            _alarmStates.TryGetValue(key, out wasActive);

            _alarmStates[key] = active;

            if (active && !wasActive)
            {
                AddAlarmRow(level, source, activeMessage);
                AppendLog("ALARM: " + activeMessage);
            }
            else if (!active && wasActive)
            {
                AddAlarmRow(
                    "INFO",
                    source,
                    clearMessage);
            }
        }
        void ToggleConnect()
        {
            if (!_running)
            {
                string host = _ip.Text.Trim();
                if (host.Length == 0)
                {
                    AppendLog("Chưa nhập IP của PLC");
                    return;
                }
                _connected = false;
                _btnSend.Enabled = false;
                SetRobotButtons();
                _plc.Start(host, (int)_port.Value);
                _running = true;
                _btnConnect.Text = "Ngắt";
                _ip.Enabled = false;
                _port.Enabled = false;
                SetConn("Đang kết nối...", Color.DarkOrange);
            }
            else
            {
                _plc.Stop();
                _connected = false;

                _jogTimer.Stop();

                _activeJogBit = 0;

                _pulseStatusMask = 0;
                _pulseServeMask = 0;

                _chkEnableRobotControl.Checked = false;

                SetRobotButtons();
                _running = false;
                _btnConnect.Text = "Kết nối";
                _ip.Enabled = true;
                _port.Enabled = true;
                SetConn("Chưa kết nối", Color.Firebrick);
                AppendLog("Đã ngắt kết nối");
            }
        }

        void OnConnection(bool ok)
        {
            if (!_running)
                return;

            _connected = ok;

            if (ok)
            {
                _connectedAt = DateTime.Now;
                _lastFrameAt = DateTime.MinValue;

                SetConn(
                    "PLC đã kết nối",
                    Color.Green);

                _btnSend.Enabled = true;

                SetAlarmState(
                    "communication",
                    false,
                    "WARNING",
                    "TCP",
                    "Mất kết nối PLC",
                    "Đã kết nối lại PLC");

                SetRobotButtons();

                // Khi kết nối lại, gửi trạng thái không giữ Jog
                Task ignored = ClearRobotCommandsAsync();
            }
            else
            {
                bool jogWasActive = _activeJogBit != 0;

                _jogTimer.Stop();

                _activeJogBit = 0;

                _pulseStatusMask = 0;
                _pulseServeMask = 0;

                _chkEnableRobotControl.Checked = false;

                _btnSend.Enabled = false;

                SetConn(
                    "Mất kết nối - đang thử lại...",
                    Color.DarkOrange);

                SetAlarmState(
                    "communication",
                    true,
                    "WARNING",
                    "TCP",
                    "Mất kết nối với PLC",
                    "Đã kết nối lại PLC");

                if (jogWasActive)
                {
                    AddAlarmRow(
                        "CRITICAL",
                        "Robot Control",
                        "Mất kết nối khi đang giữ Jog. " +
                        "PLC phải có watchdog để tự nhả Jog.");
                }

                SetRobotButtons();
            }
        }

        async Task ClearRobotCommandsAsync()
        {
            try
            {
                await SendRobotCommandFrameAsync();
            }
            catch (Exception ex)
            {
                AddAlarmRow(
                    "WARNING",
                    "TCP",
                    "Không gửi được khung nhả lệnh sau kết nối lại: " +
                    ex.Message);
            }
        }

        // ============================================================
        // HIỂN THỊ DỮ LIỆU PLC
        // ============================================================

        bool ShowFrame(byte[] f)
        {
            if (f == null || f.Length != Protocol.RxLen)
            {
                SetAlarmState(
                    "frame_length",
                    true,
                    "ERROR",
                    "Protocol",
                    "Khung dữ liệu không đủ 41 byte",
                    "Độ dài khung đã bình thường");

                return false;
            }

            _rxCount++;

            _rxHex.Text = Hex(f);

            _rxStart.Text = f[0].ToString();
            _rxControl.Text = f[1].ToString();
            _rxStatus.Text = f[2].ToString();
            _rxServe.Text = f[3].ToString();

            bool startOk = f[0] == Protocol.StartByte;

            bool endOk =
                f[Protocol.RxLen - 1] == Protocol.EndByte;

            SetAlarmState(
                "start_byte",
                !startOk,
                "ERROR",
                "Protocol",
                "Sai Start Byte",
                "Start Byte đã đúng");

            SetAlarmState(
                "end_byte",
                !endOk,
                "ERROR",
                "Protocol",
                "Sai End Byte",
                "End Byte đã đúng");

            if (!startOk || !endOk)
            {
                _lblStat.Text =
                    "Khung không hợp lệ - không cập nhật dữ liệu";

                _lblStat.ForeColor = Color.Firebrick;

                return false;
            }

            bool real = _rxReal.Checked;
            bool valuesValid = true;

            for (int i = 0; i < Protocol.ValueCount; i++)
            {
                _rxVals[i].Text =
                    Protocol.FormatValue(f, i, real);

                if (real)
                {
                    float value =
                        Protocol.ReadSingleBE(f, 4 + 4 * i);

                    if (float.IsNaN(value) ||
                        float.IsInfinity(value))
                    {
                        valuesValid = false;
                    }
                }
            }

            SetAlarmState(
                "invalid_real",
                !valuesValid,
                "ERROR",
                "Data",
                "Có giá trị REAL không hợp lệ (NaN/Infinity)",
                "Các giá trị REAL đã hợp lệ");

            _rxEnd.Text = f[Protocol.RxLen - 1].ToString();

            _lastFrameAt = DateTime.Now;

            SetAlarmState(
                "rx_timeout",
                false,
                "WARNING",
                "Data Receive",
                "Không nhận được dữ liệu PLC",
                "Đã nhận lại dữ liệu PLC");

            _lblStat.Text =
                "Đã nhận " + _rxCount +
                " khung - Start/End Byte đúng";

            _lblStat.ForeColor =
                valuesValid ? Color.Green : Color.DarkOrange;

            UpdateRobotMonitor(f);

            return valuesValid;
        }
        void UpdateRobotMonitor(byte[] f)
        {
            bool real = _rxReal.Checked;

            _mX.Text = Protocol.FormatValue(f, 0, real);
            _mY.Text = Protocol.FormatValue(f, 1, real);
            _mZ.Text = Protocol.FormatValue(f, 2, real);

            _mVoltage.Text = Protocol.FormatValue(f, 3, real);
            _mCurrent.Text = Protocol.FormatValue(f, 4, real);
            _mCosFi.Text = Protocol.FormatValue(f, 5, real);
            _mPower.Text = Protocol.FormatValue(f, 6, real);
            _mSpeed.Text = Protocol.FormatValue(f, 7, real);
            _mValve.Text = Protocol.FormatValue(f, 8, real);

            _mHeader.Text =
                "Control: 0x" + f[1].ToString("X2") +
                " | Status: 0x" + f[2].ToString("X2") +
                " | Serve: 0x" + f[3].ToString("X2") +
                " (chưa giải mã trạng thái robot)";

            _mLastUpdate.Text =
                "Cập nhật lần cuối: " +
                DateTime.Now.ToString("HH:mm:ss.fff");
        }
        void CheckReceiveWatchdog()
        {
            if (!_connected ||
                _connectedAt == DateTime.MinValue)
                return;

            DateTime referenceTime =
                _lastFrameAt == DateTime.MinValue
                ? _connectedAt
                : _lastFrameAt;

            bool timeout =
                (DateTime.Now - referenceTime).TotalSeconds > 3.0;

            SetAlarmState(
                "rx_timeout",
                timeout,
                "WARNING",
                "Data Receive",
                "Quá 3 giây không nhận được khung DB1 từ PLC",
                "Đã nhận lại khung DB1 từ PLC");
        }
        void UpdateChart(byte[] f)
        {
            try
            {
                bool real = _rxReal.Checked;
                DateTime now = DateTime.Now;
                double vx = real ? Protocol.ReadSingleBE(f, 4) : Protocol.ReadInt32BE(f, 4);
                double vy = real ? Protocol.ReadSingleBE(f, 8) : Protocol.ReadInt32BE(f, 8);
                double vz = real ? Protocol.ReadSingleBE(f, 12) : Protocol.ReadInt32BE(f, 12);

                _dX.Add(Tuple.Create(now, vx));
                _dY.Add(Tuple.Create(now, vy));
                _dZ.Add(Tuple.Create(now, vz));

                // keep only recent points
                while (_dX.Count > _maxPoints)
                {
                    _dX.RemoveAt(0);
                    _dY.RemoveAt(0);
                    _dZ.RemoveAt(0);
                }

                InvalidateChartPlot();
            }
            catch { }
        }

        void SampleChartFromLast()
        {
            double vx, vy, vz;
            bool has;
            lock (_lastLock)
            {
                has = _hasNewChartValue;
                vx = _lastX; vy = _lastY; vz = _lastZ;
                _hasNewChartValue = false;
            }
            if (!has) return;
            try
            {
                DateTime now = DateTime.Now;
                _dX.Add(Tuple.Create(now, vx));
                _dY.Add(Tuple.Create(now, vy));
                _dZ.Add(Tuple.Create(now, vz));
                while (_dX.Count > _maxPoints)
                {
                    _dX.RemoveAt(0);
                    _dY.RemoveAt(0);
                    _dZ.RemoveAt(0);
                }
                InvalidateChartPlot();
            }
            catch { }
        }

        void InvalidateChartPlot()
        {
            if (_chartPanel == null) return;
            int left = 50, right = 10, padTop = 10, bottom = 30;
            int w = _chartPanel.ClientSize.Width;
            int h = _chartPanel.ClientSize.Height;
            int plotW = Math.Max(1, w - left - right);
            int plotH = Math.Max(1, h - padTop - bottom);
            var r = new Rectangle(left, padTop, plotW, plotH);
            try { _chartPanel.Invalidate(r); } catch { _chartPanel.Invalidate(); }
        }

        // Lỗi gửi (ví dụ chưa có kết nối) sẽ tự tắt chế độ gửi định kỳ để khỏi tràn nhật ký.
        async Task SendFrameAsync()
        {
            try
            {
                if (_activeJogBit != 0 ||_pulseStatusMask != 0 ||_pulseServeMask != 0)
                {
                    await SendRobotCommandFrameAsync();
                    return;
                }
                // use backing values updated only when user presses Enter in the text boxes
                byte[] frame = Protocol.EncodeTx(
                    (byte)_txControl.Value, (byte)_txStatus.Value, (byte)_txServe.Value,
                    _txXVal, _txYVal, _txReal.Checked);
                await _plc.SendAsync(frame);
                _txHex.Text = Hex(frame);
            }
            catch (Exception ex)
            {
                AppendLog("Lỗi gửi: " + ex.Message);
                if (_chkPeriodic.Checked) _chkPeriodic.Checked = false;
            }
        }

        // ------------------------------------------------------------------
        void SetConn(string text, Color color)
        {
            _lblConn.Text = text;
            _lblConn.ForeColor = color;
        }

        void AppendLog(string s)
        {
            _log.AppendText(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + Environment.NewLine);
        }

        void UI(Action a)
        {
            if (IsDisposed) return;
            try
            {
                if (InvokeRequired) BeginInvoke(a);
                else a();
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        static double ParseDouble(string s)
        {
            return double.Parse(s.Trim().Replace(',', '.'), CultureInfo.InvariantCulture);
        }

        static string Hex(byte[] b)
        {
            return BitConverter.ToString(b).Replace('-', ' ');
        }

        static TextBox RO()
        {
            return new TextBox { ReadOnly = true, Dock = DockStyle.Fill };
        }

        static NumericUpDown ByteBox()
        {
            return new NumericUpDown { Minimum = 0, Maximum = 255, Width = 80 };
        }

        static TableLayoutPanel NewTable()
        {
            TableLayoutPanel t = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoScroll = true };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return t;
        }

        static void AddRow(TableLayoutPanel t, string label, Control c)
        {
            int row = t.RowStyles.Count;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            t.RowCount = row + 1;
            t.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) }, 0, row);
            t.Controls.Add(c, 1, row);
        }
        // ============================================================
        // ĐÓNG GÓI LỆNH ROBOT
        // ============================================================

        byte[] BuildRobotCommandFrame()
        {
            byte status = RobotCommandMap.BuildStatus(
                _activeJogBit,
                _pulseStatusMask);

            byte serve = _pulseServeMask;

            // DB5.DBD4 là REAL tốc độ Jog.
            // REAL thứ hai được giữ theo giá trị phụ hiện tại.
            return Protocol.EncodeTx(
                (byte)_txControl.Value,
                status,
                serve,
                (double)_jogSpeed.Value,
                _txYVal,
                true);
        }

        // ============================================================
        // GỬI KHUNG LỆNH ROBOT
        // ============================================================

        async Task SendRobotCommandFrameAsync()
        {
            if (!_connected)
                throw new InvalidOperationException(
                    "Chưa kết nối PLC");

            byte[] frame = BuildRobotCommandFrame();

            await _plc.SendAsync(frame);

            _txStatus.Value = RobotCommandMap.BuildStatus(
                _activeJogBit,
                _pulseStatusMask);

            _txServe.Value = _pulseServeMask;

            _txHex.Text = Hex(frame);
        }

        // ============================================================
        // BẮT ĐẦU JOG
        // ============================================================

        async Task BeginJogAsync(int bit)
        {
            if (!_connected)
                return;

            if (!_chkEnableRobotControl.Checked)
                return;

            // Không cho phép đồng thời hai hướng Jog
            if (_activeJogBit != 0)
                return;

            _activeJogBit = bit;

            try
            {
                await SendRobotCommandFrameAsync();

                // Duy trì khung khi đang giữ chuột
                _jogTimer.Start();

                AppendLog(
                    "Bắt đầu Jog: " + GetJogName(bit));
            }
            catch (Exception ex)
            {
                _activeJogBit = 0;
                _jogTimer.Stop();

                AddAlarmRow(
                    "ERROR",
                    "Robot Control",
                    "Không gửi được lệnh Jog: " + ex.Message);
            }
        }

        // ============================================================
        // KẾT THÚC JOG
        // ============================================================

        async Task EndJogAsync()
        {
            if (_activeJogBit == 0)
                return;

            int previousBit = _activeJogBit;

            // Nhả trạng thái trước khi gửi
            _activeJogBit = 0;

            _jogTimer.Stop();

            if (!_connected)
                return;

            try
            {
                await SendRobotCommandFrameAsync();

                AppendLog(
                    "Nhả Jog: " + GetJogName(previousBit));
            }
            catch (Exception ex)
            {
                AddAlarmRow(
                    "CRITICAL",
                    "Robot Control",
                    "Không gửi được lệnh nhả Jog: " + ex.Message);
            }
        }

        string GetJogName(int bit)
        {
            switch (bit)
            {
                case 1: return "X+";
                case 2: return "X-";
                case 3: return "Y+";
                case 4: return "Y-";
                case 5: return "Z+";
                case 6: return "Z-";
                default: return "Unknown";
            }
        }

        // ============================================================
        // STOP / RESET / HOME - GỬI DẠNG XUNG
        // ============================================================

        async Task SendPulseAsync(
            byte statusMask,
            byte serveMask,
            string commandName)
        {
            if (!_connected)
            {
                AddAlarmRow(
                    "WARNING",
                    "Robot Control",
                    "Chưa kết nối PLC để gửi " + commandName);

                return;
            }

            if (_pulseBusy)
                return;

            _pulseBusy = true;

            try
            {
                // Nếu đang Jog thì phải nhả trước
                await EndJogAsync();

                _pulseStatusMask = statusMask;
                _pulseServeMask = serveMask;

                // Gửi cạnh lên
                await SendRobotCommandFrameAsync();

                // Duy trì xung một khoảng thời gian
                await Task.Delay(180);

                // Gửi cạnh xuống
                _pulseStatusMask = 0;
                _pulseServeMask = 0;

                await SendRobotCommandFrameAsync();

                AppendLog("Đã gửi lệnh: " + commandName);
            }
            catch (Exception ex)
            {
                _pulseStatusMask = 0;
                _pulseServeMask = 0;

                // Cố gắng gửi khung nhả lệnh nếu vẫn còn kết nối
                try
                {
                    if (_connected)
                        await SendRobotCommandFrameAsync();
                }
                catch { }

                AddAlarmRow(
                    "ERROR",
                    "Robot Control",
                    commandName + ": " + ex.Message);
            }
            finally
            {
                _pulseStatusMask = 0;
                _pulseServeMask = 0;
                _pulseBusy = false;
            }
        }

        // ============================================================
        // TRẠNG THÁI ENABLE GIAO DIỆN
        // ============================================================

        void SetRobotButtons()
        {
            bool controlEnabled =
                _connected && _chkEnableRobotControl.Checked;

            _chkEnableRobotControl.Enabled = _connected;

            _jogSpeed.Enabled = controlEnabled;

            foreach (Button button in _jogButtons)
                button.Enabled = controlEnabled;

            _btnHomeAxes.Enabled = controlEnabled;
            _btnResetAxes.Enabled = controlEnabled;

            // Stop Cycle luôn khả dụng khi đang kết nối
            _btnStopCycle.Enabled = _connected;
        }
    }
}
