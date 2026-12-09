using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Media.Imaging;

internal sealed class Catalog : IDisposable
{
    internal readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 8000000 };
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8000000 };
    internal Catalog()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("AfterglowDesktop/2.1.21" + (string.IsNullOrEmpty(ReleaseInfo.UpdateUrl) ? "" : " (" + ReleaseInfo.UpdateUrl + ")"));
    }
    internal async Task<object> Get(string url) { return json.DeserializeObject(await Http.GetStringAsync(url)); }
    internal static object Field(object item, string field)
    {
        var map = item as IDictionary<string,object>;
        object result;
        return map != null && map.TryGetValue(field, out result) ? result : null;
    }
    internal static string Text(object item, string field) { return Convert.ToString(Field(item,field),CultureInfo.InvariantCulture) ?? ""; }
    internal static IEnumerable<object> Array(object item)
    {
        var list = item as IList;
        return list == null ? Enumerable.Empty<object>() : list.Cast<object>();
    }
    internal static string Normalize(string name)
    {
        return Regex.Replace(name.ToLowerInvariant().Replace("$","s").Normalize(NormalizationForm.FormKD), @"[^\p{L}\p{N}]", "");
    }
    internal static string Edition(string name)
    {
        return Normalize(Regex.Replace(name, @"\s*(?:[\[(]|[-–—])\s*(?:deluxe|expanded|anniversary|remaster(?:ed)?|standard|explicit|clean|bonus).*?$", "",
            RegexOptions.IgnoreCase));
    }
    internal static string Lead(string artist)
    {
        return Regex.Split(artist, @"\s*[,;]|\s+(?:feat\.?|ft\.?|featuring)\s+", RegexOptions.IgnoreCase)[0].Trim();
    }
    internal static string Escape(string text) { return Uri.EscapeDataString(text); }
    internal async Task<string> Lyrics(MediaFrame frame)
    {
        string untimed="";
        string album=Edition(frame.Album);
        foreach (string query in new[] {
            "track_name=" + Escape(frame.Title) + "&artist_name=" + Escape(frame.Artist),
            "q=" + Escape(frame.Title + " " + Lead(frame.Artist)) })
        {
            object result;
            try { result=await Get("https://lrclib.net/api/search?"+query); }
            catch
            {
                if(untimed.Length>0) return untimed;
                throw;
            }
            var candidates = Array(result).Where(x => Edition(Text(x,"trackName")) == Edition(frame.Title) &&
                Normalize(Lead(Text(x,"artistName"))) == Normalize(Lead(frame.Artist))).Select(x =>
                new { Item=x, Diff=frame.Duration <= 0 ? 0 : Math.Abs(frame.Duration - Convert.ToDouble(Field(x,"duration"),CultureInfo.InvariantCulture)) })
                .Where(x => x.Diff <= 18).OrderBy(x => Math.Round(x.Diff))
                .ThenByDescending(x=>album.Length>0 && Edition(Text(x.Item,"albumName"))==album).ThenBy(x=>x.Diff);
            string lineTimed="";
            foreach (var match in candidates)
            {
                var synced = Text(match.Item,"syncedLyrics");
                var plain = Text(match.Item,"plainLyrics");
                if (match.Diff <= 5 && synced.Length > 0)
                {
                    if(global::Lyrics.HasWordStamps(synced)) return synced;
                    if(lineTimed.Length==0) lineTimed=synced;
                }
                if (untimed.Length==0 && plain.Length>0) untimed=plain;
            }
            if(lineTimed.Length>0) return lineTimed;
        }
        return untimed;
    }
    public void Dispose() { Http.Dispose(); }
}

