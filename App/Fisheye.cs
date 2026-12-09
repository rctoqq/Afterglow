using System;
using System.Globalization;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

internal sealed class Fisheye : Viewbox
{
    internal static readonly string[] ColorNames={"White","Soft lavender","Ice blue","Lavender","Rose","Peach","Gold","Mint","Teal","Sky","Lime","Coral","Album accent"};
    private static readonly Color[] ColorsByIndex={
        Colors.White,Color.FromRgb(194,189,201),Color.FromRgb(170,224,255),
        Color.FromRgb(201,174,255),Color.FromRgb(255,164,205),Color.FromRgb(255,187,150),
        Color.FromRgb(255,219,121),Color.FromRgb(165,255,210),Color.FromRgb(101,233,221),
        Color.FromRgb(126,184,255),Color.FromRgb(210,245,133),Color.FromRgb(255,145,139)
    };

    internal static Color TextColor(int index,Color accent)
    {
        return index>=0 && index<ColorsByIndex.Length?ColorsByIndex[index]:accent;
    }

    internal void ApplyColors(Color highlight,Color center,Color neighbors)
    {
        var neighborBrush=new SolidColorBrush(neighbors);
        neighborBrush.Freeze();
        previous.Foreground=next.Foreground=neighborBrush;
        current.ApplyColors(highlight,center);
        outgoing.ApplyColors(highlight,center);
    }

    private readonly TextBlock previous, next;
    private readonly CurvedLine current=new CurvedLine(), outgoing=new CurvedLine();
    private readonly TranslateTransform centerSlide=new TranslateTransform(), nextSlide=new TranslateTransform();
    private readonly Viewbox nextRow;
    private string[] displayedWords;
    private int displayedWord;
    private static readonly string[] note={Lyrics.MusicNote};

    internal Fisheye()
    {
        IsHitTestVisible=false;
        Visibility=Visibility.Collapsed;
        Stretch=Stretch.Uniform;
        Margin=new Thickness(30,24,30,24);
        var panel=new StackPanel { Width=1200 };
        panel.Children.Add(Neighbor(out previous));
        var center=new Grid { Height=305,ClipToBounds=true };
        current.RenderTransform=centerSlide;
        center.Children.Add(outgoing);
        center.Children.Add(current);
        panel.Children.Add(center);
        nextRow=Neighbor(out next);
        nextRow.RenderTransform=nextSlide;
        panel.Children.Add(new Border { Height=60,ClipToBounds=true,Child=nextRow });
        Child=panel;
    }

    private static Viewbox Neighbor(out TextBlock text)
    {
        text=new TextBlock { Foreground=Brushes.White,FontWeight=FontWeights.Bold,FontSize=40,
            Effect=new BlurEffect { Radius=1 } };
        return new Viewbox { Height=60,MaxWidth=960,StretchDirection=StretchDirection.DownOnly,Child=text,Opacity=.46 };
    }

    internal void Hide()
    {
        Visibility=Visibility.Collapsed;
        if(displayedWords==null) return;
        displayedWords=null;
        current.Update(null,-1);
        outgoing.Update(null,-1);
        ClearMotion();
    }

