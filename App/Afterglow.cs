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
using System.Windows.Controls.Primitives;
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
    private readonly DiscordPresence discord=new DiscordPresence();
    private readonly MediaBridge media = new MediaBridge();
    private readonly Catalog catalog = new Catalog();
    private readonly DispatcherTimer frameTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval=TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer readTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(360) };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Afterglow");
    private readonly Dictionary<string,BitmapImage> covers = new Dictionary<string,BitmapImage>();
    private readonly Dictionary<string,string> lyricCache = new Dictionary<string,string>();
    private readonly List<TextBlock[]> lyricRows = new List<TextBlock[]>();
    private readonly PlaybackClock playbackClock = new PlaybackClock();
    private readonly PlaybackScrubber scrubber;
    private readonly Color dim = Color.FromRgb(203,176,194);
    private readonly Color white = Color.FromRgb(255,245,250);
    private Color accent = Color.FromRgb(224,145,200);
    private MediaFrame frame;
    private DesktopOptions options;
    private DesktopLyrics desktop;
    private List<LyricLine> lyrics = new List<LyricLine>();
    private readonly List<TextBlock> lineViews=new List<TextBlock>();
    private readonly Dictionary<int,TextBlock> gapNotes=new Dictionary<int,TextBlock>();
    private int gapIndex=-1;
    private string[] desktopLines = new string[0];
    private string[][] desktopWords = new string[0][];
    private bool reading, closed, busy, full, dockVisible=true, following=true, waitingArt;
    private int activeLine=-2, activeWord=-1, lastFaded=-1, failures;
    private string key="", artKey="", artStatus="Waiting", lookupStatus="Waiting", mediaError="", notice="";
    private double lastInput, noticeUntil, retryArtAt, retryLyricsAt, desktopPreviewUntil;
    private bool loadedArt, closing;
    private double? pendingSeek;
    private bool desktopRenderAttached;
    private static readonly string[] desktopSample={"Lyrics","on","your","desktop"};
    private TimeSpan lastDesktopRender=TimeSpan.MinValue;
    private WindowState oldWindowState;
    private T UI<T>(string name) where T:class { return (T)window.FindName(name); }
    private double Now { get { return clock.Elapsed.TotalSeconds; } }
    private double Position { get { return playbackClock.Position(frame,Now); } }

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
        options.MainLyricLeadMs=Math.Max(-2500,Math.Min(2500,options.MainLyricLeadMs));
        options.RandomTrailLeadMs=Math.Max(-2500,Math.Min(2500,options.RandomTrailLeadMs));
        options.LedEdgeIntensity=Math.Max(0,Math.Min(100,options.LedEdgeIntensity));
        options.LedStyle=Math.Max(0,Math.Min(DesktopLyrics.LedStyles.Length-1,options.LedStyle));
        options.LedPalette=Math.Max(0,Math.Min(DesktopLyrics.LedPalettes.Length-1,options.LedPalette));
        options.LedMotionSpeed=Math.Max(0,Math.Min(100,options.LedMotionSpeed));
        options.Tint=Math.Max(0,Math.Min(46,options.Tint));
        options.Style=Math.Max(0,Math.Min(4,options.Style));
        int colorLimit=Fisheye.ColorNames.Length-1;
        options.FisheyeHighlight=Math.Max(0,Math.Min(colorLimit,options.FisheyeHighlight));
        options.FisheyeCenter=Math.Max(0,Math.Min(colorLimit,options.FisheyeCenter));
        options.FisheyeNeighbors=Math.Max(0,Math.Min(colorLimit,options.FisheyeNeighbors));
        options.LyricsSize=Math.Max(60,Math.Min(160,options.LyricsSize));
        options.CoverSize=Math.Max(28,Math.Min(144,options.CoverSize));
        if(options.TrackOffsets==null) options.TrackOffsets=new Dictionary<string,int>();
        window.Title="Afterglow 2.1.21";
        UI<Button>("Diagnostics").Content="v2.1.21";
        UI<Button>("Diagnostics").Click+=delegate
        {
            MessageBox.Show(window,"Connection: "+(mediaError.Length>0?mediaError:"OK")+"\nArtwork: "+artStatus+
                "\nLyrics: "+lookupStatus+"\nDesktop: "+(desktop==null?"Off":desktop.Mode)+"\n\n"+ReleaseInfo.Copyright+"\nProprietary software. Independent of Spotify.","Afterglow 2.1.21");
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
        UI<Button>("Follow").Click+=delegate
        {
            following=true;
            UI<Button>("Follow").Visibility=Visibility.Collapsed;
            Center();
        };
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
        scrubber=new PlaybackScrubber(slider,()=>frame==null?0:frame.Duration,target=>Command("seek",target));
        window.PreviewMouseMove+=delegate { Wake(); };
        window.PreviewKeyDown+=async delegate(object sender,KeyEventArgs e)
        {
            Wake();
            if (e.IsRepeat || Keyboard.Modifiers!=ModifierKeys.None || slider.IsKeyboardFocusWithin ||
                e.OriginalSource is Hyperlink) return;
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
            SetDesktopFrameUpdates(false);
            if(desktop!=null) desktop.Dispose();
            discord.Dispose();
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
        Wake();
        if(!hide && following) window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(Center));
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
            bool sameTrack=next!=null && frame!=null && next.Title==frame.Title &&
                next.Artist==frame.Artist && next.Album==frame.Album;
            if(playbackClock.Update(frame,next,sameTrack,Now) && desktop!=null) desktop.ResetTrail();
            frame=next; failures=0; mediaError="";
            discord.Update(options.DiscordApplicationId,frame);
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
            if(++failures>=3) { media.Reset(); failures=0; discord.Update(options.DiscordApplicationId,null); }
            UI<TextBlock>("Connection").Text="Reconnecting to Spotify";
            foreach(string id in new[]{"PlayPause","Previous","Next"}) UI<Button>(id).IsEnabled=false;
            UI<Slider>("Progress").IsEnabled=false;
        }
        finally { reading=false; }
    }
    private void TrackChanged(MediaFrame item,string id)
    {
        scrubber.Cancel();
        pendingSeek=null;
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
        if(desktop!=null) desktop.ResetTrail();
        activeLine=-2; activeWord=-1; lastFaded=-1; following=true; lyricRows.Clear();
        UI<Button>("Follow").Visibility=Visibility.Collapsed;
        lineViews.Clear();
        gapNotes.Clear();
        gapIndex=-1;
        UI<StackPanel>("LyricStack").Children.Clear();
        UI<ScrollViewer>("LyricScroll").ScrollToTop();
        UI<TextBlock>("LyricStatus").Text=lyrics.Count==0?status:lyrics[0].At<0?"Untimed lyrics":
            lyrics.All(x=>x.Instrumental)?"Instrumental":lyrics.Any(x=>!x.Instrumental && !x.Exact)?"Estimated word timing":"Word-synced lyrics";
        if(lyrics.Count==0)
            UI<StackPanel>("LyricStack").Children.Add(string.IsNullOrEmpty(key)
                ? new TextBlock { Text=status,Foreground=new SolidColorBrush(dim),FontSize=23,TextWrapping=TextWrapping.Wrap }
                : CreateLyricNote());
        else BuildLyricRows();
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
        if(!options.HideMainLyrics && !scrubber.Dragging && Now-lastInput>3.6 && !UI<Border>("PlayerDock").IsKeyboardFocusWithin) SetDock(false);
        if(notice.Length>0 && Now>=noticeUntil) { notice=""; UI<TextBlock>("Notice").Text=""; }
        double position=Position;
        double progressPosition=pendingSeek??position;
        double duration=frame==null?0:frame.Duration;
        var slider=UI<Slider>("Progress");
        if(!scrubber.Dragging) slider.Value=duration>0?progressPosition/duration:0;
        ShowTime("Elapsed",duration>0?Time(scrubber.Dragging?slider.Value*duration:progressPosition):"--:--");
        ShowTime("Duration",duration>0?Time(duration):"--:--");
        if(desktop!=null)
        {
            desktop.UpdatePlayback(frame,progressPosition,busy);
            if(!desktopRenderAttached) RenderDesktop(position);
        }
        if(options.HideMainLyrics) return;
        if(lyrics.Count==0) return;
        double lyricPosition=position+MainLyricLead;
        bool timed=lyrics[0].At>=0;
        int line=timed && frame!=null?LastBefore(lyrics.Count,i=>lyrics[i].At,lyricPosition):-1;
        if(line!=activeLine) ShowLines(line,timed);
        int word=-1;
        if(line>=0 && lyricPosition<lyrics[line].End)
            word=LastBefore(lyrics[line].Words.Count,i=>lyrics[line].Words[i].At,lyricPosition);
        bool gap=timed && IsInstrumentalGap(lyricPosition,line,word);
        int insertAt=line<0?0:lyricPosition<lyrics[line].End?line:line+1;
        if(line>=0 && lyrics[line].Instrumental) insertAt=line;
        int nextGap=gap && gapNotes.ContainsKey(insertAt)?insertAt:-1;
        if(gapIndex!=nextGap)
        {
            gapIndex=nextGap;
            if(following) window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate { if(following) Center(); }));
        }
        if(word!=activeWord)
        {
            var row=lyricRows[line];
            if(lastFaded>=0) row[lastFaded].Effect=null;
            if(activeWord>=0) Glow(row[activeWord],false,accent);
            lastFaded=activeWord;
            activeWord=word;
            if(word>=0) Glow(row[word],true,accent);
        }
    }
    private static TextBlock CreateLyricNote()
    {
        return new TextBlock { Text=Lyrics.MusicNote,FontFamily=new FontFamily("Segoe UI Symbol"),
            FontSize=40,Foreground=Brushes.White,Margin=new Thickness(0,0,0,12) };
    }

    private bool IsInstrumentalGap(double position,int line,int word)
    {
        if(frame==null || !frame.Playing) return false;
        if(lyrics.Count==0 || lyrics[0].At<0) return true;
        if(line>=0 && lyrics[line].Instrumental) return true;
        if(word>=0) return false;
        // Avoid a note flash between almost adjacent vocal cues.
        if(line>=0 && position<lyrics[line].End && lyrics[line].Words.Count>0)
            return lyrics[line].Words[0].At-position>=.30;
        return line+1==lyrics.Count || lyrics[line+1].At-position>=.30;
    }
    private double MainLyricLead { get { return LyricLead+options.MainLyricLeadMs/1000.0; } }
    private double LyricLead { get { return options.SyncLeadMs/1000.0; } }
    private void ShowTime(string name,string value)
    {
        var label=UI<TextBlock>(name);
        if(label.Text!=value) label.Text=value;
    }
    private void SetDesktopFrameUpdates(bool enabled)
    {
        if(desktopRenderAttached==enabled) return;
        desktopRenderAttached=enabled;
        lastDesktopRender=TimeSpan.MinValue;
        if(enabled) CompositionTarget.Rendering+=RenderDesktopFrame;
        else CompositionTarget.Rendering-=RenderDesktopFrame;
    }
    private void RenderDesktopFrame(object sender,EventArgs e)
    {
        if(closing || desktop==null || !desktop.CanRenderLyrics) return;
        var frameTime=((RenderingEventArgs)e).RenderingTime;
        if(frameTime==lastDesktopRender) return;
        double lead=lastDesktopRender==TimeSpan.MinValue?0:
            Math.Max(0,Math.Min(.018,(frameTime-lastDesktopRender).TotalSeconds*.5));
        lastDesktopRender=frameTime;
        try { RenderDesktop(Position+lead); }
        catch(Exception ex) { mediaError=ex.Message; }
    }
    private void RenderDesktop(double position)
    {
        if(Now<desktopPreviewUntil)
        {
            desktop.ShowInstrumental(false);
            int slot=(int)((12-(desktopPreviewUntil-Now))/.70)%desktopSample.Length;
            if(options.Style==4)
            {
                desktop.Lens.Display("One line fades behind",desktopSample,slot,"The next line comes into view",options.Speed);
                return;
            }
            desktop.ShowText(options.Style==2?"Lyrics on your desktop":desktopSample[Math.Max(0,slot)],-2,options.Style==2?0:slot);
            return;
        }
        string text=null;
        int line=-1,word=-1;
        double desktopPosition=position+LyricLead;
        if(options.Style==3)
        {
            int adjustment;
            options.TrackOffsets.TryGetValue(key,out adjustment);
            desktopPosition+=(options.RandomTrailLeadMs+(double)adjustment)/1000.0;
        }
        if(frame!=null && frame.Playing && lyrics.Count>0 && lyrics[0].At>=0)
        {
            line=LastBefore(lyrics.Count,i=>lyrics[i].At,desktopPosition);
            if(line>=0 && !lyrics[line].Instrumental && desktopPosition<lyrics[line].End)
            {
                word=LastBefore(lyrics[line].Words.Count,i=>lyrics[line].Words[i].At,desktopPosition);
                if(options.Style==2) text=desktopLines[line];
                else if(word>=0) text=desktopWords[line][word];
            }
        }
        bool note=IsInstrumentalGap(desktopPosition,line,word) && string.IsNullOrWhiteSpace(text);
        if(options.Style==4)
        {
            if(frame==null || !frame.Playing) { desktop.Lens.Hide(); return; }
            bool vocal=line>=0 && !lyrics[line].Instrumental && desktopLines[line].Length>0 && desktopPosition<lyrics[line].End;
            int before=vocal || (line>=0 && lyrics[line].Instrumental)?line-1:line;
            string above=NearbyLyric(before,-1);
            string below=NearbyLyric(line+1,1);
            desktop.Lens.Display(above,vocal?desktopWords[line]:null,word,below,options.Speed);
            return;
        }
        desktop.ShowInstrumental(note);
        if(string.IsNullOrWhiteSpace(text)) text=null;
        desktop.ShowText(text,text==null?-1:line,text==null || options.Style==2?-1:word);
    }
    private string NearbyLyric(int index,int step)
    {
        if(lyrics.Count==0 || lyrics[0].At<0) return "";
        for(int i=index;i>=0 && i<lyrics.Count;i+=step)
            if(!lyrics[i].Instrumental && desktopLines[i].Length>0) return desktopLines[i];
        return "";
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
    private void BuildLyricRows()
    {
        var stack=UI<StackPanel>("LyricStack");
        var wordStyle=new Style(typeof(Hyperlink));
        wordStyle.Setters.Add(new Setter(Hyperlink.TextDecorationsProperty,null));
        wordStyle.Setters.Add(new Setter(FrameworkContentElement.CursorProperty,Cursors.Hand));
        var focus=new Trigger { Property=ContentElement.IsKeyboardFocusedProperty,Value=true };
        focus.Setters.Add(new Setter(Hyperlink.TextDecorationsProperty,TextDecorations.Underline));
        wordStyle.Triggers.Add(focus);
        double previousEnd=0;
        for(int index=0;index<lyrics.Count;index++)
        {
            var lyric=lyrics[index];
            if((index==0 || !lyrics[index-1].Instrumental) && lyric.Words.Count>0 && lyric.Words[0].At-previousEnd>=.30)
            {
                var gap=CreateLyricNote();
                gapNotes.Add(index,gap);
                stack.Children.Add(gap);
            }
            var line=new TextBlock { FontSize=38,FontWeight=FontWeights.Bold,TextWrapping=TextWrapping.Wrap,
                Margin=new Thickness(0,0,0,12),Foreground=new SolidColorBrush(dim) };
            var parts=new TextBlock[lyric.Words.Count];
            if(lyric.At<0 || lyric.Instrumental) line.Text=lyric.Text;
            for(int i=0;i<parts.Length;i++)
            {
                var word=lyric.Words[i];
                var part=new TextBlock { Text=word.Text.Trim(),FontSize=line.FontSize,FontWeight=line.FontWeight,
                    Foreground=new SolidColorBrush(dim) };
                var link=new Hyperlink(new InlineUIContainer(part) { BaselineAlignment=BaselineAlignment.Baseline })
                    { Style=wordStyle };
                AutomationProperties.SetName(link,part.Text);
                double? pressedAt=null;
                link.PreviewMouseLeftButtonDown+=delegate { pressedAt=Position; };
                link.Click+=async delegate
                {
                    double heardAt=pressedAt??Position;
                    pressedAt=null;
                    if((Keyboard.Modifiers & ModifierKeys.Shift)!=0)
                    {
                        if(frame==null || !frame.Playing) { Notice("Play the song before aligning a word."); return; }
                        double error=word.At-heardAt-LyricLead-options.RandomTrailLeadMs/1000.0;
                        options.TrackOffsets[key]=(int)Math.Round(error*1000);
                        SaveDesktopOptions();
                        if(desktop!=null && options.Style==3) desktop.ResetTrail();
                        Notice("Random Trail aligned for this song.");
                        return;
                    }
                    await Command("seek",word.At-MainLyricLead+.001);
                };
                line.Inlines.Add(link);
                if(word.Text.Length>0 && char.IsWhiteSpace(word.Text[word.Text.Length-1])) line.Inlines.Add(new Run(" "));
                parts[i]=part;
            }
            stack.Children.Add(line);
            lineViews.Add(line);
            lyricRows.Add(parts);
            previousEnd=lyric.End;
        }
        var last=lyrics[lyrics.Count-1];
        if(last.At>=0 && !last.Instrumental && frame!=null && frame.Duration-last.End>=.30)
        {
            var outro=CreateLyricNote();
            gapNotes.Add(lyrics.Count,outro);
            stack.Children.Add(outro);
        }
    }
    private void ShowLines(int index,bool timed)
    {
        if(activeLine>=0)
        {
            var parts=lyricRows[activeLine];
            foreach(var part in parts)
            {
                var brush=(SolidColorBrush)part.Foreground;
                brush.BeginAnimation(SolidColorBrush.ColorProperty,null);
                brush.Color=dim;
                part.Effect=null;
            }
        }
        activeLine=index; activeWord=-1; lastFaded=-1;
        for(int i=0;i<lineViews.Count;i++) lineViews[i].Opacity=timed && i<index?.77:1;
        if(following) window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(
            delegate { if(activeLine==index && following) Center(); }));
    }
    private void Center()
    {
        if(options.HideMainLyrics || (gapIndex<0 && activeLine<0)) return;
        following=true; UI<Button>("Follow").Visibility=Visibility.Collapsed;
        var scroll=UI<ScrollViewer>("LyricScroll");
        var line=gapIndex>=0?gapNotes[gapIndex]:lineViews[activeLine];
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
        if(!on && SystemParameters.ClientAreaAnimation)
            brush.BeginAnimation(SolidColorBrush.ColorProperty,new ColorAnimation(before,after,TimeSpan.FromMilliseconds(175))
                { FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut } });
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
            glow.BeginAnimation(DropShadowEffect.OpacityProperty,new DoubleAnimation(previous,target,TimeSpan.FromMilliseconds(on?105:180))
                { FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase { EasingMode=EasingMode.EaseOut } });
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
        if(name=="seek")
        {
            target=Math.Max(0,Math.Min(commandFrame.Duration,target));
            pendingSeek=target;
        }
        double sentAt=Now;
        busy=true; UpdateControls();
        try
        {
            bool accepted=await media.Command(commandFrame,name,target);
            pendingSeek=null;
            if(closed) return;
            if(!accepted) Notice("Spotify declined the command.");
            else if(name=="seek" && key==id && frame!=null)
            {
                playbackClock.Seek(commandFrame,target,sentAt,Now);
                following=true;
                UI<Button>("Follow").Visibility=Visibility.Collapsed;
                if(desktop!=null) desktop.ResetTrail();
                Render();
                Center();
            }
        }
        catch(Exception ex) { Notice(ex.GetBaseException().Message); }
        finally { pendingSeek=null; busy=false; if(!closed) UpdateControls(); }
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
        SetDesktopFrameUpdates(false);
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
            SetDesktopFrameUpdates(options.Style==3 || options.Style==4);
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
    private static SolidColorBrush SettingsBrush(string hex)
    {
        Color color;
        DesktopLyrics.TryLedColor(hex,out color);
        return new SolidColorBrush(color);
    }
    private Button SettingsButton(string label)
    {
        return new Button { Style=window.TryFindResource(typeof(Button)) as Style,Content=label,
            Padding=new Thickness(13,8,13,8),Margin=new Thickness(0),MinHeight=36,
            Foreground=new SolidColorBrush(white),BorderBrush=SettingsBrush("#544563"),Background=SettingsBrush("#292337") };
    }
    private CheckBox SettingsCheck(string text,bool selected)
    {
        return new CheckBox { Content=text,IsChecked=selected,Style=(Style)window.FindResource("SettingsSwitch") };
    }
    private ListBox SettingsChoices(string label,string[] labels,int selected,Func<int,Color> swatch=null,bool navigation=false)
    {
        var list=new ListBox { Background=Brushes.Transparent,BorderThickness=new Thickness(0),
            SelectionMode=SelectionMode.Single,Margin=new Thickness(0,5,0,0),
            Template=new ControlTemplate(typeof(ListBox)) { VisualTree=new FrameworkElementFactory(typeof(ItemsPresenter)) } };
        AutomationProperties.SetName(list,label);
        var itemsPanel=new FrameworkElementFactory(navigation?typeof(UniformGrid):typeof(WrapPanel));
        if(navigation) itemsPanel.SetValue(UniformGrid.RowsProperty,1);
        list.ItemsPanel=new ItemsPanelTemplate(itemsPanel);
        var tile=new FrameworkElementFactory(typeof(Border),"Tile");
        tile.SetValue(Border.CornerRadiusProperty,new CornerRadius(11));
        tile.SetValue(Border.BackgroundProperty,SettingsBrush("#252031"));
        tile.SetValue(Border.BorderBrushProperty,SettingsBrush("#4C3F5D"));
        tile.SetValue(Border.BorderThicknessProperty,new Thickness(1));
        tile.SetValue(Border.PaddingProperty,new Thickness(11,8,11,8));
        var content=new FrameworkElementFactory(typeof(ContentPresenter));
        if(navigation) content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
        tile.AppendChild(content);
        var template=new ControlTemplate(typeof(ListBoxItem)) { VisualTree=tile };
        var hovered=new Trigger { Property=UIElement.IsMouseOverProperty,Value=true };
        hovered.Setters.Add(new Setter(Border.BackgroundProperty,SettingsBrush("#362A49"),"Tile"));
        template.Triggers.Add(hovered);
        var active=new Trigger { Property=ListBoxItem.IsSelectedProperty,Value=true };
        active.Setters.Add(new Setter(Border.BackgroundProperty,SettingsBrush("#4B3566"),"Tile"));
        active.Setters.Add(new Setter(Border.BorderBrushProperty,SettingsBrush("#C49BEF"),"Tile"));
        template.Triggers.Add(active);
        var focused=new Trigger { Property=UIElement.IsKeyboardFocusWithinProperty,Value=true };
        focused.Setters.Add(new Setter(Border.BorderBrushProperty,SettingsBrush("#F3DCFF"),"Tile"));
        template.Triggers.Add(focused);
        var disabled=new Trigger { Property=UIElement.IsEnabledProperty,Value=false };
        disabled.Setters.Add(new Setter(UIElement.OpacityProperty,.48,"Tile"));
        template.Triggers.Add(disabled);
        for(int i=0;i<labels.Length;i++)
        {
            var row=new StackPanel { Orientation=Orientation.Horizontal };
            if(swatch!=null)
                row.Children.Add(new Border { Width=13,Height=13,CornerRadius=new CornerRadius(7),
                    Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center,
                    Background=new SolidColorBrush(swatch(i)),BorderThickness=new Thickness(1),BorderBrush=SettingsBrush("#A28FAE") });
            row.Children.Add(new TextBlock { Text=labels[i],Foreground=new SolidColorBrush(white),
                FontSize=13,FontWeight=FontWeights.SemiBold });
            var item=new ListBoxItem { Content=row,Template=template,Margin=new Thickness(0,0,6,6),Cursor=Cursors.Hand };
            AutomationProperties.SetName(item,labels[i]);
            list.Items.Add(item);
        }
        list.SelectedIndex=selected;
        return list;
    }
    private StackPanel SettingsCard(Panel page,string title)
    {
        var card=new StackPanel();
        card.Children.Add(new TextBlock { Text=title,FontSize=16,FontWeight=FontWeights.SemiBold,
            Foreground=new SolidColorBrush(white),Margin=new Thickness(0,0,0,5) });
        page.Children.Add(new Border { Background=SettingsBrush("#211B2D"),BorderBrush=SettingsBrush("#453850"),
            BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14),Padding=new Thickness(15,12,15,12),
            Margin=new Thickness(0,0,0,11),Child=card });
        return card;
    }
    private TextBlock SettingsHint(string text)
    {
        return new TextBlock { Foreground=SettingsBrush("#C9B7D7"),FontSize=12,Text=text,
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5) };
    }
    private TextBlock SettingsLabel(Panel panel,string text)
    {
        var label=Label(text);
        label.Foreground=new SolidColorBrush(white);
        label.FontWeight=FontWeights.SemiBold;
        panel.Children.Add(label);
        return label;
    }
    private Slider SettingsSlider(Panel panel,string name,double min,double max,double value,double step)
    {
        var slider=new Slider { Style=(Style)window.FindResource("PlaybackSlider"),Minimum=min,Maximum=max,
            Value=value,SmallChange=step,LargeChange=step*5,TickFrequency=step,IsSnapToTickEnabled=true,
            IsMoveToPointEnabled=true,Height=23 };
        AutomationProperties.SetName(slider,name);
        panel.Children.Add(slider);
        return slider;
    }
    private void Settings()
    {
        var root=new DockPanel { Margin=new Thickness(21,17,21,15) };
        var dialog=Dialog("Afterglow settings",root,Math.Min(700,SystemParameters.WorkArea.Height-36));
        dialog.Width=Math.Min(680,SystemParameters.WorkArea.Width-26);
        dialog.MinWidth=480;
        dialog.MinHeight=355;
        dialog.ResizeMode=ResizeMode.CanResizeWithGrip;
        dialog.Background=new LinearGradientBrush(Color.FromRgb(30,23,43),Color.FromRgb(17,15,24),52);
        dialog.Resources.Add(typeof(TextBlock),window.FindResource(typeof(TextBlock)));
        dialog.ShowInTaskbar=false;

        var heading=new StackPanel { Margin=new Thickness(0,0,0,13) };
        DockPanel.SetDock(heading,Dock.Top);
        root.Children.Add(heading);
        heading.Children.Add(new TextBlock { Text="Settings",FontSize=27,FontWeight=FontWeights.SemiBold,
            Margin=new Thickness(0,0,0,8) });
        var tabs=SettingsChoices("Settings pages",new[]{"Desktop","Lyrics & sync","LED & glass","Discord"},0,null,true);
        heading.Children.Add(tabs);

        var footer=new DockPanel { Margin=new Thickness(0,12,0,0),LastChildFill=false };
        DockPanel.SetDock(footer,Dock.Bottom);
        root.Children.Add(footer);
        var actions=new StackPanel { Orientation=Orientation.Horizontal };
        DockPanel.SetDock(actions,Dock.Right);
        footer.Children.Add(actions);
        var updates=SettingsButton("Updates");
        updates.Click+=delegate {
            try {
                if(string.IsNullOrEmpty(ReleaseInfo.UpdateUrl)) MessageBox.Show(dialog,"An official release page has not been configured yet.","Afterglow updates");
                else Process.Start(new ProcessStartInfo(ReleaseInfo.UpdateUrl) { UseShellExecute=true });
            } catch(Exception ex) { MessageBox.Show(dialog,ex.Message,"Afterglow updates"); }
        };
        actions.Children.Add(updates);
        var preview=SettingsButton("Save & preview desktop");
        preview.Margin=new Thickness(0,0,8,0);
        actions.Children.Add(preview);
        var apply=SettingsButton("Apply");
        apply.IsDefault=true;
        apply.Background=SettingsBrush("#583F78");
        apply.BorderBrush=SettingsBrush("#9F77C6");
        actions.Children.Add(apply);

        var scroll=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,PanningMode=PanningMode.VerticalOnly };
        root.Children.Add(scroll);
        var pages=new[]{new StackPanel(),new StackPanel(),new StackPanel(),new StackPanel()};
        foreach(var page in pages) page.Margin=new Thickness(0,0,8,0);
        tabs.SelectionChanged+=delegate
        {
            if(tabs.SelectedIndex<0) return;
            scroll.Content=pages[tabs.SelectedIndex];
            scroll.ScrollToTop();
        };
        scroll.Content=pages[0];

        var desktopCard=SettingsCard(pages[0],"Desktop lyrics");
        var enable=SettingsCheck("Show lyrics on the desktop",options.Enabled);
        var behind=SettingsCheck("Place lyrics behind desktop icons",options.BehindIcons);
        desktopCard.Children.Add(enable);
        desktopCard.Children.Add(behind);
        var sizeCard=SettingsCard(pages[0],"Desktop sizing");
        var lyricSizeLabel=SettingsLabel(sizeCard,"Lyrics size");
        var lyricSize=SettingsSlider(sizeCard,"Lyrics size",60,160,options.LyricsSize,5);
        var coverSizeLabel=SettingsLabel(sizeCard,"Album cover size");
        var coverSize=SettingsSlider(sizeCard,"Album cover size",28,144,options.CoverSize,2);
        var animationCard=SettingsCard(pages[0],"Animation");
        var modes=SettingsChoices("Desktop animation",new[]{"Fast word pop","Word crossfade","Full line crossfade","Random trail","Fisheye"},options.Style);
        animationCard.Children.Add(modes);
        SettingsLabel(animationCard,"Lyric position");
        var position=SettingsChoices("Lyric position",new[]{"Center","Lower center"},options.Position==1?1:0);
        animationCard.Children.Add(position);
        var speedLabel=SettingsLabel(animationCard,"Transition speed");
        var speed=SettingsSlider(animationCard,"Transition speed",60,480,options.Speed,10);
        SettingsLabel(animationCard,"Previous word fade");
        var wordFade=SettingsChoices("Previous word fade",new[]{"Fast","Slow"},options.FastTrailFade?0:1);
        animationCard.Children.Add(wordFade);
        animationCard.Children.Add(SettingsHint("Previous word fade applies to Random trail."));
        Action animationOptions=delegate
        {
            wordFade.IsEnabled=modes.SelectedIndex==3;
            position.IsEnabled=modes.SelectedIndex!=3;
        };
        modes.SelectionChanged+=delegate { animationOptions(); };
        animationOptions();

        var lyricsCard=SettingsCard(pages[1],"Main player");
        var showMain=SettingsCheck("Show lyrics in the main player",!options.HideMainLyrics);
        lyricsCard.Children.Add(showMain);
        var mainSyncLabel=SettingsLabel(lyricsCard,"Extra offset");
        var mainSync=SettingsSlider(lyricsCard,"Main player extra offset",-2500,2500,options.MainLyricLeadMs,10);
        lyricsCard.Children.Add(SettingsHint("Move right if words in the main player are late. This adds to the shared offset."));
        var resetMainSync=SettingsButton("Reset main player offset");
        resetMainSync.HorizontalAlignment=HorizontalAlignment.Left;
        resetMainSync.Click+=delegate { mainSync.Value=0; };
        lyricsCard.Children.Add(resetMainSync);
        var timingCard=SettingsCard(pages[1],"Lyrics timing");
        var syncLabel=SettingsLabel(timingCard,"Sync offset");
        var sync=SettingsSlider(timingCard,"Lyrics sync offset", -1500,1500,options.SyncLeadMs,10);
        timingCard.Children.Add(SettingsHint("Move right if lyrics are late. The offset applies to the main player and desktop."));
        var resetSync=SettingsButton("Reset offset");
        resetSync.HorizontalAlignment=HorizontalAlignment.Left;
        resetSync.Margin=new Thickness(0,5,0,0);
        resetSync.Click+=delegate { sync.Value=new DesktopOptions().SyncLeadMs; };
        timingCard.Children.Add(resetSync);
        var trailTimingCard=SettingsCard(pages[1],"Random Trail timing");
        var trailSyncLabel=SettingsLabel(trailTimingCard,"Extra offset");
        var trailSync=SettingsSlider(trailTimingCard,"Random Trail extra offset",-2500,2500,options.RandomTrailLeadMs,10);
        trailTimingCard.Children.Add(SettingsHint("Move right if Random Trail words still look late. This adds to the shared offset in Random Trail only."));
        var resetTrailSync=SettingsButton("Reset Random Trail offset");
        resetTrailSync.HorizontalAlignment=HorizontalAlignment.Left;
        resetTrailSync.Click+=delegate { trailSync.Value=0; };
        trailTimingCard.Children.Add(resetTrailSync);
        trailTimingCard.Children.Add(SettingsHint("To align this song, hold Shift and click a word in the main lyrics as you hear it."));
        string calibrationTrack=key;
        var resetSong=SettingsButton("Clear this song's timing adjustment");
        resetSong.HorizontalAlignment=HorizontalAlignment.Left;
        resetSong.IsEnabled=options.TrackOffsets.ContainsKey(calibrationTrack);
        bool clearCalibration=false;
        resetSong.Click+=delegate { clearCalibration=true; resetSong.IsEnabled=false; };
        trailTimingCard.Children.Add(resetSong);

        var lightCard=SettingsCard(pages[2],"Desktop LED border");
        var led=SettingsCheck("Show LED border",options.LedEdgeEnabled);
        lightCard.Children.Add(led);
        var sample=new Grid { Height=115,Margin=new Thickness(0,7,0,10),ClipToBounds=true };
        sample.Children.Add(new Border { Background=SettingsBrush("#120F1B"),CornerRadius=new CornerRadius(14) });
        var sampleEdge=new Grid { Margin=new Thickness(13),IsHitTestVisible=false };
        var sampleStrokes=DesktopLyrics.CreateLedStrokes(sampleEdge);
        sample.Children.Add(sampleEdge);
        sample.Children.Add(new TextBlock { Text="LED preview",Foreground=SettingsBrush("#C9B7D7"),
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center });
        lightCard.Children.Add(sample);
        var lightControls=new StackPanel();
        lightCard.Children.Add(lightControls);
        SettingsLabel(lightControls,"Trail style");
        var ledStyle=SettingsChoices("LED trail style",DesktopLyrics.LedStyles,options.LedStyle);
        lightControls.Children.Add(ledStyle);
        SettingsLabel(lightControls,"Color palette");
        var palette=SettingsChoices("LED color palette",DesktopLyrics.LedPalettes,options.LedPalette,
            i=>DesktopLyrics.LedColor(i,accent,options.LedCustomColor));
        lightControls.Children.Add(palette);

        var customPanel=new StackPanel { Margin=new Thickness(0,1,0,3) };
        lightControls.Children.Add(customPanel);
        SettingsLabel(customPanel,"Custom color");
        var customRow=new StackPanel { Orientation=Orientation.Horizontal };
        customPanel.Children.Add(customRow);
        var custom=new TextBox { Text=options.LedCustomColor,MaxLength=16,Width=114,FontSize=14,Padding=new Thickness(9,6,9,6),
            Background=SettingsBrush("#171222"),Foreground=new SolidColorBrush(white),CaretBrush=new SolidColorBrush(white),
            BorderBrush=SettingsBrush("#9272AE"),VerticalContentAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(custom,"Custom hex color");
        customRow.Children.Add(custom);
        var swatch=new Border { Width=30,Height=30,Margin=new Thickness(9,0,9,0),CornerRadius=new CornerRadius(7),
            VerticalAlignment=VerticalAlignment.Center,BorderThickness=new Thickness(1),BorderBrush=SettingsBrush("#A28FAE") };
        customRow.Children.Add(swatch);
        var customTile=(ListBoxItem)palette.Items[DesktopLyrics.LedPalettes.Length-1];
        var customTileSwatch=(Border)((StackPanel)customTile.Content).Children[0];
        var pickerButton=SettingsButton("Pick color…");
        customRow.Children.Add(pickerButton);
        var validation=SettingsHint("");
        customPanel.Children.Add(validation);
        pickerButton.Click+=delegate
        {
            Color current;
            if(!DesktopLyrics.TryLedColor(custom.Text,out current)) current=accent;
            using(var picker=new System.Windows.Forms.ColorDialog { FullOpen=true,AnyColor=true,
                Color=System.Drawing.Color.FromArgb(current.R,current.G,current.B) })
            {
                var owner=new SettingsPickerOwner(new System.Windows.Interop.WindowInteropHelper(dialog).Handle);
                if(picker.ShowDialog(owner)==System.Windows.Forms.DialogResult.OK)
                    custom.Text=FormatLedColor(Color.FromRgb(picker.Color.R,picker.Color.G,picker.Color.B));
            }
        };

        var intensityLabel=SettingsLabel(lightControls,"Brightness");
        var intensity=SettingsSlider(lightControls,"LED brightness",0,100,options.LedEdgeIntensity,1);
        var motionLabel=SettingsLabel(lightControls,"Chase speed");
        var motion=SettingsSlider(lightControls,"LED animation speed",0,100,options.LedMotionSpeed,1);
        var tintCard=SettingsCard(pages[2],"Album glass");
        var tintLabel=SettingsLabel(tintCard,"Tint");
        var tint=SettingsSlider(tintCard,"Glass tint",0,46,options.Tint,1);
        Action refreshPreview=delegate
        {
            bool customSelected=palette.SelectedIndex==DesktopLyrics.LedPalettes.Length-1;
            customPanel.Visibility=customSelected?Visibility.Visible:Visibility.Collapsed;
            lightControls.IsEnabled=led.IsChecked==true;
            Color color;
            bool valid=DesktopLyrics.TryLedColor(custom.Text,out color);
            validation.Text=valid?"Hex color":string.IsNullOrWhiteSpace(custom.Text)?"Enter a hex color, such as #BC70FF.":"Enter three or six hex digits.";
            validation.Foreground=SettingsBrush(valid?"#C9B7D7":"#FFA3BA");
            swatch.Background=valid?new SolidColorBrush(color):Brushes.Transparent;
            customTileSwatch.Background=swatch.Background;
            DesktopLyrics.PaintLedEdge(sampleEdge,sampleStrokes,sampleEdge.ActualWidth,sampleEdge.ActualHeight,
                accent,led.IsChecked==true && (!customSelected || valid),
                ledStyle.SelectedIndex,palette.SelectedIndex,custom.Text,intensity.Value,motion.Value);
        };
        Action refreshLabels=delegate
        {
            speedLabel.Text="Transition  ·  "+(int)speed.Value+" ms";
            tintLabel.Text="Tint  ·  "+(int)tint.Value+"%";
            intensityLabel.Text="Brightness  ·  "+(int)intensity.Value+"%";
            motionLabel.Text="Chase speed  ·  "+(int)motion.Value+"%";
            syncLabel.Text=OffsetText("Offset",(int)sync.Value);
            mainSyncLabel.Text=OffsetText("Extra offset",(int)mainSync.Value);
            trailSyncLabel.Text=OffsetText("Extra offset",(int)trailSync.Value);
            lyricSizeLabel.Text="Lyrics size  ·  "+(int)lyricSize.Value+"%";
            coverSizeLabel.Text="Album cover size  ·  "+(int)coverSize.Value+" px";
        };
        refreshLabels();
        refreshPreview();
        speed.ValueChanged+=delegate { refreshLabels(); };
        lyricSize.ValueChanged+=delegate { refreshLabels(); };
        coverSize.ValueChanged+=delegate { refreshLabels(); };
        tint.ValueChanged+=delegate { refreshLabels(); };
        sync.ValueChanged+=delegate { refreshLabels(); };
        mainSync.ValueChanged+=delegate { refreshLabels(); };
        trailSync.ValueChanged+=delegate { refreshLabels(); };
        intensity.ValueChanged+=delegate { refreshLabels(); refreshPreview(); };
        motion.ValueChanged+=delegate { refreshLabels(); refreshPreview(); };
        led.Checked+=delegate { refreshPreview(); };
        led.Unchecked+=delegate { refreshPreview(); };
        palette.SelectionChanged+=delegate { refreshPreview(); };
        ledStyle.SelectionChanged+=delegate { refreshPreview(); };
        custom.TextChanged+=delegate { refreshPreview(); };
        sampleEdge.SizeChanged+=delegate { refreshPreview(); };

        var fisheyeCard=SettingsCard(pages[2],"Fisheye colors");
        var fisheyePreview=new Fisheye { Height=150,Margin=new Thickness(0,0,0,8) };
        fisheyePreview.Display("Previous line",new[]{"Current","lyric","line"},1,"Next line",160);
        fisheyeCard.Children.Add(fisheyePreview);
        Func<int,Color> fisheyeSwatch=i=>Fisheye.TextColor(i,accent);
        SettingsLabel(fisheyeCard,"Highlighted word");
        var fisheyeHighlight=SettingsChoices("Fisheye highlighted word",Fisheye.ColorNames,options.FisheyeHighlight,fisheyeSwatch);
        fisheyeCard.Children.Add(fisheyeHighlight);
        SettingsLabel(fisheyeCard,"Other words in the center line");
        var fisheyeCenter=SettingsChoices("Fisheye center line",Fisheye.ColorNames,options.FisheyeCenter,fisheyeSwatch);
        fisheyeCard.Children.Add(fisheyeCenter);
        SettingsLabel(fisheyeCard,"Previous and next lines");
        var fisheyeNeighbors=SettingsChoices("Fisheye surrounding lines",Fisheye.ColorNames,options.FisheyeNeighbors,fisheyeSwatch);
        fisheyeCard.Children.Add(fisheyeNeighbors);
        Action updateFisheye=delegate
        {
            fisheyePreview.ApplyColors(fisheyeSwatch(fisheyeHighlight.SelectedIndex),
                fisheyeSwatch(fisheyeCenter.SelectedIndex),fisheyeSwatch(fisheyeNeighbors.SelectedIndex));
        };
        fisheyeHighlight.SelectionChanged+=delegate { updateFisheye(); };
        fisheyeCenter.SelectionChanged+=delegate { updateFisheye(); };
        fisheyeNeighbors.SelectionChanged+=delegate { updateFisheye(); };
        updateFisheye();

        var discordCard=SettingsCard(pages[3],"Discord Rich Presence");
        discordCard.Children.Add(SettingsHint("Share the current song in your Discord activity when Spotify is playing."));
        SettingsLabel(discordCard,"Discord Application ID");
        var discordId=new TextBox { Text=options.DiscordApplicationId??"",MaxLength=32,Padding=new Thickness(9,6,9,6),
            Background=SettingsBrush("#171222"),Foreground=new SolidColorBrush(white),BorderBrush=SettingsBrush("#9272AE") };
        AutomationProperties.SetName(discordId,"Discord Application ID");
        discordCard.Children.Add(discordId);
        var discordHint=SettingsHint("Leave this blank to turn off sharing. Setup instructions are in the README.");
        discordCard.Children.Add(discordHint);
        Action<bool> save=delegate(bool demo)
        {
            string applicationId=discordId.Text.Trim();
            if(applicationId.Length>0 && !DiscordPresence.ValidId(applicationId))
            {
                tabs.SelectedIndex=3;
                discordHint.Text="Enter the numeric Application ID from Discord’s Developer Portal.";
                discordId.Focus();
                return;
            }
            Color customColor;
            bool validColor=DesktopLyrics.TryLedColor(custom.Text,out customColor);
            if(led.IsChecked==true && palette.SelectedIndex==DesktopLyrics.LedPalettes.Length-1 && !validColor)
            {
                tabs.SelectedIndex=2;
                custom.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate
                {
                    custom.BringIntoView();
                    custom.Focus();
                    custom.SelectAll();
                }));
                return;
            }
            bool behindIcons=behind.IsChecked==true;
            if(desktop!=null && options.BehindIcons!=behindIcons) { desktop.Dispose(); desktop=null; }
            options.Enabled=demo || enable.IsChecked==true;
            options.BehindIcons=behindIcons;
            options.FastTrailFade=wordFade.SelectedIndex==0;
            options.Style=modes.SelectedIndex; options.Speed=(int)speed.Value; options.Tint=(int)tint.Value;
            options.Position=position.SelectedIndex;
            options.FisheyeHighlight=fisheyeHighlight.SelectedIndex;
            options.FisheyeCenter=fisheyeCenter.SelectedIndex;
            options.FisheyeNeighbors=fisheyeNeighbors.SelectedIndex;
            options.LyricsSize=(int)lyricSize.Value;
            options.CoverSize=(int)coverSize.Value;
            options.DiscordApplicationId=applicationId;
            discord.Update(applicationId,frame);
            options.SyncLeadMs=(int)sync.Value;
            options.MainLyricLeadMs=(int)mainSync.Value;
            options.RandomTrailLeadMs=(int)trailSync.Value;
            if(clearCalibration) options.TrackOffsets.Remove(calibrationTrack);
            options.HideMainLyrics=showMain.IsChecked!=true;
            options.LedEdgeEnabled=led.IsChecked==true;
            options.LedEdgeIntensity=(int)intensity.Value;
            options.LedStyle=ledStyle.SelectedIndex;
            options.LedPalette=palette.SelectedIndex;
            if(validColor) options.LedCustomColor=FormatLedColor(customColor);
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
    private static string OffsetText(string label,int offset)
    {
        return label+"  ·  "+Math.Abs(offset)+" ms"+(offset==0?"":offset>0?" earlier":" later");
    }
    private static string FormatLedColor(Color color)
    {
        return string.Format(CultureInfo.InvariantCulture,"#{0:X2}{1:X2}{2:X2}",color.R,color.G,color.B);
    }
    private sealed class SettingsPickerOwner : System.Windows.Forms.IWin32Window
    {
        public IntPtr Handle { get; private set; }
        internal SettingsPickerOwner(IntPtr handle) { Handle=handle; }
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
                if(options.TrackOffsets.Remove(id)) SaveDesktopOptions();
                if(key==id) SetLyrics(editor.Text,"Imported lyrics");
                dialog.Close();
            }
            catch(Exception ex) { label.Text=ex.Message; }
        };
        dialog.ShowDialog();
    }
}