internal static class ArtworkService
{
    internal static BitmapImage Decode(byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0) return null;
        using (var stream = new MemoryStream(bytes, false))
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.DecodePixelWidth = 760;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
    private static bool ArtUri(string value)
    {
        Uri uri;
        return Uri.TryCreate(value,UriKind.Absolute,out uri) && uri.Scheme == Uri.UriSchemeHttps &&
            (uri.Host == "deezer.com" || uri.Host.EndsWith(".dzcdn.net",StringComparison.OrdinalIgnoreCase) ||
             uri.Host.EndsWith(".deezer.com",StringComparison.OrdinalIgnoreCase));
    }
    private static string Quoted(string value) { return "\"" + value.Replace("\\","\\\\").Replace("\"","\\\"") + "\""; }
    private const string CoverArchive = "https://coverartarchive.org/";
    private static readonly Dictionary<string,string> VerifiedReleases = new Dictionary<string,string>
    {
        { "atlonglastasap", "release/7b032e4a-74d1-4be8-bcae-6a6dec6172a5" },
        { "longliveasap", "release-group/c0eb54b5-757a-452a-a248-d7dbdb39cd18" },
        { "liveloveasap", "release-group/1b4d965f-4827-488b-9bd8-2d724e3cf282" },
        { "testing", "release/8cb1451e-5123-4718-aa50-b939f20927b4" },
        { "dontbedumb", "release-group/132f6b97-eb7b-44d4-9b34-97014e1e9039" }
    };
    private static bool SameArtist(string name,string artist)
    {
        return Catalog.Normalize(Catalog.Lead(name)) == artist;
    }
    private static async Task<BitmapImage> ArchiveCover(Catalog catalog,string route)
    {
        try { return Decode(await catalog.Http.GetByteArrayAsync(CoverArchive + route + "/front-500")); }
        catch (Exception) { return null; }
    }
    private static async Task<BitmapImage> DeezerCover(Catalog catalog,MediaFrame frame,string album,string artist)
    {
        string lead=Catalog.Lead(frame.Artist);
        string[] queries=album.Length>0?
            new[]{ "album:"+Quoted(frame.Album)+" artist:"+Quoted(lead),
                   "track:"+Quoted(frame.Title)+" artist:"+Quoted(lead) }:
            new[]{ "track:"+Quoted(frame.Title)+" artist:"+Quoted(lead) };
        foreach(string query in queries)
        {
            try
            {
                var data=await catalog.Get("https://api.deezer.com/search?limit=15&q="+Catalog.Escape(query));
                foreach(var item in Catalog.Array(Catalog.Field(data,"data")))
                {
                    var release=Catalog.Field(item,"album");
                    if(!SameArtist(Catalog.Text(Catalog.Field(item,"artist"),"name"),artist)) continue;
                    if(album.Length>0 && Catalog.Edition(Catalog.Text(release,"title"))!=album) continue;
                    if(album.Length==0 && Catalog.Edition(Catalog.Text(item,"title"))!=Catalog.Edition(frame.Title)) continue;
                    string url=Catalog.Text(release,"cover_big");
                    if(!ArtUri(url)) continue;
                    try { return Decode(await catalog.Http.GetByteArrayAsync(url)); }
                    catch(Exception) { }
                }
            }
            catch(Exception) { }
        }
        return null;
    }
    private static bool MatchesCredit(object item,string artist)
    {
        return Catalog.Array(Catalog.Field(item,"artist-credit")).Any(a=>SameArtist(Catalog.Text(a,"name"),artist) ||
            SameArtist(Catalog.Text(Catalog.Field(a,"artist"),"name"),artist));
    }
    private static async Task<BitmapImage> MusicBrainzCover(Catalog catalog,MediaFrame frame,string album,string artist)
    {
        if(album.Length==0) return null;
        string name=Regex.Replace(frame.Album,@"\s*(?:[\[(]|[-–—])\s*(?:deluxe|expanded|anniversary|remaster(?:ed)?|standard|explicit|clean|bonus).*?$","",RegexOptions.IgnoreCase);
        // Query by album only: the API tokenizes artist punctuation and aliases inconsistently.
        var response=await catalog.Get("https://musicbrainz.org/ws/2/release-group/?fmt=json&limit=25&query="+
            Catalog.Escape("releasegroup:"+Quoted(name)));
        var groups=Catalog.Array(Catalog.Field(response,"release-groups")).Where(
            item=>Catalog.Edition(Catalog.Text(item,"title"))==album && MatchesCredit(item,artist));
        foreach(var group in groups.Take(2))
        {
            Guid id;
            if(!Guid.TryParse(Catalog.Text(group,"id"),out id)) continue;
            var cover=await ArchiveCover(catalog,"release-group/"+id);
            if(cover!=null) return cover;
            var releaseData=await catalog.Get("https://musicbrainz.org/ws/2/release/?fmt=json&limit=12&release-group="+id);
            var releases=Catalog.Array(Catalog.Field(releaseData,"releases"))
                .Where(r=>Catalog.Edition(Catalog.Text(r,"title"))==album)
                .OrderByDescending(r=>Catalog.Text(r,"title")==frame.Album);
            foreach(var release in releases.Take(3))
            {
                Guid releaseId;
                if(!Guid.TryParse(Catalog.Text(release,"id"),out releaseId)) continue;
                cover=await ArchiveCover(catalog,"release/"+releaseId);
                if(cover!=null) return cover;
            }
        }
        return null;
    }
    internal static async Task<BitmapImage> Find(Catalog catalog,MediaFrame frame)
    {
        string album=Catalog.Edition(frame.Album);
        string artist=Catalog.Normalize(Catalog.Lead(frame.Artist));
        if(artist.Length==0) return null;
        string route;
        if(artist=="asaprocky" && VerifiedReleases.TryGetValue(album,out route))
        {
            var direct=await ArchiveCover(catalog,route);
            if(direct!=null) return direct;
        }
        var cover=await DeezerCover(catalog,frame,album,artist);
        return cover ?? await MusicBrainzCover(catalog,frame,album,artist);
    }

}

