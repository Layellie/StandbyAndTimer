using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Views.Overlays;

public partial class AutoMaintenanceOverlay : UserControl
{
    public AutoMaintenanceOverlay() => InitializeComponent();

    // Clicks inside the dialog must not reach the overlay's close binding.
    private void DialogMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void Row_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.ContextMenu is not { } menu
            || fe.DataContext is not AutoItemViewModel item
            || DataContext is not MaintenanceViewModel vm)
            return;
        MaintenancePanelView.PopulateRowContextMenu(menu, item.Row, vm);
    }
}
