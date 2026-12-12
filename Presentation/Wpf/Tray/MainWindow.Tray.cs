namespace WindowScatter;

public partial class MainWindow
{
    internal static void BindTraySettings(System.Windows.Forms.NotifyIcon icon, Action openSettings)
    {
        icon.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left)
                openSettings();
        };
    }
}
