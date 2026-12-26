using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ViewEverything.Native;

public sealed class PdfThumbnailImage : Image
{
    public PdfThumbnailImage()
    {
        Loaded += (_, _) => Refresh();
        DataContextChanged += (_, _) => { if (IsLoaded) Refresh(); };
    }

    private void Refresh()
    {
        for (DependencyObject? parent = this; parent != null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not PdfView viewer) continue;
            _ = viewer.LoadThumbnailAsync(this);
            return;
        }
    }
}
