using System.Globalization;
using System.Windows.Media;

namespace RobotHmi;

/// <summary>Một hàng trục (X, Y, Z...) trên màn hình.</summary>
public sealed class AxisVM : ObservableObject
{
    public AxisConfig Config { get; }
    public int Index { get; }
    public string Name => Config.Name;
    public string Unit => Config.Unit;
    public double Min => Config.Min;
    public double Max => Config.Max;

    double val;
    public double Value { get => val; private set => Set(ref val, value); }

    string valueText = "-";
    public string ValueText { get => valueText; private set => Set(ref valueText, value); }

    Brush barBrush = Theme.AccentBrush;
    public Brush BarBrush { get => barBrush; private set => Set(ref barBrush, value); }

    public AxisVM(AxisConfig cfg, int index) { Config = cfg; Index = index; }

    public void Update(double v)
    {
        Value = v;
        ValueText = v.ToString("F" + Config.Decimals, CultureInfo.InvariantCulture) + " " + Config.Unit;
        double pn = (v - Config.Min) / (Config.Max - Config.Min);
        bool near = pn > 0.97 || (Config.Min < 0 && pn < 0.03);   // gần giới hạn hành trình -> màu cam
        BarBrush = near ? Theme.WarnBrush : Theme.AccentBrush;
    }
}

/// <summary>Một thẻ thông số (điện áp, dòng điện...).</summary>
public sealed class ValueVM : ObservableObject
{
    public ValueConfig Config { get; }
    public string Title => string.IsNullOrEmpty(Config.Unit) ? Config.Name : $"{Config.Name}  ({Config.Unit})";

    string text = "-";
    public string Text { get => text; private set => Set(ref text, value); }

    public ValueVM(ValueConfig cfg) { Config = cfg; }

    public void Update(double v) => Text = v.ToString("F" + Config.Decimals, CultureInfo.InvariantCulture);
}

/// <summary>Một đèn LED (1 bit).</summary>
public sealed class LedVM : ObservableObject
{
    readonly Brush onBrush;
    public string Label { get; }

    Brush fill = Theme.LedOffBrush;
    public Brush Fill { get => fill; private set => Set(ref fill, value); }

    public LedVM(string label, Brush onBrush) { Label = label; this.onBrush = onBrush; }

    public void Update(bool on) => Fill = on ? onBrush : Theme.LedOffBrush;
}