internal sealed class PlaybackScrubber
{
    private readonly Slider slider;
    private readonly Func<double> duration;
    private readonly Func<double,Task> seek;
    internal bool Dragging { get; private set; }

    internal PlaybackScrubber(Slider slider,Func<double> duration,Func<double,Task> seek)
    {
        this.slider=slider;
        this.duration=duration;
        this.seek=seek;
        slider.PreviewMouseLeftButtonDown+=Begin;
        slider.PreviewMouseMove+=Move;
        slider.PreviewMouseLeftButtonUp+=Finish;
        slider.LostMouseCapture+=delegate { Dragging=false; };
        slider.PreviewKeyDown+=KeyboardSeek;
        slider.IsEnabledChanged+=delegate { if(!slider.IsEnabled) Cancel(); };
    }

    internal void Cancel()
    {
        Dragging=false;
        if(slider.IsMouseCaptured) slider.ReleaseMouseCapture();
    }

    private void Begin(object sender,MouseButtonEventArgs e)
    {
        if(!slider.IsEnabled || duration()<=0) return;
        slider.Focus();
        Dragging=slider.CaptureMouse();
        if(!Dragging) return;
        SetPointerValue(e);
        e.Handled=true;
    }

    private void Move(object sender,MouseEventArgs e)
    {
        if(Dragging) SetPointerValue(e);
    }

