using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

[Serializable]
public sealed class DesktopOptions
{
    public bool Enabled { get; set; }
    public int Style { get; set; }
    public int Speed { get; set; }
    public int Tint { get; set; }
    public int Position { get; set; }
    public bool BehindIcons { get; set; }
    public int FisheyeHighlight { get; set; }
    public int FisheyeCenter { get; set; }
    public int FisheyeNeighbors { get; set; }
    public int LyricsSize { get; set; }
    public int CoverSize { get; set; }
    public bool FastTrailFade { get; set; }
    public Dictionary<string,int> TrackOffsets { get; set; }
    public int SyncLeadMs { get; set; }
    public string DiscordApplicationId { get; set; }
    public int RandomTrailLeadMs { get; set; }
    public int MainLyricLeadMs { get; set; }
    public bool HasCardPosition { get; set; }
    public double CardLeft { get; set; }
    public double CardTop { get; set; }
    public bool HideMainLyrics { get; set; }
    public bool LedEdgeEnabled { get; set; }
    public int LedEdgeIntensity { get; set; }
    public int LedStyle { get; set; }
    public int LedPalette { get; set; }
    public int LedMotionSpeed { get; set; }
    public string LedCustomColor { get; set; }
    public DesktopOptions() { Speed=160; FisheyeCenter=1; LyricsSize=100; CoverSize=52; Tint=16; SyncLeadMs=180; LedEdgeEnabled=true; LedEdgeIntensity=68; LedMotionSpeed=55; LedPalette=1; LedCustomColor="#BC70FF"; }
}

internal sealed class DesktopLyrics : IDisposable
{
    private readonly DesktopOptions options;
    private readonly Window window;
    private readonly Grid canvas;
    private readonly Grid scene;
    private readonly Grid words;
    internal readonly Fisheye Lens=new Fisheye();
    private readonly TextBlock instrumentalNote;
    private readonly TextBlock[] layers;
    private readonly TextBlock[] fadingWords = new TextBlock[16];
    private int fadingCursor;
    private bool slowFadeActive;
    private readonly Image[] liquidLayers;
    private readonly Rectangle liquidLight;
    private readonly DesktopCard card;
    private BitmapSource glassArtwork;
    private readonly Line[] trail;
    private readonly Grid ledEdge;
    private readonly Rectangle[] ledStrokes;
    internal static readonly string[] LedStyles = { "Snake chase", "Twin chase", "Comet sparks", "Broken circuit", "Soft pulse", "Solid glow" };
    internal static readonly string[] LedPalettes = { "Album art", "Spectrum", "Aurora", "Violet haze", "Ice blue", "Sunset",
        "Hot pink", "Mint", "Gold", "Redline", "White", "Custom" };
    private static readonly string[] LedColors = { "", "", "#4EEDBD", "#B45BFF", "#5CBFFF", "#FF7857",
        "#FF56B8", "#75FFD0", "#FFC552", "#FF4A60", "#F5F0FF", "" };
    private static readonly Color[] Spectrum = { Color.FromRgb(180,88,255),Color.FromRgb(255,82,164),
        Color.FromRgb(255,162,77),Color.FromRgb(107,250,161),Color.FromRgb(81,178,255),Color.FromRgb(131,116,255) };
    private readonly Dictionary<TextBlock,Rect> occupiedWords=new Dictionary<TextBlock,Rect>();
    private readonly Random random = new Random();
    private Point? previousWord;
    private int trailCursor, liquidIndex, activeStyle = -1;
    private string sceneTrack;
    private BitmapSource sceneArtwork;
    private bool attached, closed, visible;
    private readonly Stopwatch visibilityClock=Stopwatch.StartNew();
    private long nextVisibilityCheck;
    private IntPtr handle, wallpaper;
    private string lastText;
    private int lastCueLine=-1, lastCueWord=-1;
    private int shown;
    private Color accent = Color.FromRgb(155,114,185);
    internal string Mode { get { return attached ? "Behind desktop icons" : visible ? "Desktop overlay visible" : "Desktop overlay waiting for the desktop"; } }

