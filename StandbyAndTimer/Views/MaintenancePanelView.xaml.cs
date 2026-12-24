using System.Windows;
using System.Windows.Controls;
using StandbyAndTimer.ViewModels;

namespace StandbyAndTimer.Views;

// The Maintenance tab page. Built by MainWindow's TabItem.ContentTemplate
// only when the tab is selected (so it costs nothing at start-up).
public partial class MaintenancePanelView : UserControl
{
    public MaintenancePanelView() => InitializeComponent();

    private void Row_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.ContextMenu is not { } menu
            || DataContext is not MaintenanceViewModel vm)
            return;
        PopulateRowContextMenu(menu, fe.DataContext, vm);
    }

    private void Downloads_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.ContextMenu is not { } menu
            || DataContext is not MaintenanceViewModel vm)
            return;

        menu.Items.Clear();
        var action = vm.GetDownloadsLocationAction();
        var item = new MenuItem
        {
            Header = action?.Label ?? TryFindResource("Str_Maint_OpenFolder") as string ?? "Open folder",
            IsEnabled = action is not null,
        };
        if (action is not null)
        {
            item.Command = vm.OpenLocationCommand;
            item.CommandParameter = action;
        }
        menu.Items.Add(item);
    }

    internal static void PopulateRowContextMenu(ContextMenu menu, object? dataContext, MaintenanceViewModel vm)
    {
        menu.Items.Clear();
        string openFolderText = Application.Current?.TryFindResource("Str_Maint_OpenFolder") as string ?? "Open folder";

        if (dataContext is CleanupRowViewModel row)
        {
            var actions = vm.GetLocationActions(row);
            AddLocationItems(menu, openFolderText, actions, vm);
            return;
        }

        if (dataContext is ShaderGroupViewModel group)
        {
            string chooseText = Application.Current?.TryFindResource("Str_Maint_Choose") as string ?? "Choose…";
            menu.Items.Add(new MenuItem
            {
                Header           = chooseText,
                Command          = vm.OpenGroupCommand,
                CommandParameter = group,
            });
            menu.Items.Add(new Separator());
            AddLocationItems(menu, openFolderText, MaintenanceViewModel.GetGroupLocationActions(group), vm);
        }
    }

    // In a menu text "_" marks the shortcut letter and is not shown: NV_Cache read NVCache.
    private static string MenuText(string text) => text.Replace("_", "__", StringComparison.Ordinal);

    private static void AddLocationItems(ContextMenu menu, string openFolderText,
        IReadOnlyList<CleanupLocationAction> actions, MaintenanceViewModel vm)
    {
        if (actions.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = openFolderText, IsEnabled = false });
            return;
        }
        if (actions.Count == 1)
        {
            menu.Items.Add(new MenuItem
            {
                Header           = MenuText(actions[0].Label),
                Command          = vm.OpenLocationCommand,
                CommandParameter = actions[0],
            });
            return;
        }

        var parent = new MenuItem { Header = openFolderText };
        foreach (var action in actions)
        {
            parent.Items.Add(new MenuItem
            {
                Header           = MenuText(action.Label),
                Command          = vm.OpenLocationCommand,
                CommandParameter = action,
            });
        }
        menu.Items.Add(parent);
    }
}