    private void SetPointerValue(MouseEventArgs e)
    {
        var track=slider.Template.FindName("PART_Track",slider) as Track;
        if(track==null || track.Thumb==null) return;
        double inset=track.Thumb.ActualWidth/2;
        double width=track.ActualWidth-inset*2;
        if(width>0) slider.Value=Math.Max(0,Math.Min(1,(e.GetPosition(track).X-inset)/width));
    }

    private async void Finish(object sender,MouseButtonEventArgs e)
    {
        if(!Dragging) return;
        SetPointerValue(e);
        double target=slider.Value*duration();
        Cancel();
        e.Handled=true;
        await seek(target);
    }

    private async void KeyboardSeek(object sender,KeyEventArgs e)
    {
        double length=duration();
        if(!slider.IsEnabled || Dragging || length<=0) return;
        double target=slider.Value*length;
        switch(e.Key)
        {
            case Key.Left: case Key.Down: target-=1; break;
            case Key.Right: case Key.Up: target+=1; break;
            case Key.PageDown: target-=5; break;
            case Key.PageUp: target+=5; break;
            case Key.Home: target=0; break;
            case Key.End: target=length; break;
            default: return;
        }
        e.Handled=true;
        if(!e.IsRepeat) await seek(Math.Max(0,Math.Min(length,target)));
    }
}
