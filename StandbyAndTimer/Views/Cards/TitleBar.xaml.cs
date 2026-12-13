using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace StandbyAndTimer.Views.Cards;

// Window-chrome actions that need access to the parent Window (Drag, Minimize,
// Close) raise events the host listens for. Keeping the actual Window calls in
// MainWindow.xaml.cs means this control doesn't have to walk the visual tree
// up to find its hosting Window — and it stays trivially reusable in tests.
public partial class TitleBar : UserControl
{
    public event EventHandler? DragRequested;
    public event EventHandler? MinimizeRequested;
    public event EventHandler? CloseRequested;

    public TitleBar() => InitializeComponent();

    private void OnBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && e.ClickCount == 1)
            DragRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) =>
        MinimizeRequested?.Invoke(this, EventArgs.Empty);

    private void OnCloseClick(object sender, RoutedEventArgs e) =>
        CloseRequested?.Invoke(this, EventArgs.Empty);
}
