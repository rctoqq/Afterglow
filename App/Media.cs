using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

internal sealed class MediaFrame
{
    internal object Session, Thumbnail;
    internal string Title = "", Artist = "", Album = "";
    internal bool Playing, Play, Previous, Next, Seek, HasPosition;
    internal double Position, Duration, Start;
    internal DateTimeOffset TimelineUpdated;
}

internal sealed class PlaybackClock
{
    private double position, anchoredAt, rate=1;
    private double seekSentAt, seekDeadline;
    private double correctionAt=-1, correctionError;
    private DateTimeOffset seekBaseline, lastTimeline;
    private bool waitingForSeek;

    internal double Position(MediaFrame frame, double now)
    {
        if(frame==null) return 0;
        return Clamp(frame,position+(frame.Playing?(now-anchoredAt)*rate:0));
    }

    internal void Seek(MediaFrame frame,double target,double sentAt,double now)
    {
        position=Clamp(frame,target);
        anchoredAt=now;
        rate=1;
        seekSentAt=sentAt;
        seekDeadline=now+2.5;
        seekBaseline=frame.TimelineUpdated;
        waitingForSeek=true;
        correctionAt=-1;
    }

    internal bool Update(MediaFrame previous,MediaFrame next,bool sameTrack,double now)
    {
        double predicted=Position(previous,now);
        double nextPosition=next==null?0:next.Position;
        double nextRate=1;
        bool jumped=false;
        if(!sameTrack || next==null)
        {
            waitingForSeek=false;
            correctionAt=-1;
            lastTimeline=DateTimeOffset.MinValue;
        }
        else
        {
            bool hasClockSample=next.HasPosition && (next.TimelineUpdated>DateTimeOffset.MinValue ||
                !previous.HasPosition || next.Position!=previous.Position);
            bool fresh=hasClockSample && (next.TimelineUpdated==DateTimeOffset.MinValue ||
                next.TimelineUpdated>lastTimeline);
            double error=nextPosition-predicted;
            if(waitingForSeek)
            {
                bool confirmed=fresh && (next.TimelineUpdated==DateTimeOffset.MinValue || next.TimelineUpdated>seekBaseline) &&
                    Math.Abs(error)<=Math.Max(.65,now-seekSentAt+.35);
                if(confirmed || now>=seekDeadline)
                {
                    waitingForSeek=false;
                    fresh=next.HasPosition;
                }
                else fresh=false;
            }
            if(waitingForSeek || !hasClockSample)
            {
                correctionAt=-1;
                nextPosition=predicted;
            }
            else if(next.Playing)
            {
                // Hold large corrections until successive polls agree. A stale report on
                // resume must not move playback back to the previous paused position.
                if(!previous.Playing) correctionAt=-1;
                bool large=Math.Abs(error)>=.65;
                if(!large) correctionAt=-1;
                else if(correctionAt<0 || Math.Abs(error-correctionError)>.50)
                {
                    correctionAt=now;
                    correctionError=error;
                }
                bool confirmedCorrection=large && now-correctionAt>=.65;
                if(confirmedCorrection && Math.Abs(error)>=3)
                {
                    correctionAt=-1;
                    jumped=true;
                }
                else
                {
                    nextPosition=predicted;
                    if((!large || confirmedCorrection) && Math.Abs(error)>.06)
                        nextRate=1+Math.Max(-.24,Math.Min(.24,error*.55));
                }
            }
            else
            {
                correctionAt=-1;
                if(!fresh) nextPosition=predicted;
            }
        }
        if(next!=null && next.HasPosition && next.TimelineUpdated>lastTimeline)
            lastTimeline=next.TimelineUpdated;
        position=next==null?0:Clamp(next,nextPosition);
        anchoredAt=now;
        rate=nextRate;
        return jumped;
    }

    private static double Clamp(MediaFrame frame,double value)
    {
        return Math.Max(0,frame.Duration>0?Math.Min(frame.Duration,value):value);
    }
}