internal sealed class LyricWord { internal string Text; internal double At; }
internal sealed class LyricLine
{
    internal string Text;
    internal double At, End;
    internal bool Exact, Instrumental;
    internal readonly List<LyricWord> Words = new List<LyricWord>();
}
internal static class Lyrics
{
    internal const string MusicNote="\u266B";
    private static readonly Regex InstrumentalMarker=new Regex(@"^(?:[♪♫♬♩\s]+|\[\s*instrumental\s*\]|\(\s*instrumental\s*\)|instrumental)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private const string Stamp = @"(\d{1,3}):([0-5]\d)(?:[.:](\d{1,3}))?";
    private static readonly Regex Line = new Regex(@"\[" + Stamp + @"\]");
    private static readonly Regex Word = new Regex("<" + Stamp + ">");
    internal static bool HasWordStamps(string text) { return Word.IsMatch(text); }
    private static double Seconds(Match match)
    {
        var digits = match.Groups[3].Value;
        return int.Parse(match.Groups[1].Value) * 60 + int.Parse(match.Groups[2].Value) +
                (digits.Length == 0 ? 0 : int.Parse(digits) / Math.Pow(10,digits.Length));
    }
    internal static List<LyricLine> Parse(string text, double duration)
    {
        var lines = new List<LyricLine>();
        var plain = new List<LyricLine>();
        var shift = Regex.Match(text ?? "", @"\[offset:\s*(-?\d+)\]", RegexOptions.IgnoreCase);
        double offset;
        if (!double.TryParse(shift.Groups[1].Value,out offset)) offset = 0;
        offset /= 1000;
        foreach (var raw in Regex.Split((text ?? "").TrimStart((char)0xfeff),@"\r?\n"))
        {
            string content = Line.Replace(raw,"");
            string printable = Word.Replace(content,"").Trim();
            if (Regex.IsMatch(printable,@"^\[[a-z]+:.*\]$",RegexOptions.IgnoreCase)) continue;
            var stamps = Line.Matches(raw);
            bool instrumental=printable.Length==0 || InstrumentalMarker.IsMatch(printable);
            if (!instrumental) plain.Add(new LyricLine { Text=printable, At=-1 });
            if (stamps.Count == 0) continue;
            foreach (Match stamp in stamps)
            {
                var entry = new LyricLine { Text=instrumental?MusicNote:printable,
                    At=Math.Max(0,Seconds(stamp)-offset), Instrumental=instrumental };
                if(instrumental) { lines.Add(entry); continue; }
                var marks = Word.Matches(content);
                if (marks.Count > 0 && !string.IsNullOrWhiteSpace(content.Substring(0,marks[0].Index)))
                    entry.Words.Add(new LyricWord { At=entry.At, Text=content.Substring(0,marks[0].Index) });
                for (int i=0; i<marks.Count; i++)
                {
                    var mark=marks[i];
                    var start=mark.Index+mark.Length;
                    var end=i+1<marks.Count ? marks[i+1].Index : content.Length;
                    var at=Math.Max(0, Seconds(stamp)-offset+Seconds(mark)-Seconds(stamps[0]));
                    string chunk=content.Substring(start,end-start);
                    if (!string.IsNullOrWhiteSpace(chunk)) entry.Words.Add(new LyricWord { At=at, Text=chunk });
                    else if (i+1==marks.Count) entry.End=at;
                }
                entry.Exact=entry.Words.Count>0;
                if(entry.Exact) entry.At=Math.Min(entry.At,entry.Words[0].At);
                lines.Add(entry);
            }
        }
        if (lines.Count==0 || (plain.Count>0 && lines.All(x=>x.Instrumental))) return plain;
        lines=lines.OrderBy(x=>x.At).ThenByDescending(x=>x.Instrumental).ToList();
        for(int i=lines.Count-1;i>=0;i--)
        {
            if(!lines[i].Instrumental) continue;
            bool sameCue=i+1<lines.Count && lines[i+1].At==lines[i].At;
            if(sameCue || (i>0 && lines[i-1].Instrumental)) lines.RemoveAt(i);
        }
        for (int i=0;i<lines.Count;i++)
        {
            var line=lines[i];
            double next=i+1<lines.Count ? lines[i+1].At : Math.Max(duration,line.At+2);
            if(line.Instrumental) { line.End=next; continue; }
            if (line.Exact)
            {
                if (line.End<=line.At) line.End=next;
                var segments=line.Words.ToArray();
                line.Words.Clear();
                for (int j=0;j<segments.Length;j++)
                {
                    var segment=segments[j];
                    var parts=Regex.Matches(segment.Text,@"\S+\s*");
                    if (parts.Count==1) { line.Words.Add(segment); continue; }
                    line.Exact=false;
                    double span=Math.Max(0,(j+1<segments.Length?segments[j+1].At:line.End)-segment.At);
                    for (int k=0;k<parts.Count;k++)
                        line.Words.Add(new LyricWord { At=segment.At+span*k/parts.Count,Text=parts[k].Value });
                }
            }
            else
            {
                var words=Regex.Matches(line.Text,@"\S+\s*").Cast<Match>().ToArray();
                var weights=words.Select(w=>Math.Sqrt(w.Value.Trim().Length)).ToArray();
                var length=Math.Min(Math.Max(.01,next-line.At),Math.Max(.65,words.Length*.58));
                double used=0, total=weights.Sum();
                for (int j=0;j<words.Length;j++)
                {
                    line.Words.Add(new LyricWord { At=line.At+length*used/total,Text=words[j].Value });
                    used+=weights[j];
                }
                line.End=line.At+length;
            }
        }
        return lines;
    }
}
