using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace RobotHmi;

public partial class MainWindow : Window
{
    readonly MainViewModel vm;

    public MainWindow()
    {
        InitializeComponent();
        vm = new MainViewModel();
        DataContext = vm;
        Closed += (_, _) => vm.Dispose();
        Deactivated += (_, _) => vm.StopAllJog();   // mất focus -> nhả hết jog cho an toàn
    }

    // ---------- Jog: giữ nút để chạy, nhả để dừng ----------
    void Jog_Down(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button b && b.DataContext is AxisVM axis && int.TryParse(b.Tag as string, out int dir))
            vm.JogStart(axis, dir);
    }

    void Jog_Up(object sender, MouseButtonEventArgs e)
    {
        if (sender is Button b && b.DataContext is AxisVM axis) vm.JogStop(axis);
    }

    void Jog_Lost(object sender, MouseEventArgs e)
    {
        if (sender is Button b && b.DataContext is AxisVM axis) vm.JogStop(axis);
    }

    // ---------- Cài đặt ----------
    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(ConfigStore.Clone(ConfigStore.Current)) { Owner = this };
        if (dlg.ShowDialog() == true) vm.ApplyConfig(dlg.Config);
    }

    void Reload_Click(object sender, RoutedEventArgs e) => vm.ReloadFromFile();
}
