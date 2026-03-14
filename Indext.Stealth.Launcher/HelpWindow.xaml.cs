using System.Windows;

namespace Indext.Stealth.Launcher;

public partial class HelpWindow : Window
{
    public HelpWindow()
    {
        InitializeComponent();
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
