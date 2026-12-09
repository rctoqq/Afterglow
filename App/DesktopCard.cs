using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

internal sealed class DesktopCard : IDisposable
{
    private const double CardWidth = 302;
    private const double ExpandedHeight = 170;
    private readonly DesktopOptions options;
    private readonly PlaybackScrubber scrubber;
    private readonly Action savePosition;
    private readonly Window window;
    private readonly Border surface, artwork;
    private readonly DockPanel header;
    private readonly StackPanel transport;
    private readonly TextBlock title, elapsed, duration;
    private readonly Button previous, play, next;
    private readonly Slider timeline;
    private readonly Matrix pixelsToDip;
    private Point dragOrigin, start;
    private bool dragging, closed;
    private bool desktopVisible;
    private double length;
    private IntPtr handle;
    internal IntPtr Handle { get { return handle; } }

    internal DesktopCard(DesktopOptions options,Matrix pixelsToDip,Func<string,double,Task> command,Action savePosition)
    {
        this.options=options;
        this.pixelsToDip=pixelsToDip;
        this.savePosition=savePosition;
        var content=new StackPanel();
        artwork=new Border { Width=52,Height=52,CornerRadius=new CornerRadius(9),Margin=new Thickness(0,0,12,0) };
        title=new TextBlock { FontSize=18,FontWeight=FontWeights.SemiBold,Foreground=Brushes.White,
            TextWrapping=TextWrapping.Wrap,TextTrimming=TextTrimming.CharacterEllipsis,MaxHeight=48,VerticalAlignment=VerticalAlignment.Center };
        header=new DockPanel { LastChildFill=true,MinHeight=52,Cursor=Cursors.SizeAll,Background=Brushes.Transparent,
            ToolTip="Drag the cover or title to move this card." };
        DockPanel.SetDock(artwork,Dock.Left);
        header.Children.Add(artwork);
        header.Children.Add(title);
        content.Children.Add(header);

        transport=new StackPanel { Visibility=Visibility.Collapsed,Opacity=0,Margin=new Thickness(0,9,0,0) };
        var buttons=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center };
        previous=TransportButton("Previous track","M1,1 H3 V15 H1 Z M15,1 V15 L5,8 Z");
        play=TransportButton("Play","M3,0 L15,8 L3,16 Z");
        next=TransportButton("Next track","M13,1 H15 V15 H13 Z M1,1 L11,8 L1,15 Z");
        play.Width=42;
        buttons.Children.Add(previous); buttons.Children.Add(play); buttons.Children.Add(next);
        transport.Children.Add(buttons);
        var rail=new Grid { Margin=new Thickness(0,4,0,0) };
        rail.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(36) });
        rail.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
        rail.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(36) });
        elapsed=TimeText(); duration=TimeText();
        duration.HorizontalAlignment=HorizontalAlignment.Right;
        timeline=new Slider { Minimum=0,Maximum=1,
            Margin=new Thickness(3,0,3,0),VerticalAlignment=VerticalAlignment.Center };
        timeline.Style=Application.Current.MainWindow.TryFindResource("PlaybackSlider") as Style;
        AutomationProperties.SetName(timeline,"Playback position");
        Grid.SetColumn(timeline,1); Grid.SetColumn(duration,2);
        rail.Children.Add(elapsed); rail.Children.Add(timeline); rail.Children.Add(duration);
        transport.Children.Add(rail);
        content.Children.Add(transport);
        surface=new Border { Padding=new Thickness(13,11,13,11),BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(18),Child=content };
        window=new Window { WindowStartupLocation=WindowStartupLocation.Manual,WindowStyle=WindowStyle.None,
            AllowsTransparency=true,ResizeMode=ResizeMode.NoResize,ShowActivated=false,ShowInTaskbar=false,
            Width=CardWidth,SizeToContent=SizeToContent.Height,Topmost=true,Background=Brushes.Transparent,Content=surface };
        window.SourceInitialized+=delegate
        {
            handle=new WindowInteropHelper(window).Handle;
            SetWindowLong(handle,-20,GetWindowLong(handle,-20)|0x08000000|0x80);
        };

        window.MouseEnter+=delegate { Reveal(); };
        window.MouseLeave+=delegate { CollapseIfIdle(); };
        previous.Click+=async delegate { await command("previous",0); };
        play.Click+=async delegate { await command("play",0); };
        next.Click+=async delegate { await command("next",0); };
        scrubber=new PlaybackScrubber(timeline,()=>length,target=>command("seek",target));
        timeline.LostMouseCapture+=delegate { CollapseIfIdle(); };
        timeline.ValueChanged+=delegate { if(scrubber.Dragging) elapsed.Text=FormatTime(timeline.Value*length); };

        header.MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e)
        {
            dragOrigin=Pointer();
            start=new Point(window.Left,window.Top);
            dragging=header.CaptureMouse();
            e.Handled=dragging;
        };
        header.MouseMove+=delegate
        {
            if(!dragging) return;
            Point current=Pointer();
            Point desired=start+(current-dragOrigin);
            SetPosition(desired,ScreenAtPointer());
        };
        header.MouseLeftButtonUp+=delegate { if(dragging) header.ReleaseMouseCapture(); };
        header.LostMouseCapture+=delegate
        {
            if(!dragging) return;
            dragging=false;
            options.HasCardPosition=true;
            options.CardLeft=window.Left;
            options.CardTop=window.Top;
            savePosition();
            CollapseIfIdle();
        };

        var primary=System.Windows.Forms.Screen.PrimaryScreen.WorkingArea;
        var bottom=pixelsToDip.Transform(new Point(primary.Left,primary.Bottom));
        Point saved=options.HasCardPosition && !double.IsNaN(options.CardLeft) && !double.IsNaN(options.CardTop) &&
            !double.IsInfinity(options.CardLeft) && !double.IsInfinity(options.CardTop)
            ? new Point(options.CardLeft,options.CardTop) : new Point(bottom.X+34,bottom.Y-ExpandedHeight-26);
        var inverse=pixelsToDip;
        inverse.Invert();
        var screenPoint=inverse.Transform(saved);
        SetPosition(saved,System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)screenPoint.X,(int)screenPoint.Y)));
        ApplyAppearance(Color.FromRgb(155,114,185),null);
    }

    private static TextBlock TimeText()
    {
        return new TextBlock { Foreground=new SolidColorBrush(Color.FromRgb(235,224,242)),FontSize=11,
            VerticalAlignment=VerticalAlignment.Center };
    }
    private static Path Icon(string data)
    {
        return new Path { Data=Geometry.Parse(data),Width=13,Height=13,Fill=Brushes.White,Stretch=Stretch.Uniform,
            IsHitTestVisible=false };
    }
    private static Button TransportButton(string label,string geometry)
    {
        var button=new Button { Width=37,Height=29,Margin=new Thickness(3,0,3,0),Content=Icon(geometry),
            Foreground=Brushes.White,ToolTip=label,Cursor=Cursors.Hand,BorderThickness=new Thickness(1) };
        AutomationProperties.SetName(button,label);
        var frame=new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.CornerRadiusProperty,new CornerRadius(9));
        frame.SetBinding(Border.BackgroundProperty,new System.Windows.Data.Binding("Background")
            { RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        frame.SetBinding(Border.BorderBrushProperty,new System.Windows.Data.Binding("BorderBrush")
            { RelativeSource=new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
        frame.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        var cp=new FrameworkElementFactory(typeof(ContentPresenter));
        cp.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        cp.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
        frame.AppendChild(cp);
        var template=new ControlTemplate(typeof(Button)) { VisualTree=frame };
        var hover=new Trigger { Property=UIElement.IsMouseOverProperty,Value=true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty,.78));
        template.Triggers.Add(hover);
        var disabled=new Trigger { Property=UIElement.IsEnabledProperty,Value=false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.33));
        template.Triggers.Add(disabled);
        button.Template=template;
        return button;
    }
    private Point Pointer()
    {
        var at=System.Windows.Forms.Cursor.Position;
        return pixelsToDip.Transform(new Point(at.X,at.Y));
    }
    private static System.Windows.Forms.Screen ScreenAtPointer()
    {
        return System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
    }
    private void SetPosition(Point point,System.Windows.Forms.Screen screen)
    {
        var area=screen.WorkingArea;
        Point start=pixelsToDip.Transform(new Point(area.Left,area.Top));
        Point end=pixelsToDip.Transform(new Point(area.Right,area.Bottom));
        window.Left=Math.Max(start.X,Math.Min(point.X,end.X-window.Width));
        window.Top=Math.Max(start.Y,Math.Min(point.Y,end.Y-ExpandedHeight-Math.Max(0,options.CoverSize-52)));
    }

    internal void ApplyAppearance(Color color,BitmapSource glassArt)
    {
        double size=options.CoverSize;
        double width=CardWidth+Math.Max(0,size-52);
        if(window.Width!=width || artwork.Width!=size)
        {
            window.Width=width;
            artwork.Width=artwork.Height=size;
            artwork.CornerRadius=new CornerRadius(Math.Min(18,size*.17));
            header.MinHeight=size;
            var position=new Point(window.Left,window.Top);
            var inverse=pixelsToDip;
            inverse.Invert();
            var point=inverse.Transform(position);
            SetPosition(position,System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)point.X,(int)point.Y)));
        }
        var brush=new LinearGradientBrush(
            Color.FromArgb(209,(byte)(25+color.R*.25),(byte)(21+color.G*.23),(byte)(32+color.B*.23)),
            Color.FromArgb(230,(byte)(13+color.R*.12),(byte)(12+color.G*.12),(byte)(20+color.B*.12)),63);
        surface.Background=brush;
        if(glassArt!=null)
        {
            var visual=new Grid { ClipToBounds=true };
            visual.Children.Add(new Image { Source=glassArt,Stretch=Stretch.UniformToFill,Opacity=.65 });
            visual.Children.Add(new Border { Background=brush });
            surface.Background=new VisualBrush(visual) { Stretch=Stretch.Fill,AlignmentX=AlignmentX.Center,AlignmentY=AlignmentY.Center };
        }
        timeline.Foreground=new LinearGradientBrush(
            Color.FromRgb((byte)(144+color.R*.39),(byte)(132+color.G*.40),(byte)(159+color.B*.35)),
            Color.FromRgb(251,231,248),0);
        surface.BorderBrush=new LinearGradientBrush(Color.FromArgb(216,238,222,248),
            Color.FromArgb(106,(byte)(180+color.R*.24),(byte)(170+color.G*.25),(byte)(190+color.B*.22)),48);
        foreach(var button in new[]{previous,play,next})
        {
            button.Background=new SolidColorBrush(Color.FromArgb(99,(byte)(99+color.R*.3),(byte)(90+color.G*.3),(byte)(105+color.B*.3)));
            button.BorderBrush=new SolidColorBrush(Color.FromArgb(106,241,224,246));
        }
        play.Background=new LinearGradientBrush(Color.FromArgb(157,(byte)(135+color.R*.32),(byte)(114+color.G*.32),(byte)(157+color.B*.32)),
            Color.FromArgb(132,101,67,124),50);
    }

    internal void CancelSeek() { scrubber.Cancel(); }

    internal void SetTrack(string text,BitmapSource image)
    {
        title.Text=text??"";
        artwork.Visibility=image==null?Visibility.Collapsed:Visibility.Visible;
        artwork.Background=image==null?null:new ImageBrush(image) { Stretch=Stretch.UniformToFill };
        SetDesktopVisible(desktopVisible);
    }
    internal void SetDesktopVisible(bool visible)
    {
        if(closed) return;
        desktopVisible=visible;
        if(visible && !string.IsNullOrWhiteSpace(title.Text))
        {
            bool raise=!window.IsVisible || handle==IntPtr.Zero || !IsWindowVisible(handle);
            if(!window.IsVisible) window.Show();
            if(handle!=IntPtr.Zero && !IsWindowVisible(handle)) ShowWindow(handle,4);
            if(raise && handle!=IntPtr.Zero) SetWindowPos(handle,new IntPtr(-1),0,0,0,0,0x53);
        }
        else if(window.IsVisible) window.Hide();
    }
    internal void Update(MediaFrame frame,double position,bool busy)
    {
        length=frame==null?0:frame.Duration;
        bool canPlay=frame!=null && frame.Play;
        bool playing=frame!=null && frame.Playing;
        string name=playing?"Pause":"Play";
        if(AutomationProperties.GetName(play)!=name)
        {
            AutomationProperties.SetName(play,name);
            play.ToolTip=name;
            play.Content=Icon(playing?"M3,1 H6 V15 H3 Z M10,1 H13 V15 H10 Z":"M3,0 L15,8 L3,16 Z");
        }
        previous.IsEnabled=!busy && frame!=null && frame.Previous;
        play.IsEnabled=!busy && canPlay;
        next.IsEnabled=!busy && frame!=null && frame.Next;
        timeline.IsEnabled=!busy && frame!=null && frame.Seek && length>0;
        if(!scrubber.Dragging) timeline.Value=length>0?Math.Max(0,Math.Min(1,position/length)):0;
        string currentText=length>0?FormatTime(scrubber.Dragging?timeline.Value*length:position):"--:--";
        string endText=length>0?FormatTime(length):"--:--";
        if(elapsed.Text!=currentText) elapsed.Text=currentText;
        if(duration.Text!=endText) duration.Text=endText;
    }
    private static string FormatTime(double value)
    {
        int sec=(int)Math.Max(0,value);
        return (sec/60)+":"+(sec%60).ToString("00");
    }
    private void Reveal()
    {
        if(transport.Visibility==Visibility.Visible) return;
        transport.Visibility=Visibility.Visible;
        DesktopLyrics.Fade(transport,1,130);
    }
    private void CollapseIfIdle()
    {
        if(dragging || scrubber.Dragging || window.IsMouseOver) return;
        transport.BeginAnimation(UIElement.OpacityProperty,null);
        transport.Opacity=0;
        transport.Visibility=Visibility.Collapsed;
    }
    public void Dispose()
    {
        if(closed) return;
        closed=true;
        window.Close();
    }
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd,int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd,int index,int value);
}
