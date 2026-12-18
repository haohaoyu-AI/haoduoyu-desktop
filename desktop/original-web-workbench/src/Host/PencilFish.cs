using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Haoduoyu.OriginalUi;

/// <summary>Reveal the same open stroke as the launcher once. No startup gate or frame timer.</summary>
internal sealed class PencilFish : System.Windows.Controls.Grid
{
    internal PencilFish()
    {
        Width=300; Height=146; IsHitTestVisible=false;
        var placement=new MatrixTransform(2.5,0,0,2.5,90,13);
        if(!SystemParameters.HighContrast){
            var wave=PathGeometry.CreateFromGeometry(Geometry.Parse(
                "M8 38 C19 37 21 20 34 23 C28 27 30 36 40 32 C33 42 20 36 8 38 Z"));
            wave.Transform=placement;
            wave.Freeze();
            Children.Add(new System.Windows.Shapes.Path {
                Data=wave,Fill=new SolidColorBrush(Color.FromRgb(239,117,70))
            });
        }
        var curve=PathGeometry.CreateFromGeometry(Geometry.Parse(
            "M8 34 C17 33 21 11 32 11 C45 11 39 35 26 35 C16 35 18 18 9 17"));
        curve.Transform=placement;
        curve.Freeze();
        const double weight=3.5*2.5;
        var stroke=new System.Windows.Shapes.Path {
            Data=curve,StrokeThickness=weight,
            Stroke=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(48,46,42)),
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeDashCap=PenLineCap.Round
        };
        Children.Add(stroke);
        if(!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)return;
        // Dash lengths are in pen widths. The gap clears the full path even at the first frame.
        stroke.StrokeDashArray=new DoubleCollection {28,28};
        Loaded+=(_,_)=>stroke.BeginAnimation(Shape.StrokeDashOffsetProperty,
            new DoubleAnimation(24,0,TimeSpan.FromMilliseconds(1600)){
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop
            });
    }
}
