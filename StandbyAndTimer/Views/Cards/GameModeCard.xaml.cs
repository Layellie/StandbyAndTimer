using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using StandbyAndTimer.Core.Models;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace StandbyAndTimer.Views.Cards;

public readonly record struct GameReorderRequest(GameEntry Source, GameEntry? Target, bool InsertAfter);

// Files dropped on the ListBox bubble up via GameDropped, intra-list drag-reorder
// bubbles up via GameReordered, and row double-clicks bubble up via GameLaunchRequested.
// This card stays free of direct ViewModel coupling beyond its inherited DataContext.
public partial class GameModeCard : UserControl
{
    private const string GameDragFormat = "StandbyAndTimer.GameEntry";

    private Point?             _dragStartPoint;
    private GameEntry?         _draggedGame;
    private InsertionAdorner?  _insertionAdorner;
    private AdornerLayer?      _adornerLayer;

    public event EventHandler<string>? GameDropped;

    // Double-click on a row (not the empty list area) = launch that game.
    public event EventHandler<GameEntry>? GameLaunchRequested;

    // Drag-and-drop of an existing row onto another row (or empty area) = manual reorder.
    public event EventHandler<GameReorderRequest>? GameReordered;

    public GameModeCard() => InitializeComponent();

    private void GamesList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount >= 2 || IsInsideScrollBar(e.OriginalSource as DependencyObject))
        {
            _dragStartPoint = null;
            _draggedGame    = null;
            return;
        }

        if (FindItemContainer(e.OriginalSource as DependencyObject) is { DataContext: GameEntry game })
        {
            _dragStartPoint = e.GetPosition(GamesList);
            _draggedGame    = game;
        }
        else
        {
            _dragStartPoint = null;
            _draggedGame    = null;
        }
    }

    private void GamesList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStartPoint = null;
        _draggedGame    = null;
    }

    private void GamesList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragStartPoint is null || _draggedGame is null)
            return;

        Point pos = e.GetPosition(GamesList);
        if (Math.Abs(pos.X - _dragStartPoint.Value.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(pos.Y - _dragStartPoint.Value.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var game = _draggedGame;
        _dragStartPoint = null;
        _draggedGame    = null;

        try
        {
            DragDrop.DoDragDrop(GamesList, new DataObject(GameDragFormat, game), DragDropEffects.Move);
        }
        finally
        {
            ClearDropIndicator();
        }
    }

    private void GamesList_DragEnter(object sender, DragEventArgs e) => UpdateDragFeedback(e);

    private void GamesList_DragOver(object sender, DragEventArgs e) => UpdateDragFeedback(e);

    private void GamesList_DragLeave(object sender, DragEventArgs e)
    {
        Point pos = e.GetPosition(GamesList);
        if (pos.X < 0 || pos.Y < 0 || pos.X > GamesList.ActualWidth || pos.Y > GamesList.ActualHeight)
            ClearDropIndicator();
    }

    private void UpdateDragFeedback(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(GameDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            AutoScrollDuringDrag(e.GetPosition(GamesList));

            var item = FindItemContainer(e.OriginalSource as DependencyObject);
            if (item is not null)
            {
                bool insertAfter = e.GetPosition(item).Y > item.ActualHeight / 2.0;
                ShowDropIndicator(item, insertAfter);
            }
            else if (GamesList.Items.Count > 0
                     && GamesList.ItemContainerGenerator.ContainerFromIndex(GamesList.Items.Count - 1) is ListBoxItem last)
            {
                ShowDropIndicator(last, insertAfter: true);
            }
            else
            {
                ClearDropIndicator();
            }
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            ClearDropIndicator();
        }
        else
        {
            e.Effects = DragDropEffects.None;
            ClearDropIndicator();
        }

        e.Handled = true;
    }

    private void GamesList_Drop(object sender, DragEventArgs e)
    {
        ClearDropIndicator();

        if (e.Data.GetDataPresent(GameDragFormat) && e.Data.GetData(GameDragFormat) is GameEntry source)
        {
            var item = FindItemContainer(e.OriginalSource as DependencyObject);
            if (item is { DataContext: GameEntry target })
            {
                bool insertAfter = e.GetPosition(item).Y > item.ActualHeight / 2.0;
                GameReordered?.Invoke(this, new GameReorderRequest(source, target, insertAfter));
            }
            else
            {
                GameReordered?.Invoke(this, new GameReorderRequest(source, null, true));
            }
            e.Handled = true;
            return;
        }

        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        foreach (var f in files)
            GameDropped?.Invoke(this, f);
        e.Handled = true;
    }

    private void GamesList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (FindItemContainer(e.OriginalSource as DependencyObject) is { DataContext: GameEntry game })
        {
            GameLaunchRequested?.Invoke(this, game);
            e.Handled = true;
        }
    }

    private ListBoxItem? FindItemContainer(DependencyObject? source) =>
        source is null ? null : ItemsControl.ContainerFromElement(GamesList, source) as ListBoxItem;

    private static bool IsInsideScrollBar(DependencyObject? source)
    {
        for (var cur = source; cur is not null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is ScrollBar) return true;
        return false;
    }

    private void AutoScrollDuringDrag(Point position)
    {
        var sv = FindDescendant<ScrollViewer>(GamesList);
        if (sv is null) return;
        const double edge = 18;
        if (position.Y < edge)
            sv.ScrollToVerticalOffset(Math.Max(0, sv.VerticalOffset - 8));
        else if (position.Y > GamesList.ActualHeight - edge)
            sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, sv.VerticalOffset + 8));
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }

    private void ShowDropIndicator(ListBoxItem target, bool insertAfter)
    {
        if (_insertionAdorner is not null
            && ReferenceEquals(_insertionAdorner.AdornedElement, target)
            && _insertionAdorner.InsertAfter == insertAfter)
            return;

        ClearDropIndicator();
        _adornerLayer = AdornerLayer.GetAdornerLayer(target);
        if (_adornerLayer is null) return;
        _insertionAdorner = new InsertionAdorner(target, insertAfter);
        _adornerLayer.Add(_insertionAdorner);
    }

    private void ClearDropIndicator()
    {
        if (_insertionAdorner is not null && _adornerLayer is not null)
            _adornerLayer.Remove(_insertionAdorner);
        _insertionAdorner = null;
        _adornerLayer     = null;
    }

    private sealed class InsertionAdorner : Adorner
    {
        public bool InsertAfter { get; }

        public InsertionAdorner(UIElement adornedElement, bool insertAfter) : base(adornedElement)
        {
            InsertAfter      = insertAfter;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            double width = AdornedElement.RenderSize.Width;
            double y     = InsertAfter ? AdornedElement.RenderSize.Height - 1 : 1;
            var brush    = Application.Current?.TryFindResource("AccentPrimary") as Brush ?? Brushes.LimeGreen;
            var pen      = new Pen(brush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            dc.DrawLine(pen, new Point(6, y), new Point(Math.Max(6, width - 6), y));
        }
    }
}
