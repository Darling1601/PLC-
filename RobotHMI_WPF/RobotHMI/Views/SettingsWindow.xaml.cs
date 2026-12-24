using System.Diagnostics;
using System.Windows;

namespace RobotHmi;

public partial class SettingsWindow : Window
{
    public HmiConfig Config { get; }

    public SettingsWindow(HmiConfig cfg)
    {
        Config = cfg;
        InitializeComponent();
        DataContext = cfg;
        RoleClient.IsChecked = cfg.Plc.Role == PacketRole.PcIsClient;
        RoleServer.IsChecked = cfg.Plc.Role == PacketRole.PcIsServer;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        Config.Plc.Role = RoleServer.IsChecked == true ? PacketRole.PcIsServer : PacketRole.PcIsClient;
        try
        {
            ConfigStore.Save(Config);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show("Không lưu được file cấu hình:\n" + ex.Message +
                            "\n\nHãy chạy ứng dụng ở thư mục có quyền ghi (không đặt trong Program Files).",
                            "Robot HMI", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(ConfigStore.FilePath) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show("Không mở được file:\n" + ex.Message); }
    }
}
