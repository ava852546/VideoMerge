using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using Microsoft.Win32;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Input;

[assembly: AssemblyTitle("影音合併")]
[assembly: AssemblyProduct("影音合併")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace VideoJoin
{
    static class Ui
    {
        public static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }
        public static T Load<T>(string file) where T:FrameworkElement
        {
            using(var s = Resource(file)) return (T)XamlReader.Load(s);
        }
        public static Brush Color(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }
        [STAThread]
        public static void Main()
        {
            try {
                var app=new Application();
                var main=new MainView();
                app.Run(main.Win);
            } catch(Exception ex) { MessageBox.Show(ex.GetBaseException().Message,"影音合併",MessageBoxButton.OK,MessageBoxImage.Error); }
        }
    }

    public class Card
    {
        readonly MainView main;
        readonly bool video;
        readonly TextBlock[] values=new TextBlock[6];
        readonly TextBlock label,info;
        readonly Button pick,box;
        readonly Image thumbnail;
        readonly System.Windows.Shapes.Path drawing;
        readonly Brush accent;
        readonly string caption;
        CancellationTokenSource selection;
        public readonly Border Root;
        public Media File;
        public bool Loading;
        public string Error;
        T Get<T>(string name) where T:class { return (T)Root.FindName(name); }
        public Card(MainView owner, bool left)
        {
            main=owner;
            video=left;
            Root=Ui.Load<Border>("Card.xaml");
            accent=Ui.Color(left?"#4255D8":"#087D72");
            caption=left?"影片":"音源";
            Get<Border>("Badge").Background=accent;
            Get<TextBlock>("Num").Text=left?"1":"2";
            Get<TextBlock>("Heading").Text=caption;
            pick=Get<Button>("Pick");
            pick.Content="選擇"+caption;
            pick.Click+=(s,e)=>Choose();
            box=Get<Button>("DropBox");
            box.Background=Ui.Color(left?"#F1F3FF":"#EAF8F5");
            box.BorderBrush=Ui.Color(left?"#D9DFFB":"#C9EAE3");
            box.Click+=(s,e)=>Choose();
            var inside=Get<Grid>("Inside");
            box.SizeChanged+=(s,e)=>inside.Width=Math.Max(0,box.ActualWidth-22);
            drawing=Get<System.Windows.Shapes.Path>("Drawing");
            drawing.Data=Geometry.Parse(left?
                "M4,2 H32 Q35,2 35,5 V25 Q35,28 32,28 H4 Q1,28 1,25 V5 Q1,2 4,2 Z M14,9 L24,15 L14,21 Z":
                "M1,13 V19 M7,8 V24 M13,2 V30 M19,11 V21 M25,6 V26 M31,10 V22 M37,14 V18");
            drawing.Stroke=accent;
            thumbnail=Get<Image>("Thumb");
            label=Get<TextBlock>("FileLabel");
            label.Text="拖曳"+caption+"到這裡";
            label.Foreground=accent;
            info=Get<TextBlock>("FileInfo");
            info.Text=left?"MP4、WebM":"MP3、MP4、WebM、M4A";
            var fields=Get<UniformGrid>("Fields");
            string[] names={"檔案長度","解析度","影片編碼","影片位元率","音訊格式","聲音位元率"};
            for(int i=0;i<names.Length;i++) {
                bool focus=left?i==3:i==5;
                var line=new DockPanel { VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(1,2,1,2) };
                var key=new TextBlock { Text=names[i],Foreground=Ui.Color("#606F84"),Margin=new Thickness(0,0,6,0) };
                values[i]=new TextBlock { Text="—", Foreground=focus?accent:Ui.Color("#22314B"),FontWeight=FontWeights.SemiBold,
                    TextAlignment=TextAlignment.Right,TextTrimming=TextTrimming.CharacterEllipsis };
                line.Children.Add(key);
                line.Children.Add(values[i]);
                fields.Children.Add(line);
            }
            Root.PreviewDragOver+=(s,e)=>{
                e.Effects=Root.IsEnabled && e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;
                e.Handled=true;
            };
            Root.PreviewDrop+=async (s,e)=>{
                e.Handled=true;
                var files=e.Data.GetData(DataFormats.FileDrop) as string[];
                if(Root.IsEnabled && files!=null && files.Length==1) await SelectFile(files[0]);
                else if(Root.IsEnabled) main.Alert("請一次拖曳一個檔案。");
            };
        }
        async void Choose()
        {
            var dlg=new OpenFileDialog { Title="選擇"+caption,Filter=video?"影片 (*.mp4, *.webm)|*.mp4;*.webm":
                "音源 (*.mp3, *.mp4, *.webm, *.m4a)|*.mp3;*.mp4;*.webm;*.m4a" };
            if(dlg.ShowDialog(main.Win)==true) await SelectFile(dlg.FileName);
        }
        void Details(bool scanning)
        {
            var v=File.Video;
            var a=File.Audio;
            values[0].Text=Media.LengthText(File.Duration);
            values[1].Text=v==null?"無影像":v.Width+" × "+v.Height;
            values[2].Text=v==null?"—":v.Name+(v.Fps>0?"  ·  "+v.Fps.ToString("0.##")+" fps":"");
            values[3].Text=v==null?"—":v.Rate(scanning);
            values[4].Text=a==null?"無聲音":a.Name+(a.Hz>0?"  ·  "+(a.Hz/1000).ToString("0.##")+" kHz":"")+
                (a.Channels>0?"  ·  "+a.Channels+" 聲道":"");
            values[5].Text=a==null?"—":a.Rate(scanning);
            foreach(var item in values) item.ToolTip=item.Text;
        }
        public void Stop() { if(selection!=null) selection.Cancel(); }
        public async Task SelectFile(string path)
        {
            if(!Root.IsEnabled) return;
            var ext=Path.GetExtension(path).ToLowerInvariant();
            if(ext!=".mp4" && ext!=".webm" && (video || (ext!=".mp3" && ext!=".m4a"))) {
                main.Alert(video?"請選擇 MP4 或 WebM 影片。":"請選擇 MP3、MP4、WebM 或 M4A 音源。");
                return;
            }
            Stop();
            var local=new CancellationTokenSource();
            selection=local;
            var token=local.Token;
            File=null; Error=null; Loading=true;
            pick.Content="更換"+caption;
            label.Text=Path.GetFileName(path);
            box.ToolTip=path;
            info.Text="讀取中…";
            drawing.Visibility=Visibility.Visible;
            thumbnail.Source=null;
            foreach(var item in values) { item.Text="—"; item.ToolTip=null; }
            main.Changed(video);
            try {
                var m=await Task.Run(()=>main.Engine.Inspect(path,token));
                token.ThrowIfCancellationRequested();
                File=m;
                if(video && m.Video==null) Error="影片沒有影像軌，請更換檔案。";
                if(!video && m.Audio==null) Error="音源沒有聲音軌，請更換檔案。";
                var size=m.Bytes<1048576?(m.Bytes/1024.0).ToString("0.#")+" KB":(m.Bytes/1048576.0).ToString("0.##")+" MB";
                info.Text=ext.Substring(1).ToUpperInvariant()+"  ·  "+size;
                Details(m.NeedRates);
                Loading=false;
                main.Changed(video);
                if(video && m.Video!=null) {
                    try {
                        var bytes=await Task.Run(()=>main.Engine.Thumbnail(m,token));
                        token.ThrowIfCancellationRequested();
                        using(var stream=new MemoryStream(bytes)) {
                            thumbnail.Source=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
                            drawing.Visibility=Visibility.Hidden;
                        }
                    } catch(Exception) { token.ThrowIfCancellationRequested(); }
                }
                if(m.NeedRates) {
                    try { await Task.Run(()=>main.Engine.Measure(m,token)); }
                    catch(Exception) { token.ThrowIfCancellationRequested(); }
                    token.ThrowIfCancellationRequested();
                    Details(false);
                }
            } catch(OperationCanceledException) {}
            catch(Exception ex) {
                if(token.IsCancellationRequested) return;
                Loading=false; File=null;
                info.Text="讀取失敗，請更換檔案";
                Error=caption+"無法讀取，請確認檔案是否完整。";
                box.ToolTip=ex.Message;
                main.Changed(video);
            } finally {
                if(selection==local) selection=null;
                local.Dispose();
            }
        }
    }

    public class MainView
    {
        public readonly Window Win=Ui.Load<Window>("Main.xaml");
        public readonly Engine Engine=new Engine();
        public readonly Card Left,Right;
        readonly TextBlock status,target,plan,action;
        readonly Button browse,go,reveal;
        readonly ProgressBar progress;
        readonly ComboBox format;
        string destination,completed;
        CancellationTokenSource job;
        bool changing,closeAfter,custom;
        T Get<T>(string name) where T:class { return (T)Win.FindName(name); }
        bool Ready { get { return Left.File!=null && Right.File!=null && Left.Error==null && Right.Error==null; } }
        string Ext { get { return format.SelectedIndex==0?".mp4":".webm"; } }
        public MainView()
        {
            using(var s=Ui.Resource("App.ico")) {
                var icon=new IconBitmapDecoder(s,BitmapCreateOptions.None,BitmapCacheOption.OnLoad).Frames.Last();
                Win.Icon=icon;
                Get<Image>("Logo").Source=icon;
            }
            Win.MaxHeight=Math.Max(460,SystemParameters.WorkArea.Height);
            status=Get<TextBlock>("Status"); target=Get<TextBlock>("Target"); plan=Get<TextBlock>("Plan");
            go=Get<Button>("Go"); browse=Get<Button>("Browse"); reveal=Get<Button>("Reveal");
            progress=Get<ProgressBar>("Progress"); format=Get<ComboBox>("Format"); action=Get<TextBlock>("ActionText");
            Left=new Card(this,true); Right=new Card(this,false);
            Get<ContentControl>("Left").Content=Left.Root;
            Get<ContentControl>("Right").Content=Right.Root;
            browse.Click+=(s,e)=>SaveAs();
            format.SelectionChanged+=(s,e)=>{
                if(changing || destination==null) return;
                destination=Path.ChangeExtension(destination,Ext);
                if(!custom) DefaultPath();
                Changed(false);
            };
            go.Click+=async (s,e)=>{
                if(job==null) await Start();
                else { job.Cancel(); go.IsEnabled=false; Status("正在取消…",false); }
            };
            reveal.Click+=(s,e)=>{
                try {
                    Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"/select,\""+completed+"\"");
                } catch(Exception ex) { Alert(ex.Message); }
            };
            Win.Closing+=(s,e)=>{
                if(job!=null) {
                    e.Cancel=true;
                    if(closeAfter || MessageBox.Show(Win,"要取消合併並關閉程式嗎？","影音合併",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes) {
                        closeAfter=true;
                        if(job!=null) job.Cancel();
                        else { e.Cancel=false; Left.Stop(); Right.Stop(); }
                    }
                } else { Left.Stop(); Right.Stop(); }
            };
            if(Engine.Probe==null) {
                Left.Root.IsEnabled=Right.Root.IsEnabled=false;
            }
            Changed(true);
        }
        void DefaultPath()
        {
            string source=Left.File.Path;
            string stem=Path.Combine(Path.GetDirectoryName(source),Path.GetFileNameWithoutExtension(source)+"_合併");
            destination=stem+Ext;
            for(int i=2;File.Exists(destination);i++) destination=stem+" ("+i+")"+Ext;
        }
        void Status(string text,bool error) {
            status.Foreground=Ui.Color(error?"#B32F3E":"#4D617B"); status.Text=text;
        }
        public void Changed(bool newVideo)
        {
            completed=null;
            reveal.Visibility=Visibility.Collapsed;
            if(newVideo) {
                custom=false;
                destination=null;
                if(Left.File!=null && Left.Error==null) {
                    changing=true;
                    format.SelectedIndex=Path.GetExtension(Left.File.Path).ToLowerInvariant()==".webm"?1:0;
                    changing=false;
                    DefaultPath();
                }
            }
            target.Text=destination==null ? "預設存到影片所在的資料夾" : Path.GetFileName(destination);
            target.ToolTip=destination;
            format.IsEnabled=browse.IsEnabled=destination!=null;
            go.IsEnabled=Ready;
            plan.Text=Ready?new Plan(Left.File,Right.File,Ext==".webm").Description:
                "保留完整片長，音源過長會裁切，過短則在結尾靜音。";
            if(Engine.Probe==null) Status("找不到 FFmpeg 與 FFprobe。請把 ffmpeg.exe 和 ffprobe.exe 放在程式旁，再重新開啟。",true);
            else if(Left.Error!=null || Right.Error!=null) Status(Left.Error??Right.Error,true);
            else if(Left.Loading || Right.Loading) Status("正在讀取檔案資訊…",false);
            else if(Ready) Status("可以合併了。",false);
            else Status(Left.File!=null?"請選擇音源。":Right.File!=null?"請選擇影片。":"請選擇影片和音源。",false);
        }
        public void Alert(string message) { MessageBox.Show(Win,message,"影音合併",MessageBoxButton.OK,MessageBoxImage.Warning); }
        void SaveAs()
        {
            var dlg=new SaveFileDialog { Title="選擇輸出檔案",Filter="MP4 影片 (*.mp4)|*.mp4|WebM 影片 (*.webm)|*.webm",
                FileName=Path.GetFileNameWithoutExtension(destination),InitialDirectory=Path.GetDirectoryName(destination),
                AddExtension=true,OverwritePrompt=false,FilterIndex=format.SelectedIndex+1 };
            if(dlg.ShowDialog(Win)!=true) return;
            string ext=Path.GetExtension(dlg.FileName).ToLowerInvariant();
            if(ext!=".webm" && ext!=".mp4") { Alert("請使用 .mp4 或 .webm 副檔名。"); return; }
            custom=true;
            destination=dlg.FileName;
            changing=true;
            format.SelectedIndex=ext==".webm"?1:0;
            changing=false;
            Changed(false);
        }
        public async Task Start()
        {
            if(!Ready || job!=null) return;
            string path=destination;
            if(Engine.Same(path,Left.File.Path) || Engine.Same(path,Right.File.Path)) { Alert("請使用「另存為」選擇其他檔名，避免覆蓋來源。"); return; }
            bool replace=File.Exists(path);
            if(replace && MessageBox.Show(Win,"檔案已存在，確定要取代嗎？\n\n"+path,"確認取代",MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            var local=new CancellationTokenSource();
            job=local;
            Left.Root.IsEnabled=Right.Root.IsEnabled=browse.IsEnabled=format.IsEnabled=false;
            reveal.Visibility=Visibility.Collapsed;
            action.Text="取消";
            progress.Visibility=Visibility.Visible;
            progress.IsIndeterminate=Left.File.Video.Duration<=0;
            progress.Value=0;
            Status("正在合併…",false);
            try {
                await Task.Run(()=>Engine.Merge(Left.File,Right.File,path,replace,local.Token,fraction=>{
                    Win.Dispatcher.BeginInvoke(new Action(()=>{
                        if(job!=local || local.IsCancellationRequested) return;
                        progress.Value=fraction*100;
                        Status("正在合併　"+fraction.ToString("0%"),false);
                    }));
                }));
                completed=path;
                reveal.Visibility=Visibility.Visible;
                Status("合併完成，已儲存影片。",false);
                status.Foreground=Ui.Color("#087D72");
            } catch(OperationCanceledException) { Status("已取消合併。",false); }
            catch(Exception ex) { Status("合併失敗，請檢查檔案與儲存位置。",true); Alert("無法完成合併。\n\n"+ex.Message); }
            finally {
                job=null;
                local.Dispose();
                progress.Visibility=Visibility.Collapsed;
                action.Text="合併";
                go.IsEnabled=Left.Root.IsEnabled=Right.Root.IsEnabled=browse.IsEnabled=format.IsEnabled=true;
                if(closeAfter) Win.Close();
            }
        }
    }
}
