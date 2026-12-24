using System.Windows.Media;

namespace RobotHmi;

// ============================================================
//  Theme.cs  -  Bảng màu của giao diện. Màu đọc từ mục "theme" trong hmi.config.json.
//  XAML dùng:  {x:Static local:Theme.PanelBrush}
//  Muốn thêm màu mới: thêm 1 dòng "public static readonly SolidColorBrush XxxBrush = Make(...)".
// ============================================================
public static class Theme
{
    static readonly ThemeConfig C = ConfigStore.Current.Theme;

    public static readonly SolidColorBrush BgBrush = Make(C.Background, "#0D1218");
    public static readonly SolidColorBrush HeaderBrush = Make(C.Header, "#151C25");
    public static readonly SolidColorBrush PanelBrush = Make(C.Panel, "#1A222D");
    public static readonly SolidColorBrush CardBrush = Make(C.Card, "#232E3B");
    public static readonly SolidColorBrush LineBrush = Make(C.Line, "#2E3A4A");
    public static readonly SolidColorBrush TextBrush = Make(C.Text, "#E8EEF4");
    public static readonly SolidColorBrush MutedBrush = Make(C.Muted, "#8A97A6");
    public static readonly SolidColorBrush AccentBrush = Make(C.Accent, "#00B4D8");
    public static readonly SolidColorBrush OkBrush = Make(C.Ok, "#2ECC71");
    public static readonly SolidColorBrush WarnBrush = Make(C.Warn, "#F39C12");
    public static readonly SolidColorBrush DangerBrush = Make(C.Danger, "#E74C3C");
    public static readonly SolidColorBrush InfoBrush = Make(C.Info, "#3B82F6");
    public static readonly SolidColorBrush NeutralBrush = Make(C.Neutral, "#4B5B70");
    public static readonly SolidColorBrush LedOffBrush = Make(C.LedOff, "#2B3644");

    // màu tối hơn (dùng cho hiệu ứng nhấp nháy / nền cảnh báo)
    public static readonly SolidColorBrush DangerDarkBrush = Dim(DangerBrush.Color, 0.45);
    public static readonly SolidColorBrush OkDarkBrush = Dim(OkBrush.Color, 0.3);
    public static readonly SolidColorBrush OfflineBrush = Dim(NeutralBrush.Color, 0.7);

    static SolidColorBrush Make(string? hex, string fallback)
    {
        Color color;
        try { color = (Color)ColorConverter.ConvertFromString(string.IsNullOrWhiteSpace(hex) ? fallback : hex); }
        catch { color = (Color)ColorConverter.ConvertFromString(fallback); }
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    static SolidColorBrush Dim(Color c, double f)
    {
        var b = new SolidColorBrush(Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f)));
        b.Freeze();
        return b;
    }
}
