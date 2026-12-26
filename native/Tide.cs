using System;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace ViewEverything.Native;

internal sealed class Tide : Image
{
    private static WeakReference<BitmapImage>? cache;
    internal Tide()
    {
        if(cache==null||!cache.TryGetTarget(out var image)){
            image=new BitmapImage(new Uri("pack://application:,,,/Tide.png"));
            image.Freeze();cache=new WeakReference<BitmapImage>(image);
        }
        Source=image;Stretch=Stretch.UniformToFill;ClipToBounds=true;
    }
}
