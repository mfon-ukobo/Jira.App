using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Jira.App.Views;

public partial class IssueKanbanView : UserControl
{
    // Where a middle-button pan started, in LaneScroller coordinates; null when not panning.
    Point? _panStart;
    Vector _panStartOffset;

    public IssueKanbanView()
    {
        InitializeComponent();
        LaneScroller.ScrollChanged += (_, _) => HeaderScroller.Offset = new Vector(LaneScroller.Offset.X, 0);

        // Tunnel, so the press is seen even when it lands on a card.
        LaneScroller.AddHandler(PointerPressedEvent, StartPan, RoutingStrategies.Tunnel);
        LaneScroller.PointerMoved += Pan;
        LaneScroller.PointerReleased += EndPan;
        LaneScroller.PointerCaptureLost += (_, _) => StopPan();
    }

    /// <summary>Middle button down: grab the board. Dragging then moves it with the pointer, both ways.</summary>
    void StartPan(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(LaneScroller).Properties.IsMiddleButtonPressed) return;
        _panStart = e.GetPosition(LaneScroller);
        _panStartOffset = LaneScroller.Offset;
        e.Pointer.Capture(LaneScroller); // Keep panning when the pointer leaves the board mid-drag.
        LaneScroller.Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Handled = true;
    }

    void Pan(object? sender, PointerEventArgs e)
    {
        if (_panStart is not { } start) return;
        // ScrollViewer clamps the offset to the content, so dragging past an edge just stops there.
        LaneScroller.Offset = _panStartOffset + (start - e.GetPosition(LaneScroller));
        e.Handled = true;
    }

    void EndPan(object? sender, PointerReleasedEventArgs e)
    {
        if (_panStart is null || e.InitialPressMouseButton != MouseButton.Middle) return;
        Pan(sender, e); // Land where the button came up, even if the last moves of a fast flick were merged away.
        e.Pointer.Capture(null);
        StopPan();
        e.Handled = true;
    }

    void StopPan()
    {
        _panStart = null;
        LaneScroller.Cursor = null;
    }
}
