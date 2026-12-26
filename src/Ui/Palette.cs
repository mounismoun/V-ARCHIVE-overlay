using System.Windows;
using System.Windows.Media;
namespace VTrack.Ui;

internal static class Palette
{
    public static void Apply(bool dark)
    {
        var colors = new (string Key,string Light,string Dark)[]
        {
            ("Bg","#FFFFFF","#000000"), ("Nav","#F6F6F7","#0B0B0D"),
            ("Selected","#E7E8EB","#252529"), ("Line","#E3E4E8","#26262B"),
            ("Ink","#1B1C21","#F2F2F4"), ("Muted","#636571","#A5A5AE"),
            ("Accent","#4752C4","#99A4FF"), ("Tint","#EEEFFD","#1D1F36"),
            ("Danger","#B72942","#FF97A6")
        };
        foreach (var c in colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? c.Dark : c.Light));
            brush.Freeze();
            Application.Current.Resources[c.Key] = brush;
        }
    }
}
