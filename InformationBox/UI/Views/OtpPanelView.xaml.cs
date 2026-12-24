namespace InformationBox.UI.Views;

public partial class OtpPanelView : System.Windows.Controls.UserControl
{
    public OtpPanelView()
    {
        InitializeComponent();
        // Codes are hidden again when the user switches tabs or closes the window to the tray.
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false && DataContext is ViewModels.OtpMiniViewModel vm)
            {
                vm.ShowCodes = false;
            }
        };
    }
}
