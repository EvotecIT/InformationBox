using System.Windows.Controls;

namespace InformationBox.UI.Views;

/// <summary>
/// Lists the actions and shows the result of the one that ran.
/// </summary>
public partial class FixView : System.Windows.Controls.UserControl
{
    /// <summary>
    /// Initializes the view.
    /// </summary>
    public FixView() => InitializeComponent();

    /// <summary>
    /// Moves the keyboard to the search box.
    /// </summary>
    internal void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    // Long actions report line by line; keep the newest one in view.
    private void Output_TextChanged(object sender, TextChangedEventArgs e) => Output.ScrollToEnd();
}
