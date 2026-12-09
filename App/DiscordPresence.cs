using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class DiscordPresence : IDisposable
{
    private readonly object gate=new object();
    private readonly int pid=Process.GetCurrentProcess().Id;
    private readonly JavaScriptSerializer json=new JavaScriptSerializer();
    private string application="", details="";
    private bool stopped, running;
    private NamedPipeClientStream connection;

    internal static bool ValidId(string id)
    {
        ulong value;
        return Regex.IsMatch(id??"", @"\A[0-9]{17,20}\z") && ulong.TryParse(id,out value);
    }

    internal void Update(string id,MediaFrame frame)
    {
        string song=frame==null || !frame.Playing || string.IsNullOrWhiteSpace(frame.Title)?"":frame.Title.Trim();
        if(song.Length>0 && !string.IsNullOrWhiteSpace(frame.Artist)) song+=" — "+frame.Artist.Trim();
        if(song.Length>128) song=song.Substring(0,char.IsHighSurrogate(song[126])?126:127)+"…";
        lock(gate)
        {
            if(stopped) return;
            application=ValidId(id)?id:"";
            details=song;
            if(running || application.Length==0) return;
            running=true;
            Task.Run((Func<Task>)Run);
        }
    }

    private async Task Run()
    {
        while(true)
        {
            string id;
            lock(gate)
            {
                id=application;
                if(stopped || id.Length==0) { running=false; return; }
            }
            try
            {
                using(var pipe=Connect())
                {
                    lock(gate)
                    {
                        if(stopped) continue;
                        connection=pipe;
                    }
                    if(pipe!=null) await Publish(pipe,id);
                }
            }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(ObjectDisposedException) { }
            catch(InvalidOperationException) { }
            catch(ArgumentException) { }
            finally { lock(gate) connection=null; }
            await Task.Delay(3000);
        }
    }

    private static NamedPipeClientStream Connect()
    {
        for(int i=0;i<10;i++)
        {
            var pipe=new NamedPipeClientStream(".","discord-ipc-"+i,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification);
            bool connected=false;
            try
            {
                pipe.Connect(45);
                connected=true;
                return pipe;
            }
            catch(TimeoutException) { }
            catch(IOException) { }
            catch(UnauthorizedAccessException) { }
            finally { if(!connected) pipe.Dispose(); }
        }
        return null;
    }

    private async Task Publish(NamedPipeClientStream pipe,string id)
    {
        await Write(pipe,0,json.Serialize(new { v=1,client_id=id }));
        var incoming=Read(pipe);
        bool ready=false;
        string sent="";
        var handshake=Stopwatch.StartNew();
        while(true)
        {
            string requested, song;
            lock(gate) { if(stopped) return; requested=application; song=details; }
            if(id!=requested)
            {
                if(ready && sent.Length>0) await Activity(pipe,"");
                return;
            }
            if(ready && song!=sent)
            {
                await Activity(pipe,song);
                sent=song;
            }
            if(!ready && handshake.ElapsedMilliseconds>5000) return;
            if(await Task.WhenAny(incoming,Task.Delay(400))!=incoming) continue;
            var packet=await incoming;
            if(packet.Item1==2) return;
            if(packet.Item1==3) await Write(pipe,4,packet.Item2);
            if(!ready && packet.Item1==1)
            {
                var message=json.DeserializeObject(packet.Item2) as Dictionary<string,object>;
                object evt;
                ready=message!=null && message.TryGetValue("evt",out evt) && Equals(evt,"READY");
            }
            incoming=Read(pipe);
        }
    }

    private Task Activity(Stream pipe,string song)
    {
        object activity=song.Length==0?null:new
        {
            details=song,
            assets=new { large_image="afterglow" }
        };
        return Write(pipe,1,json.Serialize(new
        {
            cmd="SET_ACTIVITY",nonce=Guid.NewGuid().ToString("N"),args=new { pid=pid,activity=activity }
        }));
    }

    private static async Task<Tuple<int,string>> Read(Stream pipe)
    {
        var header=new byte[8];
        await Fill(pipe,header);
        int length=BitConverter.ToInt32(header,4);
        if(length<0 || length>1024*1024) throw new IOException("Invalid Discord message length.");
        var payload=new byte[length];
        await Fill(pipe,payload);
        return Tuple.Create(BitConverter.ToInt32(header,0),Encoding.UTF8.GetString(payload));
    }

    private static async Task Fill(Stream pipe,byte[] bytes)
    {
        int offset=0;
        while(offset<bytes.Length)
        {
            int read=await pipe.ReadAsync(bytes,offset,bytes.Length-offset);
            if(read==0) throw new EndOfStreamException();
            offset+=read;
        }
    }

    private static async Task Write(Stream pipe,int opcode,string message)
    {
        var payload=Encoding.UTF8.GetBytes(message);
        var packet=new byte[8+payload.Length];
        Buffer.BlockCopy(BitConverter.GetBytes(opcode),0,packet,0,4);
        Buffer.BlockCopy(BitConverter.GetBytes(payload.Length),0,packet,4,4);
        Buffer.BlockCopy(payload,0,packet,8,payload.Length);
        await pipe.WriteAsync(packet,0,packet.Length);
    }

    public void Dispose()
    {
        lock(gate)
        {
            stopped=true;
            if(connection!=null) connection.Dispose();
        }
    }
}
