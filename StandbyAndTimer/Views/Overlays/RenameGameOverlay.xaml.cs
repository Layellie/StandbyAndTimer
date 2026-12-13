using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Views.Overlays;

public partial class RenameGameOverlay : UserControl
{
    public RenameGameOverlay()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        NameBox.Focus();
        NameBox.SelectAll();
    }

    private void DialogMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            vm.SaveRenameGameCommand.Execute(null);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            vm.CloseRenameGameCommand.Execute(null);
        }
    }
}
