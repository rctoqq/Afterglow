using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml;

internal sealed class Afterglow
{
    private readonly Window window;
    private readonly MediaBridge media = new MediaBridge();
    private readonly Catalog catalog = new Catalog();
    private readonly DispatcherTimer frameTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer readTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(360) };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Afterglow");
    private readonly Dictionary<string,BitmapImage> covers = new Dictionary<string,BitmapImage>();
    private readonly Dictionary<string,string> lyricCache = new Dictionary<string,string>();
    private readonly List<TextBlock> renderedWords = new List<TextBlock>();
    private readonly Color dim = Color.FromRgb(203,176,194);
    private readonly Color white = Color.FromRgb(255,245,250);
    private Color accent = Color.FromRgb(224,145,200);
    private MediaFrame frame;
    private DesktopOptions options;
    private DesktopLyrics desktop;
    private List<LyricLine> lyrics = new List<LyricLine>();
    private string[] desktopLines = new string[0];
    private string[][] desktopWords = new string[0][];
    private bool reading, closed, busy, scrubbing, full, dockVisible=true, following=true, waitingArt;
    private int activeLine=-2, activeWord=-1, lastFaded=-1, failures;
    private string key="", artKey="", artStatus="Waiting", lookupStatus="Waiting", mediaError="", notice="";
    private double playbackClockRate=1;
    private double readingAt, lastInput, noticeUntil, ignorePositionUntil, retryArtAt, retryLyricsAt, desktopPreviewUntil;
    private bool loadedArt, closing;
    private WindowState oldWindowState;
    private T UI<T>(string name) where T:class { return (T)window.FindName(name); }
    private double Now { get { return clock.Elapsed.TotalSeconds; } }
    private double Position
    {
        get
        {
            if (frame==null) return 0;
            double position=frame.Position+(frame.Playing?(Now-readingAt)*playbackClockRate:0);
            return Math.Max(0,frame.Duration>0?Math.Min(frame.Duration,position):position);
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var assembly=typeof(Afterglow).Assembly;
            Window window;
            using(var stream=assembly.GetManifestResourceStream("Afterglow.Window.xaml"))
            using(var reader=XmlReader.Create(stream)) window=(Window)XamlReader.Load(reader);
            using(var stream=assembly.GetManifestResourceStream("Afterglow.Icon.ico"))
                window.Icon=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            if (args.Contains("--smoke-test"))
            {
                foreach(string name in new[]{"Diagnostics","DesktopSettings","ToggleMainLyrics","Previous","PlayPause","Next","Progress","LyricsGlass","CoverGlass","LyricScroll","PlayerDock"})
                    if(window.FindName(name)==null) throw new InvalidOperationException("Missing UI control: "+name);
                var serializer=new JavaScriptSerializer();
                var sample=serializer.Deserialize<DesktopOptions>(serializer.Serialize(new DesktopOptions { SyncLeadMs=321, LedCustomColor="#ABCDEF" }));
                if(sample.SyncLeadMs!=321 || sample.LedCustomColor!="#ABCDEF") throw new InvalidOperationException("Settings serialization failed");
                var parsed=Lyrics.Parse("[00:01.00]one two\n[00:04.00]three",8);
                if(parsed.Count!=2 || parsed[0].Words.Count!=2) throw new InvalidOperationException("Lyrics parser failed");
                return 0;
            }
            var app=new Application { MainWindow=window, ShutdownMode=ShutdownMode.OnMainWindowClose };
            new Afterglow(window);
            return app.Run(window);
        }
        catch(Exception error)
        {
            if(!args.Contains("--smoke-test")) MessageBox.Show(error.Message,"Afterglow could not start",MessageBoxButton.OK,MessageBoxImage.Error);
            return 1;
        }
    }
    private Afterglow(Window window)
    {
        this.window=window;
        Directory.CreateDirectory(Path.Combine(data,"Lyrics"));
        try { options=new JavaScriptSerializer().Deserialize<DesktopOptions>(File.ReadAllText(Path.Combine(data,"desktop.json"))); }
        catch { }
        if (options==null) options=new DesktopOptions();
        options.Speed=Math.Max(60,Math.Min(480,options.Speed));
        options.SyncLeadMs=Math.Max(-1500,Math.Min(1500,options.SyncLeadMs));
        options.LedEdgeIntensity=Math.Max(0,Math.Min(100,options.LedEdgeIntensity));
        options.LedStyle=Math.Max(0,Math.Min(DesktopLyrics.LedStyles.Length-1,options.LedStyle));
        options.LedPalette=Math.Max(0,Math.Min(DesktopLyrics.LedPalettes.Length-1,options.LedPalette));
        options.LedMotionSpeed=Math.Max(0,Math.Min(100,options.LedMotionSpeed));
        options.Tint=Math.Max(0,Math.Min(46,options.Tint));
        options.Style=Math.Max(0,Math.Min(3,options.Style));
        window.Title="Afterglow 2.1.7";
        UI<Button>("Diagnostics").Content="v2.1.7";
        UI<Button>("Diagnostics").Click+=delegate
        {
            MessageBox.Show(window,"Connection: "+(mediaError.Length>0?mediaError:"OK")+"\nArtwork: "+artStatus+
                "\nLyrics: "+lookupStatus+"\nDesktop: "+(desktop==null?"Off":desktop.Mode)+"\n\n"+ReleaseInfo.Copyright+"\nProprietary software. Independent of Spotify.","Afterglow 2.1.7");
        };
        UI<Button>("DesktopSettings").Click+=delegate { Settings(); };
        UI<Button>("Fullscreen").Click+=delegate { Fullscreen(); };
        UI<Button>("ToggleMainLyrics").Click+=delegate
        {
            options.HideMainLyrics=!options.HideMainLyrics;
            ApplyMainView();
            SaveDesktopOptions();
        };
        UI<Button>("Previous").Click+=async delegate { await Command("previous",0); };
        UI<Button>("PlayPause").Click+=async delegate { await Command("play",0); };
        UI<Button>("Next").Click+=async delegate { await Command("next",0); };
        UI<Button>("ImportLyrics").Click+=delegate { Import(); };
        var coverMenu=new ContextMenu();
        var chooser=new MenuItem { Header="Choose cover image…" };
        chooser.Click+=delegate { ImportCover(); };
        coverMenu.Items.Add(chooser);
        UI<Border>("CoverGlass").ContextMenu=coverMenu;
        UI<Button>("Follow").Click+=delegate { following=true; Center(); };
        var lyricScroll=UI<ScrollViewer>("LyricScroll");
        lyricScroll.PreviewMouseWheel+=delegate { StopFollowing(); };
        lyricScroll.PreviewTouchDown+=delegate { StopFollowing(); };
        lyricScroll.PreviewKeyDown+=delegate(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.PageDown || e.Key==Key.PageUp || e.Key==Key.Home || e.Key==Key.End ||
               e.Key==Key.Up || e.Key==Key.Down) StopFollowing();
        };
        lyricScroll.AddHandler(System.Windows.Controls.Primitives.ScrollBar.ScrollEvent,
            new System.Windows.Controls.Primitives.ScrollEventHandler(delegate { StopFollowing(); }),true);
        var slider=UI<Slider>("Progress");
        slider.AddHandler(UIElement.PreviewMouseDownEvent,new MouseButtonEventHandler(delegate(object sender,MouseButtonEventArgs e)
        { if (e.ChangedButton==MouseButton.Left && slider.IsEnabled) scrubbing=true; }),true);
        slider.AddHandler(UIElement.PreviewMouseUpEvent,new MouseButtonEventHandler(async delegate(object sender,MouseButtonEventArgs e)
        {
            if (e.ChangedButton!=MouseButton.Left || !scrubbing) return;
            scrubbing=false;
            if (frame!=null) await Command("seek",slider.Value*frame.Duration);
        }),true);
        slider.LostMouseCapture+=delegate { scrubbing=false; };
        slider.KeyUp+=async delegate(object sender,KeyEventArgs e)
        {
            if (frame!=null && new[]{Key.Left,Key.Right,Key.Up,Key.Down,Key.Home,Key.End,Key.PageUp,Key.PageDown}.Contains(e.Key))
                await Command("seek",slider.Value*frame.Duration);
        };
        window.PreviewMouseMove+=delegate { Wake(); };
        window.PreviewKeyDown+=async delegate(object sender,KeyEventArgs e)
        {
            Wake();
            if (e.IsRepeat || Keyboard.Modifiers!=ModifierKeys.None || slider.IsKeyboardFocusWithin) return;
            if(e.Key==Key.F || (e.Key==Key.Escape && full)) { Fullscreen(); e.Handled=true; }
            else if(e.Key==Key.Space && !(e.OriginalSource is System.Windows.Controls.Primitives.ButtonBase))
                { e.Handled=true; await Command("play",0); }
            else if(e.Key==Key.Left || e.Key==Key.Right) { e.Handled=true; await Command(e.Key==Key.Left?"previous":"next",0); }
        };
        UI<Button>("RevealControls").Click+=delegate { Wake(); UI<Button>("PlayPause").Focus(); };
        readTimer.Tick+=async delegate { await Read(); };
        frameTimer.Tick+=delegate
        {
            try { Render(); }
            catch(Exception ex) { mediaError=ex.Message; }
        };
        window.Loaded+=async delegate
        {
            if (options.Enabled) SetDesktop();
            frameTimer.Start(); readTimer.Start(); await Read();
        };
        window.Closing+=delegate { closing=true; };
        window.Closed+=delegate
        {
            closed=true; frameTimer.Stop(); readTimer.Stop();
            if(desktop!=null) desktop.Dispose();
            catalog.Dispose();
        };
        SetLyrics("", "Start a song in the Spotify desktop app.");
        ApplyMainView();
    }
    private void Wake() { lastInput=Now; SetDock(true); }
    private void ApplyMainView()
    {
        bool hide=options.HideMainLyrics;
        UI<Border>("LyricsGlass").Visibility=hide?Visibility.Collapsed:Visibility.Visible;
        UI<TextBlock>("CoverHeading").Visibility=hide?Visibility.Collapsed:Visibility.Visible;
        UI<StackPanel>("CoverCaption").Visibility=hide?Visibility.Collapsed:Visibility.Visible;
        Grid.SetColumnSpan(UI<Border>("CoverGlass"),hide?3:1);
        UI<Button>("ToggleMainLyrics").Content=hide?"Show lyrics":"Hide lyrics";
        if(!hide && lyrics.Count>0) { activeLine=-2; activeWord=-1; lastFaded=-1; following=true; }
        Wake();
    }
    private void SetDock(bool visible)
    {
        var dock=UI<Border>("PlayerDock");
        if(options.HideMainLyrics) visible=true;
        if(dockVisible==visible) return;
        dockVisible=visible;
        dock.IsHitTestVisible=visible; dock.IsEnabled=visible;
        UI<Button>("RevealControls").Visibility=visible?Visibility.Collapsed:Visibility.Visible;
        DesktopLyrics.Fade(dock,visible?1:0,340);
    }
    private async Task Read()
    {
        if(reading || closed) return;
        reading=true;
        try
        {
            var next=await media.Read();
            if(closed) return;
            double nextRate=1;
            if(next!=null && frame!=null && next.Title==frame.Title && next.Artist==frame.Artist && next.Album==frame.Album)
            {
                double predicted=Position;
                if(Now<ignorePositionUntil || !next.HasPosition) next.Position=predicted;
                else if(frame.Playing && next.Playing)
                {
                    double error=next.Position-predicted;
                    if(Math.Abs(error)<.55)
                    {
                        next.Position=predicted;
                        nextRate=1+Math.Max(-.12,Math.Min(.12,error*.35));
                    }
                    else if(desktop!=null) desktop.ResetTrail();
                }
            }
            frame=next; playbackClockRate=nextRate; readingAt=Now; failures=0; mediaError="";
            var nextKey=next==null || next.Title.Length==0 ? "" : TrackKey(next.Title,next.Artist,next.Album);
            if(nextKey!=key) TrackChanged(next,nextKey);
            if(frame!=null && key!="" && !loadedArt && !waitingArt && Now>=retryArtAt)
            {
                retryArtAt=Now+60;
                LoadArt(frame,key,artKey);
            }
            if(frame!=null && key!="" && retryLyricsAt>0 && Now>=retryLyricsAt)
            {
                retryLyricsAt=0; LoadLyrics(frame,key);
            }
            UpdateControls();
        }
        catch(Exception ex)
        {
            mediaError=ex.GetBaseException().Message;
            if(++failures>=3) { media.Reset(); failures=0; }
            UI<TextBlock>("Connection").Text="Reconnecting to Spotify";
            foreach(string id in new[]{"PlayPause","Previous","Next"}) UI<Button>(id).IsEnabled=false;
            UI<Slider>("Progress").IsEnabled=false;
        }
        finally { reading=false; }
    }
    private void TrackChanged(MediaFrame item,string id)
    {
        key=id; loadedArt=false; waitingArt=false; retryArtAt=0; retryLyricsAt=0; artStatus="Waiting"; lookupStatus="Waiting";
        artKey=item==null?"":Catalog.Edition(item.Album)+"|"+Catalog.Normalize(Catalog.Lead(item.Artist));
        if(item!=null && item.Album.Length==0) artKey=key;
        UI<TextBlock>("TrackTitle").Text=id.Length==0?"Nothing playing":item.Title;
        UI<TextBlock>("TrackByline").Text=id.Length==0?"Start a song in the Spotify desktop app.":
            string.Join(" · ",new[]{item.Artist,item.Album}.Where(x=>x.Length>0));
        UI<Button>("ImportLyrics").IsEnabled=id.Length>0;
        BitmapImage saved;
        var manual=id.Length>0?ReadCoverOverride(artKey):null;
        if(manual!=null) { SetCover(manual); loadedArt=true; artStatus="Imported cover"; }
        else if(id.Length>0 && covers.TryGetValue(artKey,out saved)) { SetCover(saved); loadedArt=true; artStatus="Cached"; }
        else SetCover(null);
        SetLyrics("",id.Length==0?"Waiting for Spotify":"Looking up lyrics…");
        if(id.Length>0) LoadLyrics(item,id);
    }
    private async void LoadLyrics(MediaFrame item,string id)
    {
        try
        {
            string value;
            var path=Path.Combine(data,"Lyrics",id+".lrc");
            if(File.Exists(path)) value=File.ReadAllText(path);
            else if(!lyricCache.TryGetValue(id,out value))
            {
                value=await catalog.Lyrics(item);
                if(closed) return;
                if(lyricCache.Count>=120) lyricCache.Clear();
                lyricCache[id]=value;
            }
            if(key!=id) return;
            if(File.Exists(path)) value=File.ReadAllText(path);
            lookupStatus=value.Length==0?"No matching lyrics":"Loaded";
            SetLyrics(value,lookupStatus);
        }
        catch(Exception ex)
        {
            if(key!=id || closed) return;
            lookupStatus=ex.GetBaseException().Message;
            retryLyricsAt=Now+45;
            SetLyrics("","Lyrics lookup is unavailable");
        }
    }
    private async void LoadArt(MediaFrame item,string id,string album)
    {
        waitingArt=true;
        BitmapImage bitmap=null;
        try
        {
            try { bitmap=await media.Artwork(item.Thumbnail); }
            catch(Exception ex) { if(key==id) artStatus=ex.GetBaseException().Message; }
            if(bitmap==null) bitmap=await ArtworkService.Find(catalog,item);
            if(closed || key!=id || loadedArt) return;
            if(bitmap!=null)
            {
                if(covers.Count>=80) covers.Clear();
                covers[album]=bitmap; loadedArt=true; SetCover(bitmap); artStatus="Loaded";
            }
            else artStatus="No matching cover yet";
        }
        catch(Exception ex) { if(key==id) artStatus=ex.GetBaseException().Message; }
        finally { if(key==id) waitingArt=false; }
    }
    private string CoverOverridePath(string id)
    {
        return Path.Combine(data,"Artwork",TrackKey(id,"","")+".image");
    }
    private BitmapImage ReadCoverOverride(string id)
    {
        string path=CoverOverridePath(id);
        try
        {
            return File.Exists(path) && new FileInfo(path).Length<=8000000 ?
                ArtworkService.Decode(File.ReadAllBytes(path)) : null;
        }
        catch (Exception) { return null; }
    }
    private void ImportCover()
    {
        if(key.Length==0) { Notice("Play a track before choosing a cover."); return; }
        string item=artKey;
        var picker=new Microsoft.Win32.OpenFileDialog { Filter="Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp" };
        try
        {
            if(picker.ShowDialog(window)!=true) return;
            if(new FileInfo(picker.FileName).Length>8000000) { Notice("Choose a cover under 8 MB."); return; }
            var bytes=File.ReadAllBytes(picker.FileName);
            var image=ArtworkService.Decode(bytes);
            if(image==null) { Notice("That cover could not be opened."); return; }
            Directory.CreateDirectory(Path.Combine(data,"Artwork"));
            File.WriteAllBytes(CoverOverridePath(item),bytes);
            if(item==artKey)
            {
                loadedArt=true;
                artStatus="Imported cover";
                SetCover(image);
                Notice("Cover saved for this album.");
            }
        }
        catch(Exception error) { Notice(error.GetBaseException().Message); }
    }
    private void SetCover(BitmapImage image)
    {
        UI<Image>("Cover").Source=image;
        accent=Color.FromRgb(224,145,200);
        if(image!=null)
        {
            try
            {
                var small=new TransformedBitmap(image,new ScaleTransform(26.0/image.PixelWidth,26.0/image.PixelHeight));
                var sampled=new FormatConvertedBitmap(small,PixelFormats.Bgra32,null,0);
                var bytes=new byte[sampled.PixelWidth*sampled.PixelHeight*4];
                sampled.CopyPixels(bytes,sampled.PixelWidth*4,0);
                var bins=new Dictionary<int,double[]>();
                for(int i=0;i<bytes.Length;i+=4)
                {
                    double r=bytes[i+2],g=bytes[i+1],b=bytes[i], hi=Math.Max(r,Math.Max(g,b)),lo=Math.Min(r,Math.Min(g,b));
                    if(hi<26 || bytes[i+3]<200) continue;
                    var c=hi-lo;
                    var hue=c<24 ? -1 : (hi==r?(g-b)/c:hi==g?2+(b-r)/c:4+(r-g)/c);
                    int bin=c<24?-1:(int)Math.Floor(((hue+6)%6)*2);
                    double[] dataBin;
                    if(!bins.TryGetValue(bin,out dataBin)) bins[bin]=dataBin=new double[4];
                    var weight=c<24?.19:.42+c/255;
                    dataBin[0]+=weight; dataBin[1]+=r*weight; dataBin[2]+=g*weight; dataBin[3]+=b*weight;
                }
                var best=bins.Values.OrderByDescending(x=>x[0]).FirstOrDefault();
                if(best!=null) accent=Color.FromRgb((byte)(best[1]/best[0]),(byte)(best[2]/best[0]),(byte)(best[3]/best[0]));
            }
            catch(Exception) { }
        }
        Color ink=Color.FromRgb(20,14,27);
        UI<Grid>("Scene").Background=new LinearGradientBrush(Mix(ink,accent,.3),Mix(ink,accent,.13),32);
        var glass=new LinearGradientBrush(Mix(ink,accent,.39,114),Mix(ink,accent,.18,138),37);
        var rim=new LinearGradientBrush(Mix(Colors.White,accent,.55,140),Mix(Colors.White,accent,.45,54),58);
        foreach(var id in new[]{"HeaderGlass","CoverGlass","LyricsGlass","PlayerDock"})
        {
            UI<Border>(id).Background=glass; UI<Border>(id).BorderBrush=rim;
        }
        UI<Slider>("Progress").Foreground=new LinearGradientBrush(Mix(Colors.White,accent,.76),Mix(Colors.White,accent,.30),0);
        UI<Button>("PlayPause").Background=new LinearGradientBrush(white,Mix(white,accent,.6),55);
        foreach(var id in new[]{"AmbientLeft","AmbientRight"})
        {
            var shape=UI<System.Windows.Shapes.Rectangle>(id);
            var fill=(RadialGradientBrush)((RadialGradientBrush)shape.Fill).CloneCurrentValue();
            fill.GradientStops[0].Color=Mix(ink,accent,.75,145);
            for(int i=1;i<fill.GradientStops.Count;i++) fill.GradientStops[i].Color=Mix(ink,accent,.75,(byte)(i+1==fill.GradientStops.Count?0:45));
            shape.Fill=fill;
        }
        if(desktop!=null)
        {
            desktop.ApplyAppearance(accent);
            desktop.SetTrack(key,frame==null?"":frame.Title,image);
        }
    }
    private static Color Mix(Color a,Color b,double ratio,byte alpha=255)
    {
        return Color.FromArgb(alpha,(byte)(a.R+(b.R-a.R)*ratio),(byte)(a.G+(b.G-a.G)*ratio),(byte)(a.B+(b.B-a.B)*ratio));
    }
    private void SetLyrics(string value,string status)
    {
        lyrics=Lyrics.Parse(value,frame==null?0:frame.Duration);
        desktopLines=new string[lyrics.Count];
        desktopWords=new string[lyrics.Count][];
        for(int i=0;i<lyrics.Count;i++)
        {
            int depth=0;
            var line=lyrics[i];
            desktopLines[i]=System.Text.RegularExpressions.Regex.Replace(WithoutAsides(line.Text,ref depth),@"\s+"," ").Trim();
            depth=0;
            desktopWords[i]=new string[line.Words.Count];
            for(int j=0;j<line.Words.Count;j++)
                desktopWords[i][j]=WithoutAsides(line.Words[j].Text,ref depth).Trim();
        }
        activeLine=-2; activeWord=-1; lastFaded=-1; following=true; renderedWords.Clear();
        UI<Button>("Follow").Visibility=Visibility.Collapsed;
        UI<StackPanel>("LyricStack").Children.Clear();
        UI<ScrollViewer>("LyricScroll").ScrollToTop();
        UI<TextBlock>("LyricStatus").Text=lyrics.Count==0?status:lyrics[0].At<0?"Untimed lyrics":
            lyrics.Any(x=>!x.Exact)?"Estimated word timing":"Word-synced lyrics";
        if(lyrics.Count==0)
            UI<StackPanel>("LyricStack").Children.Add(new TextBlock { Text=status,Foreground=new SolidColorBrush(dim),FontSize=23,TextWrapping=TextWrapping.Wrap });
    }
    private static string WithoutAsides(string text,ref int depth)
    {
        var result=new StringBuilder();
        foreach(char c in text)
        {
            if(c=='(' || c=='[') { depth++; continue; }
            if(c==')' || c==']') { if(depth>0) depth--; continue; }
            if(depth==0) result.Append(c);
        }
        return result.ToString();
    }
    private void Render()
    {
        if(closing) return;
        if(!options.HideMainLyrics && !scrubbing && Now-lastInput>3.6 && !UI<Border>("PlayerDock").IsKeyboardFocusWithin) SetDock(false);
        if(notice.Length>0 && Now>=noticeUntil) { notice=""; UI<TextBlock>("Notice").Text=""; }
        double position=Position;
        double duration=frame==null?0:frame.Duration;
        if(!scrubbing) UI<Slider>("Progress").Value=duration>0?position/duration:0;
        UI<TextBlock>("Elapsed").Text=duration>0?Time(scrubbing?UI<Slider>("Progress").Value*duration:position):"--:--";
        UI<TextBlock>("Duration").Text=duration>0?Time(duration):"--:--";
        if(lyrics.Count==0 || options.HideMainLyrics) { RenderDesktop(position); return; }
        double lyricPosition=frame!=null && frame.Playing?position+options.SyncLeadMs/1000.0:position;
        bool timed=lyrics[0].At>=0;
        int line=timed && frame!=null?LastBefore(lyrics.Count,i=>lyrics[i].At,lyricPosition):-1;
        if(line!=activeLine) ShowLines(line,timed);
        int word=-1;
        if(line>=0 && lyricPosition<lyrics[line].End)
            word=LastBefore(lyrics[line].Words.Count,i=>lyrics[line].Words[i].At,lyricPosition);
        if(word!=activeWord)
        {
            if(lastFaded>=0 && lastFaded<renderedWords.Count) renderedWords[lastFaded].Effect=null;
            if(activeWord>=0 && activeWord<renderedWords.Count) Glow(renderedWords[activeWord],false,accent);
            lastFaded=activeWord;
            activeWord=word;
            if(word>=0 && word<renderedWords.Count) Glow(renderedWords[word],true,accent);
        }
        RenderDesktop(position);
    }
    private void RenderDesktop(double position)
    {
        if(desktop==null) return;
        desktop.UpdatePlayback(frame,position,busy);
        if(Now<desktopPreviewUntil)
        {
            var sample=new[]{"Lyrics","on","your","desktop"};
            int slot=(int)((12-(desktopPreviewUntil-Now))/.70)%sample.Length;
            desktop.ShowText(options.Style==2?"Lyrics on your desktop":sample[Math.Max(0,slot)],"preview:"+(options.Style==2?0:slot));
            return;
        }
        string text=null;
        int line=-1,word=-1;
        if(frame!=null && frame.Playing && lyrics.Count>0 && lyrics[0].At>=0)
        {
            double desktopPosition=position+options.SyncLeadMs/1000.0;
            line=LastBefore(lyrics.Count,i=>lyrics[i].At,desktopPosition);
            if(line>=0 && desktopPosition<lyrics[line].End)
            {
                if(options.Style==2) text=desktopLines[line];
                else
                {
                    word=LastBefore(lyrics[line].Words.Count,i=>lyrics[line].Words[i].At,desktopPosition);
                    if(word>=0) text=desktopWords[line][word];
                }
            }
        }
        if(string.IsNullOrWhiteSpace(text)) text=null;
        desktop.ShowText(text,text==null?null:key+":"+line+":"+(options.Style==2?0:word));
    }
    private static int LastBefore(int count,Func<int,double> at,double now)
    {
        int lo=0, hi=count;
        while(lo<hi)
        {
            int mid=lo+(hi-lo)/2;
            if(at(mid)<=now) lo=mid+1; else hi=mid;
        }
        return lo-1;
    }
    private void StopFollowing()
    {
        if(lyrics.Count==0 || lyrics[0].At<0) return;
        following=false;
        UI<Button>("Follow").Visibility=Visibility.Visible;
    }
    private void ShowLines(int index,bool timed)
    {
        var stack=UI<StackPanel>("LyricStack");
        if(stack.Children.Count!=lyrics.Count)
        {
            stack.Children.Clear();
            for(int i=0;i<lyrics.Count;i++)
            {
                LyricLine lyric=lyrics[i];
                var line=new TextBlock { Text=lyric.Text,FontSize=38,FontWeight=FontWeights.Bold,TextWrapping=TextWrapping.Wrap,
                    Margin=new Thickness(0,0,0,12),Foreground=new SolidColorBrush(dim),Tag=i };
                if(timed)
                {
                    line.Cursor=Cursors.Hand;
                    line.MouseLeftButtonUp+=async delegate { await Command("seek",lyric.At); };
                }
                stack.Children.Add(line);
            }
        }

        // Update lyric rows in place so a playback change cannot reset a manual scroll position.
        int oldIndex=activeLine;
        if(oldIndex>=0 && oldIndex<stack.Children.Count) ((TextBlock)stack.Children[oldIndex]).Text=lyrics[oldIndex].Text;
        else if(oldIndex==-2)
            for(int i=0;i<stack.Children.Count;i++) ((TextBlock)stack.Children[i]).Text=lyrics[i].Text;
        activeLine=index; activeWord=-1; lastFaded=-1; renderedWords.Clear();
        var pastBrush=new SolidColorBrush(Mix(dim,Colors.Black,.20));
        var upcomingBrush=new SolidColorBrush(dim);
        for(int i=0;i<stack.Children.Count;i++) ((TextBlock)stack.Children[i]).Foreground=i<index?pastBrush:upcomingBrush;
        if(index>=0 && lyrics[index].Words.Count>0)
        {
            var line=(TextBlock)stack.Children[index];
            line.Inlines.Clear();
            foreach(var word in lyrics[index].Words)
            {
                var part=new TextBlock { Text=word.Text.Trim(),FontSize=line.FontSize,FontWeight=line.FontWeight,
                    Foreground=new SolidColorBrush(dim),IsHitTestVisible=false };
                line.Inlines.Add(new InlineUIContainer(part) { BaselineAlignment=BaselineAlignment.Baseline });
                if(word.Text.Length>0 && char.IsWhiteSpace(word.Text[word.Text.Length-1])) line.Inlines.Add(new Run(" "));
                renderedWords.Add(part);
            }
        }
        if(following) window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(
            delegate { if(activeLine==index && following) Center(); }));
    }
    private void Center()
    {
        if(activeLine<0) return;
        following=true; UI<Button>("Follow").Visibility=Visibility.Collapsed;
        var scroll=UI<ScrollViewer>("LyricScroll");
        var line=UI<StackPanel>("LyricStack").Children.OfType<TextBlock>().FirstOrDefault(x=>x.Tag is int && (int)x.Tag==activeLine);
        if(line==null || line.ActualHeight<=0) return;
        var top=line.TranslatePoint(new Point(0,0),scroll).Y+scroll.VerticalOffset;
        scroll.ScrollToVerticalOffset(Math.Max(0,top-(scroll.ViewportHeight-line.ActualHeight)*.48));
    }
    private void Glow(TextBlock part,bool on,Color color)
    {
        var brush=(SolidColorBrush)part.Foreground;
        var before=brush.Color;
        Color after=on?white:dim;
        brush.BeginAnimation(SolidColorBrush.ColorProperty,null); brush.Color=after;
        if(SystemParameters.ClientAreaAnimation)
            brush.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(before,after,TimeSpan.FromMilliseconds(175)){ FillBehavior=FillBehavior.Stop });
        var glow=part.Effect as DropShadowEffect;
        if(glow==null && !on) return;
        if(glow==null)
        {
            glow=new DropShadowEffect { Color=Mix(white,color,.70),BlurRadius=20,ShadowDepth=0,Opacity=0 };
            part.Effect=glow;
        }
        double previous=glow.Opacity,target=on?.76:0;
        glow.BeginAnimation(DropShadowEffect.OpacityProperty,null);
        glow.Opacity=target;
        if(SystemParameters.ClientAreaAnimation)
            glow.BeginAnimation(DropShadowEffect.OpacityProperty,new DoubleAnimation(previous,target,TimeSpan.FromMilliseconds(180)){ FillBehavior=FillBehavior.Stop });
    }
    private void UpdateControls()
    {
        UI<TextBlock>("Connection").Text=frame==null?"Waiting for Spotify":frame.Playing?"Spotify · Playing":"Spotify · Paused";
        var play=UI<Button>("PlayPause");
        play.Tag=frame!=null && frame.Playing;
        play.IsEnabled=frame!=null && frame.Play && !busy;
        UI<Button>("Previous").IsEnabled=frame!=null && frame.Previous && !busy;
        UI<Button>("Next").IsEnabled=frame!=null && frame.Next && !busy;
        UI<Slider>("Progress").IsEnabled=frame!=null && frame.Seek && frame.Duration>0 && !busy;
    }
    private async Task Command(string name,double target)
    {
        if(busy || frame==null) return;
        if(name=="seek" && (!frame.Seek || frame.Duration<=0)) { Notice("This Spotify session does not expose seeking."); return; }
        var commandFrame=frame;
        string id=key;
        busy=true; UpdateControls();
        try
        {
            if(!await media.Command(commandFrame,name,target)) Notice("Spotify declined the command.");
            else if(name=="seek" && key==id && frame!=null)
            {
                frame.Position=Math.Min(frame.Duration,Math.Max(0,target)); readingAt=Now; playbackClockRate=1; ignorePositionUntil=Now+.6;
                following=true;
                if(desktop!=null) desktop.ResetTrail();
            }
        }
        catch(Exception ex) { Notice(ex.GetBaseException().Message); }
        finally { busy=false; if(!closed) UpdateControls(); }
    }
    private void Notice(string message)
    {
        notice=message; noticeUntil=Now+5; UI<TextBlock>("Notice").Text=message;
    }
    private void Fullscreen()
    {
        if(!full)
        {
            oldWindowState=window.WindowState; window.WindowState=WindowState.Normal;
            window.WindowStyle=WindowStyle.None; window.WindowState=WindowState.Maximized;
        }
        else { window.WindowStyle=WindowStyle.SingleBorderWindow; window.WindowState=oldWindowState; }
        full=!full;
        var toggle=UI<Button>("Fullscreen");
        toggle.ToolTip=full?"Exit fullscreen (F or Esc)":"Fullscreen (F)";
        AutomationProperties.SetName(toggle,full?"Exit fullscreen":"Enter fullscreen");
    }
    private static string Time(double value)
    {
        int seconds=(int)Math.Max(0,value);
        return (seconds/60).ToString(CultureInfo.InvariantCulture)+":"+(seconds%60).ToString("00",CultureInfo.InvariantCulture);
    }
    private static string TrackKey(string title,string artist,string album)
    {
        using(var sha=SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(title+"\0"+artist+"\0"+album))).Replace("-","");
    }
    private Window Dialog(string title,Panel body,double height)
    {
        return new Window { Title=title, Owner=window, WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=460,Height=height,ResizeMode=ResizeMode.NoResize,Background=new SolidColorBrush(Color.FromRgb(31,22,40)),
            Foreground=new SolidColorBrush(white),Content=body };
    }
    private static TextBlock Label(string text)
    {
        return new TextBlock { Text=text,Margin=new Thickness(0,9,0,4),FontSize=14,TextWrapping=TextWrapping.Wrap };
    }
    private void SetDesktop()
    {
        if(!options.Enabled)
        {
            if(desktop!=null) desktop.Dispose();
            desktop=null; return;
        }
        try
        {
            if(desktop==null) desktop=new DesktopLyrics(options,Command,SaveDesktopOptions);
            desktop.ApplyAppearance(accent);
            desktop.SetTrack(key,frame==null?"":frame.Title,UI<Image>("Cover").Source as BitmapSource);
        }
        catch(Exception error)
        {
            options.Enabled=false;
            if(desktop!=null) desktop.Dispose();
            desktop=null;
            Notice("Could not enable desktop lyrics: "+error.Message);
        }
    }
    private void SaveDesktopOptions()
    {
        try { File.WriteAllText(Path.Combine(data,"desktop.json"),new JavaScriptSerializer().Serialize(options)); }
        catch(Exception ex) { Notice(ex.Message); }
    }
    private Button SettingsButton(string label)
    {
        return new Button { Style=window.TryFindResource(typeof(Button)) as Style,Content=label,Padding=new Thickness(14,8,14,8),Margin=new Thickness(0,0,7,0),
            BorderThickness=new Thickness(1),Foreground=new SolidColorBrush(white),
            BorderBrush=new SolidColorBrush(Color.FromRgb(107,79,122)),
            Background=new SolidColorBrush(Color.FromRgb(55,37,67)) };
    }
    private CheckBox SettingsCheck(string text,bool selected)
    {
        return new CheckBox { Content=text,IsChecked=selected,Foreground=new SolidColorBrush(white),
            FontSize=14,Margin=new Thickness(0,7,0,7) };
    }
    private ListBox SettingsChoices(string label,string[] labels,int selected,Func<int,Color> swatch=null)
    {
        var list=new ListBox { Background=Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(0),
            SelectionMode=SelectionMode.Single,Margin=new Thickness(0,2,0,7) };
        AutomationProperties.SetName(list,label);
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        list.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        var tile=new FrameworkElementFactory(typeof(Border),"Tile");
        tile.SetValue(Border.CornerRadiusProperty,new CornerRadius(10));
        tile.SetValue(Border.BackgroundProperty,new SolidColorBrush(Color.FromRgb(42,29,54)));
        tile.SetValue(Border.BorderBrushProperty,new SolidColorBrush(Color.FromRgb(78,59,92)));
        tile.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        tile.SetValue(Border.PaddingProperty,new Thickness(11,7,11,7));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));
        tile.AppendChild(content);
        var template=new ControlTemplate(typeof(ListBoxItem)){ VisualTree=tile };
        var hovered=new Trigger { Property=UIElement.IsMouseOverProperty,Value=true };
        hovered.Setters.Add(new Setter(Border.BackgroundProperty,new SolidColorBrush(Color.FromRgb(66,42,83)),"Tile"));
        template.Triggers.Add(hovered);
        var focused=new Trigger { Property=UIElement.IsKeyboardFocusWithinProperty,Value=true };
        focused.Setters.Add(new Setter(Border.BorderBrushProperty,new SolidColorBrush(Color.FromRgb(228,180,255)),"Tile"));
        template.Triggers.Add(focused);
        var active=new Trigger { Property=ListBoxItem.IsSelectedProperty,Value=true };
        active.Setters.Add(new Setter(Border.BackgroundProperty,new LinearGradientBrush(
            Color.FromRgb(100,53,130),Color.FromRgb(73,43,111),35),"Tile"));
        active.Setters.Add(new Setter(Border.BorderBrushProperty,new SolidColorBrush(Color.FromRgb(216,150,250)),"Tile"));
        template.Triggers.Add(active);
        for(int i=0;i<labels.Length;i++)
        {
            var row=new StackPanel { Orientation=Orientation.Horizontal };
            if(swatch!=null)
            {
                var dot=new Border { Width=11,Height=11,CornerRadius=new CornerRadius(6),Margin=new Thickness(0,0,6,0),
                    VerticalAlignment=VerticalAlignment.Center,Background=new SolidColorBrush(swatch(i)) };
                row.Children.Add(dot);
            }
            row.Children.Add(new TextBlock { Text=labels[i],Foreground=new SolidColorBrush(white),FontSize=13 });
            var item=new ListBoxItem { Content=row,Template=template,Margin=new Thickness(0,0,6,6),Cursor=Cursors.Hand };
            AutomationProperties.SetName(item,labels[i]);
            list.Items.Add(item);
        }
        list.SelectedIndex=selected;
        return list;
    }
    private void Settings()
    {
        var root=new DockPanel { Margin=new Thickness(22) };
        var dialog=Dialog("Afterglow settings",root,480);
        dialog.Width=560;
        dialog.Height=520;
        dialog.Background=new LinearGradientBrush(Color.FromRgb(34,22,46),Color.FromRgb(19,15,28),52);

        var heading=new StackPanel { Margin=new Thickness(1,0,0,13) };
        DockPanel.SetDock(heading,Dock.Top);
        root.Children.Add(heading);
        heading.Children.Add(new TextBlock { Text="Settings",FontSize=26,FontWeight=FontWeights.SemiBold,Foreground=new SolidColorBrush(white) });
        var tabs=new StackPanel { Orientation=Orientation.Horizontal,Margin=new Thickness(0,10,0,0) };
        heading.Children.Add(tabs);

        var footer=new DockPanel { Margin=new Thickness(0,13,0,0),LastChildFill=false };
        DockPanel.SetDock(footer,Dock.Bottom);
        root.Children.Add(footer);
        var latest=SettingsButton("Updates");
        latest.ToolTip="Open the official release page in your browser.";
        latest.Click+=delegate
        {
            try
            {
                if(string.IsNullOrEmpty(ReleaseInfo.UpdateUrl))
                {
                    MessageBox.Show(dialog,"An official release page has not been configured yet.","Afterglow updates");
                    return;
                }
                Process.Start(new ProcessStartInfo(ReleaseInfo.UpdateUrl) { UseShellExecute=true });
            }
            catch(Exception ex) { Notice(ex.Message); }
        };
        footer.Children.Add(latest);
        var buttons=new StackPanel { Orientation=Orientation.Horizontal };
        DockPanel.SetDock(buttons,Dock.Right);
        footer.Children.Add(buttons);
        var preview=SettingsButton("Preview desktop");
        var apply=SettingsButton("Apply");
        apply.IsDefault=true;
        apply.Background=new SolidColorBrush(Color.FromRgb(94,48,106));
        buttons.Children.Add(preview); buttons.Children.Add(apply);

        var panel=new Border { CornerRadius=new CornerRadius(15),Padding=new Thickness(17,9,17,15),
            BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromRgb(79,57,93)),
            Background=new SolidColorBrush(Color.FromArgb(155,52,35,64)) };
        root.Children.Add(panel);
        var scroll=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        panel.Child=scroll;
        var desktopPage=new StackPanel();
        var lyricsPage=new StackPanel();
        var lookPage=new StackPanel();
        var pages=new[]{desktopPage,lyricsPage,lookPage};
        var tabButtons=new[]{SettingsButton("Desktop"),SettingsButton("Lyrics & sync"),SettingsButton("Appearance")};
        Action<int> select=delegate(int chosen)
        {
            scroll.Content=pages[chosen];
            scroll.ScrollToTop();
            for(int i=0;i<tabButtons.Length;i++)
                tabButtons[i].Background=new SolidColorBrush(i==chosen?Color.FromRgb(103,54,117):Color.FromRgb(55,37,67));
        };
        for(int i=0;i<tabButtons.Length;i++)
        {
            int index=i;
            tabButtons[i].Click+=delegate { select(index); };
            tabs.Children.Add(tabButtons[i]);
        }
        select(0);

        var enable=SettingsCheck("Show lyrics on the desktop",options.Enabled);
        desktopPage.Children.Add(enable);
        var behind=SettingsCheck("Try behind desktop icons",options.BehindIcons);
        desktopPage.Children.Add(behind);
        desktopPage.Children.Add(Label("Animation"));
        var modes=SettingsChoices("Lyric animation",new[]{"Fast word pop","Word crossfade","Full line crossfade","Random trail"},options.Style);
        desktopPage.Children.Add(modes);
        desktopPage.Children.Add(Label("Position"));
        var position=SettingsChoices("Lyric position",new[]{"Center","Lower center"},options.Position==1?1:0);
        desktopPage.Children.Add(position);

        var showMain=SettingsCheck("Show lyrics in the main player",!options.HideMainLyrics);
        lyricsPage.Children.Add(showMain);
        var syncLabel=Label("Lyrics sync");
        lyricsPage.Children.Add(syncLabel);
        var sync=new Slider { Minimum=-1500,Maximum=1500,Value=options.SyncLeadMs,TickFrequency=20,IsSnapToTickEnabled=true };
        lyricsPage.Children.Add(sync);
        var help=Label("Move right when lyrics appear late. This adjusts the player and desktop together.");
        help.Foreground=new SolidColorBrush(dim);
        lyricsPage.Children.Add(help);
        var wordFadeLabel=Label("Previous word fade · Random trail");
        lyricsPage.Children.Add(wordFadeLabel);
        var wordFade=SettingsChoices("Previous word fade",new[]{"Current","Slow"},options.SlowPreviousWordFade?1:0);
        wordFade.IsEnabled=modes.SelectedIndex==3;
        lyricsPage.Children.Add(wordFade);
        modes.SelectionChanged+=delegate { wordFade.IsEnabled=modes.SelectedIndex==3; position.IsEnabled=modes.SelectedIndex!=3; };
        position.IsEnabled=modes.SelectedIndex!=3;
        var speedLabel=Label("Transition speed");
        lyricsPage.Children.Add(speedLabel);
        var speed=new Slider { Minimum=60,Maximum=480,Value=options.Speed };
        lyricsPage.Children.Add(speed);

        var led=SettingsCheck("Desktop LED border",options.LedEdgeEnabled);
        lookPage.Children.Add(led);
        var ledPanel=new StackPanel();
        lookPage.Children.Add(ledPanel);
        ledPanel.IsEnabled=options.LedEdgeEnabled;
        led.Checked+=delegate { ledPanel.IsEnabled=true; ledPanel.Opacity=1; };
        led.Unchecked+=delegate { ledPanel.IsEnabled=false; ledPanel.Opacity=.52; };
        ledPanel.Opacity=options.LedEdgeEnabled?1:.52;
        ledPanel.Children.Add(Label("Trail style"));
        var ledStyle=SettingsChoices("LED trail style",DesktopLyrics.LedStyles,options.LedStyle);
        ledPanel.Children.Add(ledStyle);
        ledPanel.Children.Add(Label("Color palette"));
        var palette=SettingsChoices("LED color",DesktopLyrics.LedPalettes,options.LedPalette,
            i=>DesktopLyrics.LedColor(i,accent,options.LedCustomColor));
        ledPanel.Children.Add(palette);
        var customPanel=new StackPanel { Margin=new Thickness(0,0,0,5) };
        customPanel.Children.Add(Label("Custom color · Hex #RRGGBB"));
        var custom=new TextBox { Text=options.LedCustomColor,MaxLength=7,Width=122,HorizontalAlignment=HorizontalAlignment.Left,
            Background=new SolidColorBrush(Color.FromRgb(35,22,48)),Foreground=new SolidColorBrush(white),
            BorderBrush=new SolidColorBrush(Color.FromRgb(116,82,135)),Padding=new Thickness(8,5,8,5) };
        var validation=new TextBlock { Foreground=new SolidColorBrush(Color.FromRgb(255,160,185)),FontSize=12 };
        customPanel.Children.Add(custom);
        customPanel.Children.Add(validation);
        ledPanel.Children.Add(customPanel);
        Action colorPage=delegate
        {
            customPanel.Visibility=palette.SelectedIndex==DesktopLyrics.LedPalettes.Length-1?Visibility.Visible:Visibility.Collapsed;
            validation.Text="";
        };
        palette.SelectionChanged+=delegate { colorPage(); };
        colorPage();
        var ledLabel=Label("LED intensity");
        ledPanel.Children.Add(ledLabel);
        var intensity=new Slider { Minimum=0,Maximum=100,Value=options.LedEdgeIntensity };
        ledPanel.Children.Add(intensity);
        var motionLabel=Label("Chase speed");
        ledPanel.Children.Add(motionLabel);
        var motion=new Slider { Minimum=0,Maximum=100,Value=options.LedMotionSpeed };
        ledPanel.Children.Add(motion);
        var tintLabel=Label("Glass tint");
        lookPage.Children.Add(tintLabel);
        var tint=new Slider { Minimum=0,Maximum=46,Value=options.Tint };
        lookPage.Children.Add(tint);
        Action labels=delegate
        {
            speedLabel.Text="Transition speed   "+(int)speed.Value+" ms";
            tintLabel.Text="Glass tint   "+(int)tint.Value+"%";
            ledLabel.Text="LED intensity   "+(int)intensity.Value+"%";
            motionLabel.Text="Animation speed   "+(int)motion.Value+"%";
            int lead=(int)sync.Value;
            syncLabel.Text=lead==0?"Lyrics sync   0 ms":"Lyrics sync   "+Math.Abs(lead)+" ms "+(lead>0?"earlier":"later");
        };
        labels();
        speed.ValueChanged+=delegate { labels(); }; tint.ValueChanged+=delegate { labels(); };
        intensity.ValueChanged+=delegate { labels(); }; sync.ValueChanged+=delegate { labels(); };
        motion.ValueChanged+=delegate { labels(); };
        Action<bool> save=delegate(bool demo)
        {
            Color customColor;
            if(led.IsChecked==true && palette.SelectedIndex==DesktopLyrics.LedPalettes.Length-1
                && !DesktopLyrics.TryLedColor(custom.Text,out customColor))
            {
                select(2);
                validation.Text="Enter a six-digit color, such as #BC70FF.";
                custom.Focus();
                return;
            }
            bool behindIcons=behind.IsChecked==true;
            if(desktop!=null && options.BehindIcons!=behindIcons) { desktop.Dispose(); desktop=null; }
            options.Enabled=demo || enable.IsChecked==true;
            options.BehindIcons=behindIcons;
            options.SlowPreviousWordFade=wordFade.SelectedIndex==1;
            options.Style=modes.SelectedIndex; options.Speed=(int)speed.Value; options.Tint=(int)tint.Value;
            options.Position=position.SelectedIndex;
            options.SyncLeadMs=(int)sync.Value;
            options.HideMainLyrics=showMain.IsChecked!=true;
            options.LedEdgeEnabled=led.IsChecked==true;
            options.LedEdgeIntensity=(int)intensity.Value;
            options.LedStyle=ledStyle.SelectedIndex;
            options.LedPalette=palette.SelectedIndex;
            options.LedCustomColor=(custom.Text??"").Trim();
            options.LedMotionSpeed=(int)motion.Value;
            ApplyMainView();
            SetDesktop();
            SaveDesktopOptions();
            dialog.Close();
            if(demo && desktop!=null)
            {
                desktop.ResetTrail();
                desktopPreviewUntil=Now+12;
                window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate
                {
                    try
                    {
                        var shellType=Type.GetTypeFromProgID("Shell.Application");
                        if(shellType==null) { window.WindowState=WindowState.Minimized; return; }
                        var shell=Activator.CreateInstance(shellType);
                        try { shellType.InvokeMember("MinimizeAll",System.Reflection.BindingFlags.InvokeMethod,null,shell,null); }
                        finally { if(System.Runtime.InteropServices.Marshal.IsComObject(shell)) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell); }
                    }
                    catch(Exception) { window.WindowState=WindowState.Minimized; }
                }));
            }
        };
        apply.Click+=delegate { save(false); };
        preview.Click+=delegate { save(true); };
        dialog.ShowDialog();
    }
    private void Import()
    {
        if(key.Length==0) return;
        string id=key, path=Path.Combine(data,"Lyrics",key+".lrc");
        var body=new DockPanel { Margin=new Thickness(18) };
        var dialog=Dialog("Import lyrics",body,380);
        var label=Label("Paste lyrics, or open an LRC or TXT file.");
        DockPanel.SetDock(label,Dock.Top); body.Children.Add(label);
        var actions=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,9,0,0) };
        DockPanel.SetDock(actions,Dock.Bottom); body.Children.Add(actions);
        var open=new Button { Content="Open file…",Padding=new Thickness(12,4,12,4),Margin=new Thickness(0,0,8,0) };
        var save=new Button { Content="Save lyrics",Padding=new Thickness(12,4,12,4) };
        actions.Children.Add(open); actions.Children.Add(save);
        var editor=new TextBox { AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxLength=262144 };
        body.Children.Add(editor);
        try { if(File.Exists(path)) editor.Text=File.ReadAllText(path); } catch(Exception) { }
        open.Click+=delegate
        {
            var picker=new Microsoft.Win32.OpenFileDialog { Filter="Lyrics (*.lrc;*.txt)|*.lrc;*.txt" };
            try
            {
                if(picker.ShowDialog(dialog)==true)
                {
                    if(new FileInfo(picker.FileName).Length>262144) { label.Text="Choose a lyrics file under 256 KB."; return; }
                    editor.Text=File.ReadAllText(picker.FileName);
                }
            }
            catch(Exception ex) { label.Text=ex.Message; }
        };
        save.Click+=delegate
        {
            if(string.IsNullOrWhiteSpace(editor.Text)) { label.Text="Enter lyrics first."; return; }
            try
            {
                File.WriteAllText(path,editor.Text);
                if(key==id) SetLyrics(editor.Text,"Imported lyrics");
                dialog.Close();
            }
            catch(Exception ex) { label.Text=ex.Message; }
        };
        dialog.ShowDialog();
    }
}
