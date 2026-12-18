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
        var curve=PathGeometry.CreateFromGeometry(Geometry.Parse(
            "M8 34 C17 33 21 11 32 11 C45 11 39 35 26 35 C16 35 18 18 9 17"));
        curve.Transform=new MatrixTransform(3,0,0,3,78,4);
        curve.Freeze();
        const double weight=6;
        var stroke=new System.Windows.Shapes.Path {
            Data=curve,StrokeThickness=weight,
            Stroke=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(48,46,42)),
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,StrokeDashCap=PenLineCap.Round
        };
        Children.Add(stroke);
        if(!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)return;
        // Dash lengths are in pen widths. The gap clears the full path even at the first frame.
        stroke.StrokeDashArray=new DoubleCollection {48,48};
        Loaded+=(_,_)=>stroke.BeginAnimation(Shape.StrokeDashOffsetProperty,
            new DoubleAnimation(41,0,TimeSpan.FromMilliseconds(950)){
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
            });
    }
}
