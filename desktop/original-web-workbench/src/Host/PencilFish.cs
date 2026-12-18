using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Haoduoyu.OriginalUi;

/// <summary>One continuous pencil outline, then the eye and a few lighter strokes.</summary>
internal sealed class PencilFish : FrameworkElement
{
    private readonly Stopwatch step=new();
    private double seconds;
    private readonly DispatcherTimer timer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(33)};
    private readonly Brush graphite=SystemParameters.HighContrast?SystemColors.WindowTextBrush:
        new SolidColorBrush(Color.FromRgb(47,45,41));
    private readonly Brush paper;
    private readonly Pen fine,shade,grain;

    internal PencilFish(Brush background)
    {
        Width=300;Height=146;IsHitTestVisible=false;
        paper=background;
        Pen Pencil(double width,byte alpha){
            var pen=new Pen(new SolidColorBrush(Color.FromArgb(alpha,58,54,48)),width)
                {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
            pen.Freeze();return pen;
        }
        fine=Pencil(1.05,188);shade=Pencil(.83,115);grain=Pencil(.65,65);
        timer.Tick+=(_,_)=>{
            // A busy WebView startup must not skip the whole contour in a single frame.
            seconds+=Math.Min(.085,step.Elapsed.TotalSeconds);
            step.Restart();
            InvalidateVisual();
        };
        Loaded+=(_,_)=>{
            if(SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast){
                step.Start();timer.Start();
            }
        };
        Unloaded+=(_,_)=>{timer.Stop();step.Stop();};
    }

    // Sample once in travel order. Pressure and the paper grain stay put between frames.
    private readonly record struct Sample(Point Position,Vector Radius);
    private static readonly Sample[] outline=Trace();
    private static Sample[] Trace()
    {
        var path=PathGeometry.CreateFromGeometry(Geometry.Parse(
            "M234,70 C212,45 177,38 145,54 C119,67 99,96 71,103 Q83,82 81,71 Q79,58 65,43 C98,45 108,80 144,92 C175,104 214,91 235,71"));
        var random=new Random(273);
        var points=new Sample[440];
        for(int i=0;i<points.Length;i++){
            double p=(double)i/(points.Length-1);
            path.GetPointAtFractionLength(p,out var point,out var tangent);
            double pressure=.74+.37*Math.Sin(p*Math.PI)+.23*Math.Sin(24*p)+.39*(random.NextDouble()-.5);
            var normal=new Vector(-tangent.Y,tangent.X);
            points[i]=new(point+normal*(.4*(random.NextDouble()-.5)),normal*pressure);
        }
        return points;
    }

    private static double Ease(double t){
        t=Math.Clamp(t,0,1);
        return t*t*(3-2*t);
    }

    protected override void OnRender(DrawingContext dc)
    {
        bool motion=SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;
        if(!motion)timer.Stop();
        double t=motion?seconds:1;
        double wave=motion?Ease((t-1)/.7):0, phase=(t-1)*2.9;
        Point Swim(Point p){
            // The tail tip follows the base with a small delay. The head stays steady.
            if(p.X>=139 || wave==0)return p;
            double k=Math.Clamp((139-p.X)/72,0,1);
            double bend=wave*k*Math.Sin(phase-1.85*k);
            return new(p.X+(p.Y-73)*bend*.12+3*k*k*wave*(1-Math.Cos(phase-1.6*k)),p.Y+8*k*bend);
        }
        int last=(int)((outline.Length-1)*Math.Min(1,.19+t*1.39));
        var stroke=new StreamGeometry();
        using(var g=stroke.Open()){
            g.BeginFigure(Swim(outline[0].Position),true,true);
            for(int i=0;i<=last;i++)g.LineTo(Swim(outline[i].Position+outline[i].Radius),false,false);
            for(int i=last;i>=0;i--)g.LineTo(Swim(outline[i].Position-outline[i].Radius),false,false);
        }
        stroke.Freeze();
        dc.DrawGeometry(graphite,null,stroke);
        // A broken second edge from the side of the lead.
        for(int i=2;i<=last;i+=3)
            dc.DrawLine(grain,Swim(outline[i-2].Position+outline[i-2].Radius*1.65),
                Swim(outline[i].Position+outline[i].Radius*(1.65+.35*Math.Sin(i))));

        double eye=Ease((t-.23)/.09);
        dc.DrawEllipse(graphite,null,new(215,64),3.35*eye,3.25*eye);
        dc.DrawEllipse(paper,null,new(216,63),.86*eye,.86*eye);
        if(SystemParameters.HighContrast)return;
        void Line(Pen pen,double start,Point a,Point b){
            if(t>start)dc.DrawLine(pen,Swim(a),Swim(a+(b-a)*Ease((t-start)/.10)));
        }
        void Arc(Pen pen,double start,Point a,Point control,Point b){
            if(t<=start)return;
            double f=Ease((t-start)/.14);
            var mid=a+(control-a)*f;
            var curve=new StreamGeometry();
            using(var g=curve.Open()){
                g.BeginFigure(Swim(a),false,false);
                g.QuadraticBezierTo(Swim(mid),Swim(mid+(control+(b-control)*f-mid)*f),true,false);
            }
            dc.DrawGeometry(null,pen,curve);
        }
        Arc(shade,.36,new(229,66),new(197,34),new(154,49));
        Arc(fine,.46,new(143,55),new(151,38),new(175,33));
        Arc(fine,.55,new(175,33),new(170,38),new(181,46));
        Arc(fine,.57,new(197,53),new(212,72),new(195,88));
        Arc(fine,.59,new(234,71),new(227,74),new(224,71));
        Arc(fine,.60,new(145,93),new(162,111),new(192,103));
        Line(fine,.69,new(192,103),new(186,95));
        Arc(fine,.65,new(195,75),new(181,75),new(168,87));
        Arc(fine,.74,new(168,87),new(186,89),new(195,78));
        for(int i=0;i<10;i++){
            double f=i/10d,s=Math.Sin(Math.PI*f);
            Line(shade,.55+.018*i,new(76+9*s,51+44*f),new(104,68+11*f));
            Line(shade,.60+.014*i,new(150+27*f,51-5*f),new(155+22*f,46-5*f-4*s));
            Line(shade,.70+.013*i,new(151+26*f,96+f),new(156+28*f,99+f+5*s));
        }
        for(int i=0;i<26;i++){
            double x=132+i*2.5,y=47+.011*(x-173)*(x-173)+Math.Sin(i*4);
            Line(grain,.65+i*.008,new(x,y),new(x-4,y+5+2*Math.Sin(i*3)));
        }
        Arc(grain,.80,new(120,75),new(146,62),new(183,69));
        for(int i=0;i<2;i++){
            double elapsed=t-1.1-i*.48;
            if(elapsed<=0)continue;
            double f=elapsed%2.7/2.7,w=20+98*f,y=120+5*f;
            dc.PushOpacity(.9*Math.Sin(Math.PI*Math.Pow(f,.7))*(1-f));
            Arc(shade,0,new(150-w,y),new(147,y+4+12*f),new(150+w,y-2));
            Arc(shade,0,new(150-w,y),new(150-w*.96,y-2-4*f),new(150-w*.5,y-2-4*f));
            dc.Pop();
        }
    }
}
