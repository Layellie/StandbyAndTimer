using System.Windows.Controls;
using System.Windows.Input;

namespace StandbyAndTimer.Views.Overlays;

public partial class CustomThemeOverlay : UserControl
{
    public CustomThemeOverlay() => InitializeComponent();

    private void DialogMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
