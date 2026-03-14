using System;
using System.Threading.Tasks;
using System.Windows;

namespace Indext.Stealth.Launcher;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await Task.Delay(TimeSpan.FromSeconds(3));
        var main = new MainWindow();
        main.Show();
        Close();
    }
}

