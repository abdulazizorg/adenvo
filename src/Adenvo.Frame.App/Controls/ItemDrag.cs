using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Adenvo.Frame.App.Controls;

/// <summary>
/// Dragging an item (media, sound, effect, transition, title template) from a panel onto the timeline inside the
/// editor. It does not go through the operating system's drag-and-drop: after a press on the item, the window's
/// pointer moves and the release are followed (whatever element is under the pointer), the editor shows the drop
/// point on the timeline and drops on release. System drag-and-drop is still used for files from Explorer.
/// </summary>
public static class ItemDrag
{
    /// <param name="report">(kind, payload, pointer event, released). Called while dragging and once on release.</param>
    /// <param name="pressed">Plain press (selection), before any drag.</param>
    /// <param name="doubleClick">Double-click action (place / apply).</param>
    public static void Wire(Control box, string kind, string payload, Action<string, string, PointerEventArgs, bool> report, Action? pressed = null, Action? doubleClick = null)
    {
        box.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(box).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount >= 2) { doubleClick?.Invoke(); return; }
            pressed?.Invoke();
            if (TopLevel.GetTopLevel(box) is not { } top) return;
            var start = e.GetPosition(top);
            var dragging = false;
            EventHandler<PointerEventArgs>? move = null;
            EventHandler<PointerReleasedEventArgs>? up = null;
            void Stop()
            {
                top.RemoveHandler(InputElement.PointerMovedEvent, move!);
                top.RemoveHandler(InputElement.PointerReleasedEvent, up!);
                box.Cursor = new Cursor(StandardCursorType.Hand);
            }
            move = (_, m) =>
            {
                var d = m.GetPosition(top) - start;
                if (!dragging && Math.Abs(d.X) + Math.Abs(d.Y) < 6) return;
                dragging = true;
                box.Cursor = new Cursor(StandardCursorType.DragCopy);
                report(kind, payload, m, false);
            };
            up = (_, r) =>
            {
                Stop();
                if (dragging) report(kind, payload, r, true);
            };
            // Tunnel + handled-too: the drag keeps following the pointer over any control until release.
            top.AddHandler(InputElement.PointerMovedEvent, move, RoutingStrategies.Tunnel, handledEventsToo: true);
            top.AddHandler(InputElement.PointerReleasedEvent, up, RoutingStrategies.Tunnel, handledEventsToo: true);
        };
    }
}
