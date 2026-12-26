using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace VideoJoin
{
    public class Track
    {
        public int Id, Width, Height, Channels;
        public string Codec;
        public double Duration, Bitrate, Fps, Hz;
        public bool Estimated;
        public static double Number(string s)
        {
            double n;
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && n > 0 && !double.IsInfinity(n) ? n : 0;
        }
        static string Tag(XElement e, string key)
        {
            var t = e.Descendants("tag").FirstOrDefault(x => string.Equals((string)x.Attribute("key"), key, StringComparison.OrdinalIgnoreCase));
            return t == null ? "" : (string)t.Attribute("value");
        }
        public Track(XElement e, double fallback)
        {
            Id = (int)e.Attribute("index");
            Codec = (string)e.Attribute("codec_name") ?? "?";
            Width = (int?)e.Attribute("width") ?? 0;
            Height = (int?)e.Attribute("height") ?? 0;
            var rotation = e.Descendants("side_data").Select(x => (int?)x.Attribute("rotation")).FirstOrDefault(x => x.HasValue);
            if (Math.Abs(rotation ?? 0) % 180 == 90) { int w = Width; Width = Height; Height = w; }
            Channels = (int?)e.Attribute("channels") ?? 0;
            Hz = Number((string)e.Attribute("sample_rate"));
            Duration = Number((string)e.Attribute("duration"));
            string[] time = (Tag(e, "DURATION") ?? "").Split(':');
            if (Duration == 0 && time.Length == 3)
                Duration = Number(time[0])*3600 + Number(time[1])*60 + Number(time[2]);
            if (Duration == 0) Duration = fallback;
            Bitrate = Number((string)e.Attribute("bit_rate"));
            if (Bitrate == 0) Bitrate = Number(Tag(e, "BPS"));
            var fps = ((string)e.Attribute("avg_frame_rate") ?? "").Split('/');
            if (fps.Length == 2 && Number(fps[1]) > 0) Fps = Number(fps[0])/Number(fps[1]);
        }
        public string Name
        {
            get {
                switch (Codec) {
                    case "h264": return "H.264";
                    case "hevc": return "H.265";
                    case "vp9": return "VP9";
                    case "opus": return "Opus";
                    case "vorbis": return "Vorbis";
                    default: return Codec.ToUpperInvariant();
                }
            }
        }
        public string Rate(bool loading)
        {
            if (Bitrate <= 0) return loading ? "計算中…" : "無資料";
            return (Estimated ? "約 " : "") + (Bitrate/1000).ToString(Bitrate<10000 ? "0.##" : "0", CultureInfo.InvariantCulture) + " kbps";
        }
    }

    public class Media
    {
        public string Path;
        public long Bytes;
        public DateTime Modified;
        public double Duration;
        public Track Video, Audio;
        public bool NeedRates { get { return new[]{ Video,Audio }.Any(t => t!=null && t.Bitrate==0 && t.Duration>0); } }
        public bool Unchanged()
        {
            var f = new FileInfo(Path);
            return f.Exists && f.Length == Bytes && f.LastWriteTimeUtc == Modified;
        }
        public static string LengthText(double seconds)
        {
            if (seconds<=0) return "無資料";
            var t = TimeSpan.FromSeconds(seconds);
            return string.Format("{0:00}:{1:00}:{2:00}.{3:000}", (int)t.TotalHours, t.Minutes, t.Seconds, t.Milliseconds);
        }
    }

    public class Engine
    {
        public readonly string Ffmpeg, Probe;
        public Engine()
        {
            var folders = new List<string> { AppDomain.CurrentDomain.BaseDirectory, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin") };
            folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
            var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WinGet");
            folders.Add(Path.Combine(winget, "Links"));
            try {
                foreach (var dir in Directory.GetDirectories(Path.Combine(winget, "Packages"), "*FFmpeg*"))
                    foreach (var sub in Directory.GetDirectories(dir,"ffmpeg*")) folders.Add(Path.Combine(sub,"bin"));
            } catch (IOException) {} catch (UnauthorizedAccessException) {}
            foreach (var s in folders) {
                try {
                    var dir = s.Trim().Trim('"');
                    if (!Path.IsPathRooted(dir)) continue;
                    var a=Path.Combine(dir,"ffmpeg.exe"); var b=Path.Combine(dir,"ffprobe.exe");
                    if (File.Exists(a) && File.Exists(b)) { Ffmpeg=a; Probe=b; break; }
                } catch (ArgumentException) {}
            }
        }
        static string Q(string path) { return "\"" + path + "\""; }
        static Process Launch(string exe,string args)
        {
            var info = new ProcessStartInfo(exe,args) {
                UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true,
                StandardOutputEncoding=new UTF8Encoding(false), StandardErrorEncoding=new UTF8Encoding(false)
            };
            return Process.Start(info);
        }
        static void Kill(Process p) { try { if(!p.HasExited) p.Kill(); } catch (InvalidOperationException) {} catch (System.ComponentModel.Win32Exception) {} }
        static string Read(Process p, CancellationToken ct, Action<string> line, Stream binary)
        {
            using(p)
            using(ct.Register(()=>Kill(p))) {
                var error = p.StandardError.ReadToEndAsync();
                string data = "";
                if (binary!=null) p.StandardOutput.BaseStream.CopyTo(binary);
                else if (line==null) data = p.StandardOutput.ReadToEnd();
                else {
                    string row;
                    while ((row = p.StandardOutput.ReadLine()) != null) line(row);
                }
                p.WaitForExit();
                ct.ThrowIfCancellationRequested();
                var msg = error.GetAwaiter().GetResult().Trim();
                if (p.ExitCode!=0)
                    throw new InvalidDataException(msg.Length==0 ? "無法處理檔案，請確認檔案是否完整。" : msg.Substring(0,Math.Min(1000,msg.Length)));
                return data;
            }
        }
        public Media Inspect(string path, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var f = new FileInfo(path);
            if(!f.Exists) throw new FileNotFoundException("找不到選取的檔案。");
            var m = new Media { Path=f.FullName, Bytes=f.Length, Modified=f.LastWriteTimeUtc };
            string xml = Read(Launch(Probe,"-v error -protocol_whitelist file -show_format -show_streams -of xml -i "+Q(path)),ct,null,null);
            var doc = XDocument.Parse(xml);
            m.Duration = Track.Number((string)doc.Descendants("format").Single().Attribute("duration"));
            foreach(var e in doc.Descendants("stream")) {
                var d=e.Element("disposition");
                if (d!=null && ((string)d.Attribute("attached_pic")=="1" || (string)d.Attribute("timed_thumbnails")=="1")) continue;
                switch ((string)e.Attribute("codec_type")) {
                    case "video": if(m.Video==null) m.Video=new Track(e,m.Duration); break;
                    case "audio": if(m.Audio==null) m.Audio=new Track(e,m.Duration); break;
                }
            }
            if(m.Duration==0) m.Duration=Math.Max(m.Video==null?0:m.Video.Duration,m.Audio==null?0:m.Audio.Duration);
            return m;
        }
        public void Measure(Media m,CancellationToken ct)
        {
            long v=0,a=0;
            Read(Launch(Probe,"-v error -protocol_whitelist file -show_packets -show_entries packet=stream_index,size -of csv=p=0 -i "+Q(m.Path)),ct,
                row=>{
                    var vals=row.Split(',');
                    int idx, size;
                    if(vals.Length<2 || !int.TryParse(vals[0],out idx) || !int.TryParse(vals[1],out size)) return;
                    if(m.Video!=null && idx==m.Video.Id) v+=size;
                    if(m.Audio!=null && idx==m.Audio.Id) a+=size;
                },null);
            SetRate(m.Video,v);
            SetRate(m.Audio,a);
        }
        static void SetRate(Track track,long bytes)
        {
            if(track!=null && track.Bitrate==0 && bytes>0 && track.Duration>0) {
                track.Estimated=true;
                track.Bitrate=8.0*bytes/track.Duration;
            }
        }
        public byte[] Thumbnail(Media m,CancellationToken ct)
        {
            using(var stream=new MemoryStream()) {
                Read(Launch(Ffmpeg,"-nostdin -v error -protocol_whitelist file -i "+Q(m.Path)+" -map 0:"+m.Video.Id+
                    " -frames:v 1 -vf scale=180:132:force_original_aspect_ratio=decrease -c:v png -f image2pipe pipe:1"),ct,null,stream);
                return stream.ToArray();
            }
        }
        public static bool Same(string a,string b)
        {
            return string.Equals(Path.GetFullPath(a),Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);
        }
        public void Merge(Media video, Media audio, string target, bool overwrite, CancellationToken ct, Action<double> progress)
        {
            ct.ThrowIfCancellationRequested();
            if(Same(target,video.Path) || Same(target,audio.Path)) throw new IOException("請選擇與來源檔案不同的輸出檔名。");
            if(!video.Unchanged() || !audio.Unchanged()) throw new IOException("來源檔案已移動或變更，請重新選取。");
            string ext=Path.GetExtension(target).ToLowerInvariant();
            if(ext!=".mp4" && ext!=".webm") throw new IOException("請選擇 MP4 或 WebM 輸出。");
            string temp=Path.Combine(Path.GetDirectoryName(target),".merge-"+Guid.NewGuid().ToString("N")+ext);
            var plan=new Plan(video,audio,ext==".webm");
            double seconds=video.Video.Duration;
            try {
                var args="-v error -xerror -nostdin -nostats -progress pipe:1 -n -protocol_whitelist file -i "+Q(video.Path);
                if(seconds>0) args+=" -t "+seconds.ToString("0.######",CultureInfo.InvariantCulture);
                args+=" -protocol_whitelist file -i "+Q(audio.Path)+" -map 0:"+video.Video.Id+" -map 1:"+audio.Audio.Id+
                      " -map_chapters -1 -map_metadata -1 "+plan.Options+" "+Q(temp);
                Read(Launch(Ffmpeg,args),ct,line=>{
                    long us;
                    if(seconds>0 && line.StartsWith("out_time_us=") && long.TryParse(line.Substring(12),out us))
                        progress(Math.Max(0,Math.Min(.99,us/1000000.0/seconds)));
                },null);
                ct.ThrowIfCancellationRequested();
                var result=Inspect(temp,ct);
                if(result.Video==null || result.Audio==null || (seconds>0 && result.Duration>0 && result.Duration < seconds-0.4))
                    throw new InvalidDataException("輸出缺少影音軌或片長異常，請檢查來源檔案。");
                ct.ThrowIfCancellationRequested();
                if(overwrite && File.Exists(target)) File.Replace(temp,target,null);
                else File.Move(temp,target);
            } finally {
                try { if(File.Exists(temp)) File.Delete(temp); } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
        }
    }

    public class Plan
    {
        public readonly string Options, Description;
        public Plan(Media video,Media audio,bool web)
        {
            Track v=video.Video,a=audio.Audio;
            bool copyV=web ? new[]{"vp8","vp9","av1"}.Contains(v.Codec) :
                new[]{"h264","hevc","av1","mpeg4","vp9"}.Contains(v.Codec);
            bool copyA=web ? a.Codec=="opus" || a.Codec=="vorbis" : a.Codec=="aac" || a.Codec=="alac";
            string vc=copyV?"-c:v copy":web?"-c:v libvpx-vp9 -crf 30 -b:v 0 -row-mt 1 -cpu-used 4 -threads 6":
                "-c:v libx264 -preset veryfast -crf 18 -vf pad=ceil(iw/2)*2:ceil(ih/2)*2 -pix_fmt yuv420p";
            string ac=copyA?"-c:a copy":web?"-c:a libopus "+(a.Channels>2?"-mapping_family 1 -b:a 320k":"-b:a 160k"):
                "-c:a aac -b:a "+(a.Channels>2?"384k":"192k");
            Options=vc+" "+ac+(web?"":" -movflags +faststart");
            string timing="依影片長度輸出";
            if (v.Duration>0 && a.Duration>0) {
                if (a.Duration-v.Duration>.05) timing="音源較長，將裁掉超出部分";
                if (v.Duration-a.Duration>.05) timing="音源較短，結尾保留畫面並靜音";
            }
            Description="畫面"+(copyV?"保留 "+v.Name:web?"轉為 VP9":"轉為 H.264")+"　·　聲音"+
                (copyA?"保留 "+a.Name:web?"轉為 Opus":"轉為 AAC")+"　·　"+timing;
        }
    }
}