    internal void Display(string before,string[] words,int word,string after,int speed)
    {
        if(words==null) { words=note; word=0; }
        Visibility=Visibility.Visible;
        bool transition=displayedWords!=null && displayedWords!=words && SystemParameters.ClientAreaAnimation;
        if(transition)
        {
            ClearMotion();
            outgoing.Update(displayedWords,displayedWord);
            int duration=Math.Max(145,Math.Min(245,speed+45));
            outgoing.BeginAnimation(OpacityProperty,Motion(1,0,duration/2));
            var enter=new DoubleAnimationUsingKeyFrames { FillBehavior=FillBehavior.Stop };
            enter.KeyFrames.Add(new DiscreteDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.Zero)));
            enter.KeyFrames.Add(new DiscreteDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(duration/4))));
            enter.KeyFrames.Add(new EasingDoubleKeyFrame(1,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(duration)),
                new CubicEase { EasingMode=EasingMode.EaseOut }));
            var rise=Motion(18,0,duration);
            current.BeginAnimation(OpacityProperty,enter);
            centerSlide.BeginAnimation(TranslateTransform.YProperty,rise);
        }
        if(previous.Text!=before) previous.Text=before;
        if(next.Text!=after)
        {
            next.Text=after;
            if(transition)
            {
                int duration=Math.Max(145,Math.Min(245,speed+45));
                nextRow.BeginAnimation(OpacityProperty,Motion(0,.46,duration));
                nextSlide.BeginAnimation(TranslateTransform.YProperty,Motion(12,0,duration));
            }
        }
        current.Update(words,word);
        displayedWords=words;
        displayedWord=word;
    }

    private void ClearMotion()
    {
        outgoing.Opacity=0;
        outgoing.BeginAnimation(OpacityProperty,null);
        current.BeginAnimation(OpacityProperty,null);
        centerSlide.BeginAnimation(TranslateTransform.YProperty,null);
        nextSlide.BeginAnimation(TranslateTransform.YProperty,null);
        nextRow.BeginAnimation(OpacityProperty,null);
    }

    private static DoubleAnimation Motion(double from,double to,int milliseconds)
    {
        return new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut },
            FillBehavior=FillBehavior.Stop
        };
    }

    private sealed class CurvedLine : FrameworkElement
    {
        private static readonly Typeface font=new Typeface(new FontFamily("Segoe UI"),FontStyles.Normal,FontWeights.Black,FontStretches.Normal);
        private Brush brightBrush=Brushes.White, muted=new SolidColorBrush(ColorsByIndex[1]);
        private string[] words;
        private FormattedText[] text;
        private Geometry[] glyphs;
        private Pen brightOutline=Outline(Brushes.White), mutedOutline=Outline(new SolidColorBrush(ColorsByIndex[1]));

        internal void ApplyColors(Color highlight,Color center)
        {
            brightBrush=new SolidColorBrush(highlight);
            muted=new SolidColorBrush(center);
            brightOutline=Outline(brightBrush);
            mutedOutline=Outline(muted);
            InvalidateVisual();
        }

        private static Pen Outline(Brush brush)
        {
            var pen=new Pen(brush,2.4) { LineJoin=PenLineJoin.Round };
            pen.Freeze();
            return pen;
        }
        private int highlight;

        internal bool Update(string[] line,int word)
        {
            bool changed=words!=line;
            if(changed)
            {
                words=line;
                text=line==null?null:new FormattedText[line.Length];
                glyphs=line==null?null:new Geometry[line.Length];
                double pixelsPerDip=VisualTreeHelper.GetDpi(this).PixelsPerDip;
                if(line!=null) for(int i=0;i<line.Length;i++)
                {
                    if(string.IsNullOrEmpty(line[i])) continue;
                    text[i]=new FormattedText(line[i],CultureInfo.CurrentUICulture,FlowDirection,font,134,muted,pixelsPerDip);
                    glyphs[i]=text[i].BuildGeometry(new Point(-text[i].Width/2,-text[i].Height*.52));
                    glyphs[i].Freeze();
                }
            }
            if(changed || highlight!=word)
            {
                highlight=word;
                InvalidateVisual();
            }
            return changed;
        }

        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing);
            if(text==null || ActualWidth<=0) return;
            const double spacing=36;
            const double rowHeight=139;
            double width=ActualWidth*.91;
            double scale=1;
            List<List<int>> rows;
            while(true)
            {
                rows=new List<List<int>>();
                var row=new List<int>();
                rows.Add(row);
                double used=0;
                for(int i=0;i<text.Length;i++)
                {
                    if(text[i]==null) continue;
                    double wordWidth=text[i].Width*scale;
                    if(row.Count>0 && used+spacing*scale+wordWidth>width)
                    {
                        row=new List<int>();
                        rows.Add(row);
                        used=0;
                    }
                    used+=wordWidth+(row.Count>0?spacing*scale:0);
                    row.Add(i);
                }
                if(rows.Count<=2 || scale<=.38) break;
                scale*=.86;
            }

            double lineHeight=Math.Min(rowHeight*scale,(ActualHeight-24)/rows.Count);
            if(lineHeight<=0) return;
            double verticalFit=lineHeight/rowHeight;
            double centerY=(ActualHeight-(rows.Count-1)*lineHeight)/2;
            foreach(var row in rows)
            {
                double rowWidth=0;
                foreach(int i in row) rowWidth+=text[i].Width+spacing;
                rowWidth=Math.Max(0,rowWidth-spacing);
                double fit=Math.Min(scale,width/Math.Max(1,rowWidth));
                double x=-rowWidth/2;
                foreach(int i in row)
                {
                    double middle=x+text[i].Width/2;
                    double edge=2*middle/Math.Max(1,rowWidth);
                    double curve=edge*edge;
                    bool bright=i==highlight;
                    drawing.PushTransform(new TranslateTransform(ActualWidth/2+middle*fit,centerY+12*curve*verticalFit));
                    drawing.PushTransform(new RotateTransform(5*edge));
                    drawing.PushTransform(new ScaleTransform(fit,verticalFit*(1.05-.13*curve)));
                    drawing.DrawGeometry(bright?brightBrush:muted,bright?brightOutline:mutedOutline,glyphs[i]);
                    drawing.Pop();
                    drawing.Pop();
                    drawing.Pop();
                    x+=text[i].Width+spacing;
                }
                centerY+=lineHeight;
            }
        }
    }
}
