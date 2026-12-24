using System.Globalization;
using System.Windows;
using System.Windows.Markup;

namespace RobotHmi;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Để ô nhập số dùng đúng dấu thập phân của Windows (vd: 1,5 hoặc 1.5)
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));

        DispatcherUnhandledException += (_, ev) =>
        {
            MessageBox.Show("Lỗi không mong muốn:\n\n" + ev.Exception.Message, "Robot HMI",
                MessageBoxButton.OK, MessageBoxImage.Error);
            ev.Handled = true;
        };

        new MainWindow().Show();
    }
}