internal sealed class MediaBridge
{
    private dynamic manager;
    private readonly Dictionary<Type, MethodInfo> taskMethods = new Dictionary<Type, MethodInfo>();
    private readonly string media = "Windows.Media.Control.";
    private readonly string streams = "Windows.Storage.Streams.";
    private MethodInfo asTask;
    private static Type WinType(string name)
    {
        string contract = name.StartsWith("Windows.Media.",StringComparison.Ordinal) ? "Windows.Media" : "Windows.Storage.Streams";
        return Type.GetType(name + ", " + contract + ", ContentType=WindowsRuntime", false) ??
               Type.GetType(name + ", Windows, ContentType=WindowsRuntime", true);
    }
    private static Assembly Runtime()
    {
        try { return Assembly.Load("System.Runtime.WindowsRuntime, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"); }
        catch
        {
            var gac = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Microsoft.NET\assembly\GAC_MSIL\System.Runtime.WindowsRuntime");
            if (!Directory.Exists(gac)) throw;
            return Assembly.LoadFrom(Directory.GetFiles(gac, "System.Runtime.WindowsRuntime.dll", SearchOption.AllDirectories).First());
        }
    }
    private async Task<object> Wait(object operation, Type type)
    {
        if (asTask == null)
        {
            asTask = Runtime().GetType("System.WindowsRuntimeSystemExtensions").GetMethods().First(
                m => m.Name == "AsTask" && m.IsGenericMethodDefinition && m.GetParameters().Length == 1 &&
                m.GetParameters()[0].ParameterType.Name == "IAsyncOperation`1");
        }
        MethodInfo method;
        if (!taskMethods.TryGetValue(type, out method)) taskMethods[type] = method = asTask.MakeGenericMethod(type);
        var task = (Task)method.Invoke(null, new[] { operation });
        if (await Task.WhenAny(task, Task.Delay(5000)) != task) throw new TimeoutException("Windows media did not respond.");
        await task;
        return task.GetType().GetProperty("Result").GetValue(task, null);
    }
    private static bool IsSpotify(dynamic session)
    {
        if (session == null) return false;
        string source = session.SourceAppUserModelId;
        return System.Text.RegularExpressions.Regex.IsMatch(source ?? "",
             @"(?:^SpotifyAB\.SpotifyMusic_|(?:^|[\\.!/])spotify(?:[\\.!/]|$))",
             System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }
    internal void Reset() { manager = null; }

    internal async Task<MediaFrame> Read()
    {
        if (manager == null)
        {
            var type = WinType(media + "GlobalSystemMediaTransportControlsSessionManager");
            manager = await Wait(type.GetMethod("RequestAsync").Invoke(null, null), type);
        }
        dynamic current = manager.GetCurrentSession();
        dynamic session = IsSpotify(current) ? current : null;
        bool isCurrent = session != null;
        if (session == null)
        {
            foreach (object candidate in (IEnumerable)manager.GetSessions())
                if (IsSpotify(candidate)) { session = candidate; break; }
        }
        if (session == null) return null;
        object pending = session.TryGetMediaPropertiesAsync();
        dynamic item = await Wait(pending, WinType(media + "GlobalSystemMediaTransportControlsSessionMediaProperties"));
        if (item == null) return null;
        dynamic playback = session.GetPlaybackInfo();
        dynamic controls = playback != null ? playback.Controls : null;
        bool playing = playback != null && playback.PlaybackStatus.ToString() == "Playing";
        var frame = new MediaFrame {
            Session = session, Title = item.Title ?? "", Artist = item.Artist ?? "", Album = item.AlbumTitle ?? "",
            Thumbnail = item.Thumbnail, Playing = playing,
            Play = isCurrent || (controls != null && (controls.IsPlayPauseToggleEnabled || (playing ? controls.IsPauseEnabled : controls.IsPlayEnabled))),
            Previous = isCurrent || (controls != null && controls.IsPreviousEnabled),
            Next = isCurrent || (controls != null && controls.IsNextEnabled),
            Seek = controls != null && controls.IsPlaybackPositionEnabled
        };
        try
        {
            dynamic timeline = session.GetTimelineProperties();
            if (timeline != null)
            {
                frame.Start = ((TimeSpan)timeline.StartTime).TotalSeconds;
                frame.Duration = Math.Max(0, ((TimeSpan)timeline.EndTime).TotalSeconds - frame.Start);
                var position = ((TimeSpan)timeline.Position).TotalSeconds - frame.Start;
                var updated=(DateTimeOffset)timeline.LastUpdatedTime;
                frame.TimelineUpdated=updated;
                frame.HasPosition=frame.Duration>0 || updated>DateTimeOffset.MinValue || position>0;
                if (playing && updated>DateTimeOffset.MinValue)
                {
                    double age=(DateTimeOffset.UtcNow-updated).TotalSeconds;
                    if (age>=0 && age<(frame.Duration>0?frame.Duration+30:240)) position+=age;
                }
                frame.Position=Math.Max(0,frame.Duration>0?Math.Min(frame.Duration,position):position);
            }
        }
        catch (Exception) { frame.Seek = false; }
        return frame;
    }
    internal async Task<bool> Command(MediaFrame frame, string name, double position)
    {
        dynamic session = frame.Session;
        bool accepted = false;
        try
        {
            object operation;
            switch (name)
            {
                case "previous": operation = session.TrySkipPreviousAsync(); break;
                case "next": operation = session.TrySkipNextAsync(); break;
                case "seek": operation = session.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(frame.Start + position).Ticks); break;
                default:
                    dynamic playback = session.GetPlaybackInfo();
                    operation = playback != null && playback.Controls != null && playback.Controls.IsPlayPauseToggleEnabled
                         ? session.TryTogglePlayPauseAsync() : frame.Playing ? session.TryPauseAsync() : session.TryPlayAsync();
                    break;
            }
            accepted = (bool)await Wait(operation, typeof(bool));
        }
        catch (TimeoutException) { throw; }
        catch (Exception) { if (name == "seek") throw; }
        if (accepted || name=="seek" || manager==null || !IsSpotify(manager.GetCurrentSession())) return accepted;
        byte key=name=="next"?(byte)0xB0:name=="previous"?(byte)0xB1:(byte)0xB3;
        keybd_event(key,0,0,UIntPtr.Zero);
        keybd_event(key,0,2,UIntPtr.Zero);
        return true;
    }

    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);

    internal async Task<BitmapImage> Artwork(object thumbnail)
    {
        if (thumbnail == null) return null;
        dynamic reference = thumbnail;
        object operation = reference.OpenReadAsync();
        dynamic stream = await Wait(operation, WinType(streams + "IRandomAccessStreamWithContentType"));
        object reader = null;
        try
        {
            ulong size = stream.Size;
            if (size == 0 || size > 8000000) return null;
            object input = stream.GetInputStreamAt(0ul);
            reader = Activator.CreateInstance(WinType(streams + "DataReader"), new[] { input });
            dynamic data = reader;
            object load = data.LoadAsync((uint)size);
            uint count = (uint)await Wait(load, typeof(uint));
            if (count != size) return null;
            var bytes = new byte[count];
            data.ReadBytes(bytes);
            return ArtworkService.Decode(bytes);
        }
        finally
        {
            var disposable = reader as IDisposable;
            if (disposable != null) disposable.Dispose();
            disposable = stream as IDisposable;
            if (disposable != null) disposable.Dispose();
        }
    }
}
