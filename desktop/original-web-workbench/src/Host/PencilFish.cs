using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Path = System.Windows.Shapes.Path;

namespace Haoduoyu.OriginalUi;

/// <summary>The outline and clip stay fixed. Only the water's two control points move.</summary>
internal sealed class PencilFish : Grid
{
    private const string Outline="M8 34 C17 33 21 11 32 11 C45 11 39 35 26 35 C16 35 18 18 9 17";

    internal PencilFish()
    {
        Width=300; Height=146; IsHitTestVisible=false;
        var mark=new Canvas {
            Width=48,Height=48,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new ScaleTransform(2.5,2.5)
        };
        Children.Add(mark);
        if(!SystemParameters.HighContrast){
            var surface=new BezierSegment(new Point(24,33),new Point(31,16),new Point(41,20),true);
            var water=new PathFigure {StartPoint=new Point(16,24),IsClosed=true};
            water.Segments.Add(surface);
            water.Segments.Add(new LineSegment(new Point(41,38),true));
            water.Segments.Add(new LineSegment(new Point(16,38),true));
            var body=Geometry.Parse("F1 "+Outline+" L17 26Z");
            body.Freeze();
            mark.Children.Add(new Path {
                Data=new PathGeometry(new[]{water}),Clip=body,Fill=new SolidColorBrush(Color.FromRgb(237,117,67))
            });
            if(SystemParameters.ClientAreaAnimation){
                Loaded+=(_,_)=>{
                    surface.BeginAnimation(BezierSegment.Point1Property,Tide(surface.Point1,1.5));
                    surface.BeginAnimation(BezierSegment.Point2Property,Tide(surface.Point2,1.2));
                };
                Unloaded+=(_,_)=>{
                    surface.BeginAnimation(BezierSegment.Point1Property,null);
                    surface.BeginAnimation(BezierSegment.Point2Property,null);
                };
            }
        }
        mark.Children.Add(new Path {
            Data=Geometry.Parse(Outline),StrokeThickness=3.5,
            Stroke=SystemParameters.HighContrast?SystemColors.WindowTextBrush:new SolidColorBrush(Color.FromRgb(40,39,37)),
            StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round
        });
    }

    private static PointAnimationUsingKeyFrames Tide(Point rest,double amplitude)
    {
        var animation=new PointAnimationUsingKeyFrames {RepeatBehavior=RepeatBehavior.Forever};
        void Frame(int ms,double offset,EasingMode easing) => animation.KeyFrames.Add(new EasingPointKeyFrame(
            new Point(rest.X,rest.Y+offset),KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)),new SineEase{EasingMode=easing}));
        Frame(0,0,EasingMode.EaseIn);
        Frame(600,-amplitude,EasingMode.EaseOut);
        Frame(1800,amplitude,EasingMode.EaseInOut);
        Frame(2400,0,EasingMode.EaseIn);
        return animation;
    }
}
