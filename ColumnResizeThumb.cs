using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Seeker;

public sealed class ColumnResizeThumb : UserControl
{
    public event DragDeltaEventHandler? DragDelta;
    public event DragCompletedEventHandler? DragCompleted;

    public ColumnResizeThumb()
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Thumb thumb = new() { Template = (ControlTemplate)Application.Current.Resources["ColumnResizeThumbTemplate"] };
        thumb.DragDelta += (_, args) => DragDelta?.Invoke(this, args);
        thumb.DragCompleted += (_, args) => DragCompleted?.Invoke(this, args);
        Content = thumb;
    }
}