    internal DesktopLyrics(DesktopOptions options,Func<string,double,Task> command,Action savePosition)
    {
        this.options=options;
        var screen=System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        var source=PresentationSource.FromVisual(Application.Current.MainWindow);
        var pixels=source != null && source.CompositionTarget != null ?
            source.CompositionTarget.TransformFromDevice : Matrix.Identity;
        var bounds=pixels.Transform(new Point(screen.Width, screen.Height));
        canvas=new Grid { IsHitTestVisible=false,ClipToBounds=true };
        scene=new Grid { IsHitTestVisible=false,ClipToBounds=true };
        canvas.Children.Add(scene);
        liquidLayers=new Image[2];
        for(int i=0;i<liquidLayers.Length;i++)
        {
            var scale=new ScaleTransform(1.17,1.17);
            var drift=new TranslateTransform();
            var transform=new TransformGroup();
            transform.Children.Add(scale);
            transform.Children.Add(drift);
            var layer=new Image { Stretch=Stretch.UniformToFill,Opacity=0,RenderTransform=transform,RenderTransformOrigin=new Point(.5,.5) };
            RenderOptions.SetBitmapScalingMode(layer,BitmapScalingMode.HighQuality);
            scene.Children.Add(layer);
            liquidLayers[i]=layer;
            if(SystemParameters.ClientAreaAnimation)
            {
                var motion=new DoubleAnimation(i==0?-25:22,i==0?28:-28,TimeSpan.FromSeconds(15+i*4))
                    { AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut } };
                drift.BeginAnimation(TranslateTransform.XProperty,motion);
                var rise=new DoubleAnimation(-14,20,TimeSpan.FromSeconds(18+i*3))
                    { AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut } };
                drift.BeginAnimation(TranslateTransform.YProperty,rise);
            }
        }
        liquidLight=new Rectangle();
        scene.Children.Add(liquidLight);
        ledEdge=new Grid { IsHitTestVisible=false,Margin=new Thickness(11) };
        ledStrokes=CreateLedStrokes(ledEdge);
        canvas.Children.Add(ledEdge);
        var pathCanvas=new Canvas { IsHitTestVisible=false };
        canvas.Children.Add(pathCanvas);
        trail=new Line[3];
        for(int i=0;i<trail.Length;i++)
        {
            trail[i]=new Line { Opacity=0,StrokeThickness=1.35,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round };
            pathCanvas.Children.Add(trail[i]);
        }
        words=new Grid { Margin=new Thickness(60), HorizontalAlignment=HorizontalAlignment.Stretch };
        layers=new TextBlock[2];
        for (int i=0;i<layers.Length;i++)
        {
            var layer=new TextBlock { Foreground=Brushes.White, FontSize=82,
              FontWeight=FontWeights.Bold, TextAlignment=TextAlignment.Center, TextWrapping=TextWrapping.Wrap,
              HorizontalAlignment=HorizontalAlignment.Stretch, VerticalAlignment=VerticalAlignment.Center,
              Opacity=0, RenderTransformOrigin=new Point(.5,.5), RenderTransform=new TranslateTransform() };
            layers[i]=layer;
            words.Children.Add(layer);
        }
        canvas.Children.Add(words);
        canvas.Children.Add(Lens);
        instrumentalNote=new TextBlock { Text=Lyrics.MusicNote,FontFamily=new FontFamily("Segoe UI Symbol"),
            Foreground=Brushes.White,FontSize=85,Visibility=Visibility.Collapsed,IsHitTestVisible=false,
            HorizontalAlignment=HorizontalAlignment.Center };
        canvas.Children.Add(instrumentalNote);
        card=new DesktopCard(options,pixels,command,savePosition);
        window=new Window { WindowStartupLocation=WindowStartupLocation.Manual, WindowStyle=WindowStyle.None,
            AllowsTransparency=true, ResizeMode=ResizeMode.NoResize, ShowActivated=false, ShowInTaskbar=false,
            Left=0,Top=0,Width=bounds.X,Height=bounds.Y,Topmost=true,Background=Brushes.Transparent,Content=canvas };
        window.SourceInitialized+=delegate
        {
            handle=new WindowInteropHelper(window).Handle;
            SetWindowLong(handle,-20,GetWindowLong(handle,-20) | 0x08000000 | 0x20 | 0x80);
        };
        canvas.SizeChanged+=delegate { ResetTrail(); UpdateLedEdge(); };
        window.Show();
        visible=true;
        if (options.BehindIcons) TryAttach();
        UpdateSceneOpacity();
        if (!attached) UpdateVisibility();
        ApplyAppearance(accent);
    }
    internal void ApplyAppearance(Color color)
    {
        accent=color;
        if(activeStyle!=options.Style)
        {
            activeStyle=options.Style;
            ResetTrail();
            foreach(var layer in layers)
            {
                layer.Text="";
                Fade(layer,0,90);
            }
        }
        bool randomStyle=options.Style==3;
        bool slowFade=randomStyle && !options.FastTrailFade;
        Lens.ApplyColors(Fisheye.TextColor(options.FisheyeHighlight,color),
            Fisheye.TextColor(options.FisheyeCenter,color),Fisheye.TextColor(options.FisheyeNeighbors,color));
        Lens.VerticalAlignment=options.Position==1?VerticalAlignment.Bottom:VerticalAlignment.Center;
        double lyricScale=options.LyricsSize/100.0;
        Lens.Height=Math.Min(window.Height-48,window.Height*.80*lyricScale);
        Lens.Width=Math.Min(window.Width-60,window.Width*.92*lyricScale);
        instrumentalNote.FontSize=85*lyricScale;
        if(slowFadeActive!=slowFade)
        {
            slowFadeActive=slowFade;
            ClearFadingWords();
        }
        UpdateSceneOpacity();
        instrumentalNote.VerticalAlignment=!randomStyle && options.Position==1?VerticalAlignment.Bottom:VerticalAlignment.Center;
        instrumentalNote.Margin=instrumentalNote.VerticalAlignment==VerticalAlignment.Bottom?new Thickness(0,0,0,125):new Thickness(0);
        instrumentalNote.Effect=new DropShadowEffect { Color=color,ShadowDepth=0,BlurRadius=24,Opacity=.72 };
        words.VerticalAlignment=randomStyle ? VerticalAlignment.Stretch : options.Position==1 ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        words.Margin=randomStyle ? new Thickness(0) : new Thickness(70,50,70,options.Position==1 ? 125 : 50);
        foreach(var layer in layers)
        {
            layer.FontSize=(options.Style==2 ? 65 : randomStyle ? 66 : 83)*lyricScale;
            layer.Effect=new DropShadowEffect { Color=color,ShadowDepth=0,BlurRadius=30,Opacity=.86 };
        }
        card.ApplyAppearance(accent,glassArtwork);
        UpdateLedEdge();
        foreach(var line in trail)
        {
            line.Stroke=new SolidColorBrush(Color.FromArgb(192,(byte)(170+color.R*.30),(byte)(170+color.G*.30),(byte)(170+color.B*.30)));
        }
        UpdateLiquidAppearance();
    }
    internal static bool TryLedColor(string input,out Color color)
    {
        color=Colors.White;
        string value=(input??"").Trim();
        if(value.StartsWith("#",StringComparison.Ordinal)) value=value.Substring(1);
        if(value.Length==3)
            value=new string(new[]{value[0],value[0],value[1],value[1],value[2],value[2]});
        uint rgb;
        if(value.Length!=6 || !uint.TryParse(value,System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture,out rgb)) return false;
        color=Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb);
        return true;
    }

    internal static Color LedColor(int palette,Color album,string custom)
    {
        if(palette==0) return album;
        if(palette==1) return Spectrum[0];
        Color color;
        if(palette>=2 && palette<LedPalettes.Length && TryLedColor(
            palette==LedPalettes.Length-1?custom:LedColors[palette],out color)) return color;
        return Spectrum[0];
    }

    private static Color Lighten(Color value,double amount)
    {
        return Color.FromRgb((byte)(value.R+(255-value.R)*amount),(byte)(value.G+(255-value.G)*amount),(byte)(value.B+(255-value.B)*amount));
    }
    private static double[] LedSegments(int style)
    {
        switch(style)
        {
            case 0: return new[]{.22,.020,.041,.021,.024,.018,.010,.646};
            case 1: return new[]{.13,.37,.13,.37};
            case 2: return new[]{.075,.035,.012,.035,.007,.836};
            case 3: return new[]{.165,.085,.165,.085,.165,.085,.165,.085};
            default: return null;
        }
    }
    internal static Rectangle[] CreateLedStrokes(Grid edge)
    {
        var strokes=new Rectangle[4];
        for(int i=0;i<strokes.Length;i++)
        {
            var stroke=new Rectangle { RadiusX=21,RadiusY=21,StrokeThickness=i==0?15:i==1?8:i==2?4:1.7 };
            strokes[i]=stroke;
            edge.Children.Add(stroke);
        }
        return strokes;
    }

    private void UpdateLedEdge()
    {
        double width=canvas.ActualWidth>0?canvas.ActualWidth:window.Width;
        double height=canvas.ActualHeight>0?canvas.ActualHeight:window.Height;
        PaintLedEdge(ledEdge,ledStrokes,width-22,height-22,accent,options.LedEdgeEnabled,
            options.LedStyle,options.LedPalette,options.LedCustomColor,options.LedEdgeIntensity,options.LedMotionSpeed);
    }

    internal static void PaintLedEdge(Grid edge,Rectangle[] strokes,double width,double height,Color accent,
        bool enabled,int style,int palette,string custom,double intensity,double speed)
    {
        edge.Visibility=enabled?Visibility.Visible:Visibility.Hidden;
        double brightness=intensity/100;
        bool animate=enabled && SystemParameters.ClientAreaAnimation;
        edge.BeginAnimation(UIElement.OpacityProperty,null);
        edge.Opacity=brightness;
        double seconds=15-12*speed/100;
        var segments=LedSegments(style);
        Color tint=LedColor(palette,accent,custom);
        bool isCustom=palette==LedPalettes.Length-1;
        double[] glow={.075,.16,.42,1};
        for(int i=0;i<strokes.Length;i++)
        {
            var stroke=strokes[i];
            double perimeter=Math.Max(1,2*(width+height-2*stroke.StrokeThickness)-(8-2*Math.PI)*stroke.RadiusX);
            stroke.BeginAnimation(Shape.StrokeDashOffsetProperty,null);
            stroke.StrokeDashOffset=0;
            stroke.StrokeDashCap=PenLineCap.Round;
            stroke.StrokeDashArray=segments==null ? new DoubleCollection() :
                new DoubleCollection(segments.Select(part=>part*perimeter/stroke.StrokeThickness));
            stroke.Opacity=glow[i];
            if(isCustom)
                stroke.Stroke=new SolidColorBrush(tint);
            else
            {
                var rim=new LinearGradientBrush { StartPoint=new Point(0,0),EndPoint=new Point(1,1) };
                for(int j=0;j<3;j++)
                {
                    var alternate=palette==2 && j==2?Color.FromRgb(119,101,255):tint;
                    double light=i==strokes.Length-1?.32+j*.08:.08+j*.11;
                    var stop=new GradientStop(Lighten(palette==1?Spectrum[(j*2)%Spectrum.Length]:alternate,light),j/2.0);
                    rim.GradientStops.Add(stop);
                    if(animate && palette==1)
                    {
                        var colors=new ColorAnimationUsingKeyFrames { RepeatBehavior=RepeatBehavior.Forever };
                        for(int k=0;k<=Spectrum.Length;k++)
                            colors.KeyFrames.Add(new LinearColorKeyFrame(Lighten(Spectrum[(k+j*2)%Spectrum.Length],light),
                                KeyTime.FromTimeSpan(TimeSpan.FromSeconds(k*(seconds+3)/Spectrum.Length))));
                        stop.BeginAnimation(GradientStop.ColorProperty,HighRefresh(colors));
                    }
                }
                stroke.Stroke=rim;
            }
            if(animate && segments!=null)
                stroke.BeginAnimation(Shape.StrokeDashOffsetProperty,
                    HighRefresh(new DoubleAnimation(0,-perimeter/stroke.StrokeThickness,TimeSpan.FromSeconds(seconds))
                    { RepeatBehavior=RepeatBehavior.Forever }));
        }
        if(animate && style==4)
            edge.BeginAnimation(UIElement.OpacityProperty,HighRefresh(new DoubleAnimation(brightness*.29,brightness,TimeSpan.FromSeconds(seconds/4))
            { AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut } }));
    }
    private static T HighRefresh<T>(T animation) where T:Timeline
    {
        Timeline.SetDesiredFrameRate(animation,240);
        return animation;
    }
    private void UpdateSceneOpacity()
    {
        scene.Opacity=attached || options.Style==3 || options.Style==4 ? 1.0 : .43;
    }

    private void UpdateLiquidAppearance()
    {
        byte tint=(byte)Math.Max(0,Math.Min(46,options.Tint)*255/100);
        byte baseAlpha=options.Style==3 || options.Style==4 ? (byte)255 :
            sceneArtwork==null ? (byte)Math.Max(55,(int)tint) : (byte)231;
        Color dark=Color.FromArgb(baseAlpha,(byte)(12+accent.R*.15),(byte)(10+accent.G*.15),(byte)(17+accent.B*.15));
        scene.Background=new LinearGradientBrush(dark,Color.FromArgb(baseAlpha,12,10,19),49);
        var light=new RadialGradientBrush { Center=new Point(.50,.48),GradientOrigin=new Point(.32,.45),RadiusX=.86,RadiusY=.90 };
        light.GradientStops.Add(new GradientStop(Color.FromArgb(tint,accent.R,accent.G,accent.B),0));
        light.GradientStops.Add(new GradientStop(Color.FromArgb(22,22,18,36),.57));
        light.GradientStops.Add(new GradientStop(Color.FromArgb(sceneArtwork==null?(byte)54:(byte)137,12,10,22),1));
        liquidLight.Fill=light;
        if(SystemParameters.ClientAreaAnimation)
        {
            var flow=new PointAnimation(new Point(.32,.45),new Point(.68,.54),TimeSpan.FromSeconds(19))
                {AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut }};
            light.BeginAnimation(RadialGradientBrush.GradientOriginProperty,flow);
        }
    }
    internal void SetTrack(string id,string title,BitmapSource artwork)
    {
        if(sceneTrack!=id)
        {
            sceneTrack=id;
            card.CancelSeek();
            ResetTrail();
            foreach(var layer in layers) Fade(layer,0,100);
        }
        card.SetTrack(title,artwork);
        if(ReferenceEquals(sceneArtwork,artwork)) return;
        sceneArtwork=artwork;
        glassArtwork=artwork==null?null:CreateLiquidImage(artwork);
        card.ApplyAppearance(accent,glassArtwork);
        Fade(liquidLayers[liquidIndex],0,750);
        if(artwork!=null)
        {
            liquidIndex=1-liquidIndex;
            var incoming=liquidLayers[liquidIndex];
            incoming.Source=glassArtwork;
            incoming.BeginAnimation(UIElement.OpacityProperty,null);
            incoming.Opacity=0;
            Fade(incoming,.98,800);
        }
        UpdateLiquidAppearance();
    }
    internal bool CanRenderLyrics { get { return !closed && (visible || attached); } }
    internal void UpdatePlayback(MediaFrame frame,double position,bool busy)
    {
        if(visibilityClock.ElapsedMilliseconds>=nextVisibilityCheck)
        {
            nextVisibilityCheck=visibilityClock.ElapsedMilliseconds+90;
            UpdateVisibility();
        }
        card.Update(frame,position,busy);
    }

    private static BitmapSource CreateLiquidImage(BitmapSource image)
    {
        var scale=new ScaleTransform(48.0/image.PixelWidth,48.0/image.PixelHeight);
        var small=new FormatConvertedBitmap(new TransformedBitmap(image,scale),PixelFormats.Bgra32,null,0);
        int w=small.PixelWidth,h=small.PixelHeight,stride=w*4;
        var source=new byte[stride*h];
        var pass=new byte[source.Length];
        small.CopyPixels(source,stride,0);
        // Blur at a small resolution so the animated wallpaper stays inexpensive.
        for(int phase=0;phase<4;phase++)
        {
            bool horizontal=phase%2==0;
            for(int y=0;y<h;y++) for(int x=0;x<w;x++)
            {
                int at=(y*w+x)*4;
                if(horizontal)
                {
                    int left=Math.Max(0,x-3),right=Math.Min(w-1,x+3);
                    for(int c=0;c<3;c++)
                    {
                        int sum=0;
                        for(int column=left;column<=right;column++) sum+=source[(y*w+column)*4+c];
                        pass[at+c]=(byte)(sum/(right-left+1));
                    }
                }
                else
                {
                    int top=Math.Max(0,y-3),bottom=Math.Min(h-1,y+3);
                    for(int c=0;c<3;c++)
                    {
                        int sum=0;
                        for(int row=top;row<=bottom;row++) sum+=source[(row*w+x)*4+c];
                        pass[at+c]=(byte)(sum/(bottom-top+1));
                    }
                }
                pass[at+3]=255;
            }
            var swap=source;
            source=pass;
            pass=swap;
        }
        var output=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,source,stride);
        output.Freeze();
        return output;
    }
    internal void ResetTrail()
    {
        ShowInstrumental(false);
        Lens.Hide();
        previousWord=null;
        trailCursor=0;
        occupiedWords.Clear();
        foreach(var layer in layers)
        {
            layer.BeginAnimation(UIElement.OpacityProperty,null);
            layer.Opacity=0;
        }
        lastCueLine=lastCueWord=-1;
        lastText=null;
        ClearFadingWords();
        foreach(var line in trail) Fade(line,0,120);
    }
    private void ClearFadingWords()
    {
        fadingCursor=0;
        foreach(var word in fadingWords)
        {
            if(word==null) continue;
            word.BeginAnimation(UIElement.OpacityProperty,null);
            word.Opacity=0;
            occupiedWords.Remove(word);
            word.Text="";
        }
    }

    private void FadePreviousWord(TextBlock outgoing)
    {
        int exit=options.Style==3?Math.Max(35,Math.Min(75,options.Speed*2/3)):Math.Max(35,options.Speed*2/3);
        if(!slowFadeActive || !SystemParameters.ClientAreaAnimation || outgoing.Opacity<=0 || string.IsNullOrEmpty(outgoing.Text))
        {
            Fade(outgoing,0,exit,options.Style==3);
            return;
        }

        // Keep fading words separate from the two live layers, which are reused every other word.
        int index=fadingCursor++%fadingWords.Length;
        var faded=fadingWords[index];
        if(faded==null)
        {
            faded=new TextBlock { TextAlignment=TextAlignment.Center,TextWrapping=TextWrapping.Wrap,
                HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Center,
                IsHitTestVisible=false,Opacity=0 };
            Panel.SetZIndex(faded,-1);
            fadingWords[index]=faded;
            words.Children.Add(faded);
        }

        var previousOffset=(TranslateTransform)outgoing.RenderTransform;
        faded.Text=outgoing.Text;
        faded.MaxWidth=outgoing.MaxWidth;
        faded.FontSize=outgoing.FontSize;
        faded.FontWeight=outgoing.FontWeight;
        faded.Foreground=outgoing.Foreground;
        faded.Effect=outgoing.Effect;
        faded.RenderTransform=new TranslateTransform(previousOffset.X,previousOffset.Y);
        faded.BeginAnimation(UIElement.OpacityProperty,null);
        faded.Opacity=outgoing.Opacity*.76;
        Rect outgoingBounds;
        occupiedWords.Remove(faded);
        if(occupiedWords.TryGetValue(outgoing,out outgoingBounds)) occupiedWords[faded]=outgoingBounds;
        occupiedWords.Remove(outgoing);
        outgoing.BeginAnimation(UIElement.OpacityProperty,null);
        outgoing.Opacity=0;
        var dissolve=new DoubleAnimation(faded.Opacity,0,TimeSpan.FromMilliseconds(1650))
            { FillBehavior=FillBehavior.Stop };
        faded.Opacity=0;
        faded.BeginAnimation(UIElement.OpacityProperty,HighRefresh(dissolve));
    }

    private Rect ChooseWordPosition(TextBlock word)
    {
        double width=canvas.ActualWidth>0 ? canvas.ActualWidth : window.Width;
        double height=canvas.ActualHeight>0 ? canvas.ActualHeight : window.Height;
        word.Measure(new Size(word.MaxWidth,height));
        double wordWidth=Math.Min(width,word.DesiredSize.Width+24);
        double wordHeight=Math.Min(height,word.DesiredSize.Height+14);
        double xPadding=Math.Min(width*.5,Math.Max(width*.10,wordWidth*.5+12));
        double yPadding=Math.Min(height*.5,Math.Max(height*.12,wordHeight*.5+12));
        double yEnd=Math.Max(yPadding,Math.Min(height-yPadding,height*.82));
        double minDistance=Math.Min(width,height)*.16;
        occupiedWords.Remove(word);
        foreach(var stale in occupiedWords.Keys.Where(item=>item.Opacity<=.025).ToArray())
        {
            stale.BeginAnimation(UIElement.OpacityProperty,null);
            stale.Opacity=0;
            occupiedWords.Remove(stale);
        }
        while(true)
        {
            Rect fallback=Rect.Empty;
            for(int i=0;i<136;i++)
            {
                double x=i<72 ? random.NextDouble() : ((i-72)%8)/7.0;
                double y=i<72 ? random.NextDouble() : ((i-72)/8)/7.0;
                var center=new Point(xPadding+(width-2*xPadding)*x,yPadding+(yEnd-yPadding)*y);
                var area=new Rect(center.X-wordWidth*.5,center.Y-wordHeight*.5,wordWidth,wordHeight);
                if(occupiedWords.Values.Any(other=>other.IntersectsWith(area))) continue;
                if(!previousWord.HasValue || (center-previousWord.Value).Length>=minDistance) return area;
                fallback=area;
            }
            if(!fallback.IsEmpty) return fallback;

            // Retire the faintest previous word if there is no open space on a crowded screen.
            var victim=occupiedWords.Keys.OrderBy(item=>item.Opacity).First();
            victim.BeginAnimation(UIElement.OpacityProperty,null);
            victim.Opacity=0;
            occupiedWords.Remove(victim);
        }
    }
    private void DrawTrail(Point start,Point end)
    {
        var line=trail[trailCursor++%trail.Length];
        line.BeginAnimation(Line.X2Property,null);
        line.BeginAnimation(Line.Y2Property,null);
        line.BeginAnimation(UIElement.OpacityProperty,null);
        line.X1=start.X;
        line.Y1=start.Y;
        line.X2=end.X;
        line.Y2=end.Y;
        if(!SystemParameters.ClientAreaAnimation)
        {
            line.Opacity=.72;
            for(int i=0;i<trail.Length;i++) if(trail[i]!=line) trail[i].Opacity=0;
            return;
        }
        int draw=Math.Max(75,Math.Min(260,options.Speed));
        line.BeginAnimation(Line.X2Property,HighRefresh(new DoubleAnimation(start.X,end.X,TimeSpan.FromMilliseconds(draw))
            { FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut } }));
        line.BeginAnimation(Line.Y2Property,HighRefresh(new DoubleAnimation(start.Y,end.Y,TimeSpan.FromMilliseconds(draw))
            { FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut } }));
        var fade=new DoubleAnimationUsingKeyFrames { FillBehavior=FillBehavior.Stop };
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(.78,KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(.62,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(draw+120))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(draw+770))));
        line.Opacity=0;
        line.BeginAnimation(UIElement.OpacityProperty,HighRefresh(fade));
    }
    internal void ShowInstrumental(bool show)
    {
        var visibility=show && CanRenderLyrics?Visibility.Visible:Visibility.Collapsed;
        if(instrumentalNote.Visibility==visibility) return;
        instrumentalNote.Visibility=visibility;
        if(show) previousWord=null;
    }
    internal void ShowText(string text,int cueLine,int cueWord)
    {
        if (!CanRenderLyrics) return;
        if (lastText==text && lastCueLine==cueLine && lastCueWord==cueWord) return;
        lastText=text; lastCueLine=cueLine; lastCueWord=cueWord;
        var outgoing=layers[shown];
        FadePreviousWord(outgoing);
        if (string.IsNullOrEmpty(text))
        {
            if(!SystemParameters.ClientAreaAnimation) foreach(var line in trail) line.Opacity=0;
            return;
        }
        shown=1-shown;
        var incoming=layers[shown];
        incoming.BeginAnimation(UIElement.OpacityProperty,null);
        incoming.Opacity=0;
        incoming.Text=text;
        var offset=(TranslateTransform)incoming.RenderTransform;
        offset.BeginAnimation(TranslateTransform.YProperty,null);
        offset.BeginAnimation(TranslateTransform.XProperty,null);
        offset.Y=0;
        offset.X=0;
        incoming.MaxWidth=double.PositiveInfinity;
        if(options.Style==3)
        {
            double width=canvas.ActualWidth>0 ? canvas.ActualWidth : window.Width;
            double height=canvas.ActualHeight>0 ? canvas.ActualHeight : window.Height;
            incoming.MaxWidth=Math.Min(690,width*.65);
            var bounds=ChooseWordPosition(incoming);
            occupiedWords[incoming]=bounds;
            var position=new Point(bounds.X+bounds.Width*.5,bounds.Y+bounds.Height*.5);
            offset.X=position.X-width*.5;
            offset.Y=position.Y-height*.5;
            if(previousWord.HasValue) DrawTrail(previousWord.Value,position);
            previousWord=position;
        }
        else if (options.Style==0 && SystemParameters.ClientAreaAnimation)
        {
            var slide=new DoubleAnimation(12,0,TimeSpan.FromMilliseconds(options.Speed));
            slide.EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut };
            offset.BeginAnimation(TranslateTransform.YProperty,slide);
        }
        if(options.Style==3)
        {
            Panel.SetZIndex(outgoing,0);
            Panel.SetZIndex(incoming,1);
            incoming.Opacity=1;
        }
        else
        {
            Panel.SetZIndex(outgoing,0);
            Panel.SetZIndex(incoming,0);
            if(options.Style==0) incoming.Opacity=.65;
            Fade(incoming,1,options.Speed);
        }
    }
    internal static void Fade(UIElement element,double opacity,int milliseconds,bool highRefresh=false)
    {
        double before=element.Opacity;
        element.BeginAnimation(UIElement.OpacityProperty,null);
        element.Opacity=opacity;
        if (!SystemParameters.ClientAreaAnimation) return;
        var fade=new DoubleAnimation(before,opacity,TimeSpan.FromMilliseconds(milliseconds)) { FillBehavior=FillBehavior.Stop };
        fade.EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut };
        element.BeginAnimation(UIElement.OpacityProperty,highRefresh?HighRefresh(fade):fade);
    }
    private void UpdateVisibility()
    {
        if (attached)
        {
            if (IsWindow(wallpaper) && GetParent(handle)==wallpaper && IsWindowVisible(wallpaper) && IsWindowVisible(handle))
            {
                card.SetDesktopVisible(IsDesktopForeground());
                return;
            }
            attached=false;
            UpdateSceneOpacity();
            wallpaper=IntPtr.Zero;
            if (GetParent(handle)!=IntPtr.Zero) SetParent(handle,IntPtr.Zero);
            SetWindowLong(handle,-16,unchecked((GetWindowLong(handle,-16) & ~0x40000000) | (int)0x80000000));
        }
        if (!IsWindow(handle)) return;
        bool show=IsDesktopForeground();
        if (show)
        {
            if (!window.IsVisible) window.Show();
            bool nativeVisible=IsWindowVisible(handle) && !IsIconic(handle);
            if(!nativeVisible) ShowWindow(handle,4);
            if(!visible || !nativeVisible) SetWindowPos(handle,new IntPtr(-1),0,0,0,0,0x53);
        }
        else if (window.IsVisible) window.Hide();
        if(visible && !show) ResetTrail();
        visible=show;
        card.SetDesktopVisible(show);
    }
    private bool IsDesktopForeground()
    {
        var active=GetForegroundWindow();
        if (active!=IntPtr.Zero)
        {
            var root=GetAncestor(active,2);
            if(root!=IntPtr.Zero) active=root;
            var name=WindowClass(active);
            if(active==card.Handle || active==GetShellWindow() || name=="Progman" || name=="WorkerW" || name=="SHELLDLL_DefView")
                return true;
            if(active!=handle && name!="Shell_TrayWnd" && name!="Shell_SecondaryTrayWnd" && name!="")
                return false;
        }
        // Win+D and the taskbar can briefly own focus. Check whether an app actually covers the lyrics.
        var screen=System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        int x=screen.Left+screen.Width/2;
        int y=screen.Top+screen.Height*(options.Position==1?4:3)/6;
        bool covered=false;
        EnumWindows(delegate(IntPtr top,IntPtr data)
        {
            if(top==handle || top==card.Handle || top==GetShellWindow() || !IsWindowVisible(top) || IsIconic(top)) return true;
            var cls=WindowClass(top);
            if(cls=="WorkerW" || cls=="Progman" || cls=="Shell_TrayWnd" || cls=="Shell_SecondaryTrayWnd") return true;
            int cloaked;
            if(DwmGetWindowAttribute(top,14,out cloaked,sizeof(int))==0 && cloaked!=0) return true;
            RectInfo rect;
            if(!GetWindowRect(top,out rect) || x<rect.Left || x>=rect.Right || y<rect.Top || y>=rect.Bottom) return true;
            covered=true; return false;
        },IntPtr.Zero);
        return !covered;
    }
    private static string WindowClass(IntPtr hwnd)
    {
        var name=new StringBuilder(80);
        GetClassName(hwnd,name,name.Capacity);
        return name.ToString();
    }
    private void TryAttach()
    {
        var progman=FindWindow("Progman",null);
        if (progman==IntPtr.Zero) return;
        IntPtr ignored;
        SendMessageTimeout(progman,0x052C,new IntPtr(0xD),new IntPtr(0x1),2,600,out ignored);
        IntPtr worker=IntPtr.Zero;
        EnumWindows(delegate(IntPtr top,IntPtr data)
        {
            if (FindWindowEx(top,IntPtr.Zero,"SHELLDLL_DefView",null)==IntPtr.Zero) return true;
            worker=FindWindowEx(IntPtr.Zero,top,"WorkerW",null);
            if (worker==IntPtr.Zero && top==progman) worker=FindWindowEx(progman,IntPtr.Zero,"WorkerW",null);
            return worker==IntPtr.Zero;
        },IntPtr.Zero);
        if (worker==IntPtr.Zero || !IsWindowVisible(worker) || FindWindowEx(worker,IntPtr.Zero,"SHELLDLL_DefView",null)!=IntPtr.Zero) return;
        int style=GetWindowLong(handle,-16);
        SetWindowLong(handle,-16,unchecked((style & (int)0x7fffffff) | 0x40000000));
        SetParent(handle,worker);
        if (GetParent(handle)!=worker) { SetWindowLong(handle,-16,style); return; }
        wallpaper=worker;
        attached=true;
        var screen=System.Windows.Forms.Screen.PrimaryScreen.Bounds;
        SetWindowPos(handle,new IntPtr(1),0,0,screen.Width,screen.Height,0x50);
    }
    public void Dispose()
    {
        if (closed) return;
        closed=true;
        card.Dispose();
        if (handle!=IntPtr.Zero && IsWindow(handle) && attached) SetParent(handle,IntPtr.Zero);
        window.Close();
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct RectInfo { public int Left,Top,Right,Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd,uint attribute,out int value,int size);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd,uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd,out RectInfo rect);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    private delegate bool WindowEnumerator(IntPtr window,IntPtr lParam);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindow(string className,string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr FindWindowEx(IntPtr parent,IntPtr child,string className,string name);
    [DllImport("user32.dll")] private static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowEnumerator callback,IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr hwnd,IntPtr parent);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd,StringBuilder name,int size);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd,int index,int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
}
