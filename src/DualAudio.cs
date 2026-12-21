using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Threading;
using System.Runtime.InteropServices;
using Forms=System.Windows.Forms;
using Path=System.IO.Path;

#if DISTRIBUTION
[assembly:System.Reflection.AssemblyTitle("DualAudio")]
[assembly:System.Reflection.AssemblyProduct("DualAudio")]
[assembly:System.Reflection.AssemblyCompany("asurbeats")]
[assembly:System.Reflection.AssemblyDescription("Одновременный вывод звука на несколько устройств")]
[assembly:System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly:System.Reflection.AssemblyFileVersion("1.0.0.0")]
#endif

class DualAudio {
#if DISTRIBUTION
    static readonly EventWaitHandle exit=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\DualAudio.asurbeats.Exit");
    static readonly EventWaitHandle show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\DualAudio.asurbeats.Show");
    const string InstanceName=@"Local\DualAudio.asurbeats";
    readonly string file=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DualAudio","selection.txt");
#else
    static readonly EventWaitHandle exit=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\DualAudio.asurbeats.Dev.Exit");
    static readonly EventWaitHandle show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\DualAudio.asurbeats.Dev.Show");
    const string InstanceName=@"Local\DualAudio.asurbeats.Dev";
    readonly string file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"selection.txt");
#endif
    readonly Router router;
    internal Window window;
    internal ComboBox source;
    internal Button apply,stop,swap,refresh;
    internal class Row {
        public CheckBox Check;
        public Slider Gain;
        public CheckBox Manual;
        public TextBlock Level,Mode;
        public bool Sync;
        public TextBlock Status;
        public Grid Controls;
        public Border Card;
    }
    internal readonly Dictionary<string,Row> rows=new Dictionary<string,Row>();
    internal readonly Dictionary<string,Mix> mixes=new Dictionary<string,Mix>();
    readonly HashSet<string> chosen=new HashSet<string>();
    HashSet<string> saved=new HashSet<string>();
    string savedSource;
    readonly StackPanel panel;
    TextBlock state,hint,count;
    Ellipse dot;
    List<Endpoint> devices=new List<Endpoint>();
    Forms.NotifyIcon tray;
    Forms.ToolStripItem trayStop;
    DispatcherTimer timer;
    bool updating,closing,saveFailed,scanFailed;
    int tick,saveTicks,preview=-1;
    string previewId;
    DateTime nextPreview;
    readonly Brush accent,highlight;
    static readonly Brush edge=new SolidColorBrush(Color.FromRgb(49,60,78));
    bool showingAbout;
    T Find<T>(string name) where T:class {return (T)window.FindName(name);}
    Endpoint From {get{return source.SelectedItem as Endpoint;}}
    internal DualAudio(Router engine) {
        router=engine;
        using(var stream=typeof(DualAudio).Assembly.GetManifestResourceStream("Main.xaml"))
            window=(Window)XamlReader.Load(stream);
        accent=(Brush)window.Resources["Accent"];
        highlight=(Brush)window.Resources["SelectionEdge"];
        Find<Button>("AboutButton").Click+=delegate{ShowPage(!showingAbout);};
        window.PreviewKeyDown+=(sender,e)=>{
            if(showingAbout && e.Key==System.Windows.Input.Key.Escape){
                ShowPage(false);
                Find<Button>("AboutButton").Focus();
                e.Handled=true;
            }
        };
        var link=Find<System.Windows.Documents.Hyperlink>("Channel");
        link.RequestNavigate+=(sender,e)=>{
            e.Handled=true;
            if(e.Uri.AbsoluteUri!="https://t.me/asurbeats")return;
            try {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});
                Find<TextBlock>("LinkError").Visibility=Visibility.Collapsed;
            } catch(System.ComponentModel.Win32Exception) {
                Find<TextBlock>("LinkError").Visibility=Visibility.Visible;
                Find<TextBlock>("LinkError").Text="Не удалось открыть браузер. Адрес канала — https://t.me/asurbeats";
            }
        };
        source=Find<ComboBox>("SourceBox");
        apply=Find<Button>("Apply");stop=Find<Button>("Stop");swap=Find<Button>("Swap");refresh=Find<Button>("Refresh");
        state=Find<TextBlock>("State");count=Find<TextBlock>("Count");hint=Find<TextBlock>("Hint");dot=Find<Ellipse>("Dot");
        panel=Find<StackPanel>("Rows");
        Find<ScrollViewer>("ListScroll").MaxHeight=Math.Max(90,Math.Min(345,SystemParameters.WorkArea.Height-451));
        source.SelectionChanged+=delegate{
            if(updating || From==null)return;
            chosen.Remove(From.Id);BuildRows();
        };
        swap.Click+=delegate{
            if(From==null || chosen.Count!=1)return;
            var dest=devices.FirstOrDefault(d=>chosen.Contains(d.Id));
            if(dest==null)return;
            chosen.Clear();chosen.Add(From.Id);source.SelectedItem=dest;
        };
        apply.Click+=delegate{Start();};stop.Click+=delegate{Stop();};refresh.Click+=delegate{Scan(true);};
        bool auto=Load();
        Scan(true);
        if(auto && From!=null && From.Id==savedSource && chosen.Count>0)Start();
    }
    void ShowPage(bool about) {
        showingAbout=about;
        var button=Find<Button>("AboutButton");
        string title=about?"Вернуться к настройкам звука (Esc)":"О программе";
        button.ToolTip=title;
        System.Windows.Automation.AutomationProperties.SetName(button,title);
        Find<Grid>("InfoIcon").Visibility=about?Visibility.Collapsed:Visibility.Visible;
        Find<System.Windows.Shapes.Path>("CloseIcon").Visibility=about?Visibility.Visible:Visibility.Collapsed;
        Find<StackPanel>("AudioPage").Visibility=about?Visibility.Collapsed:Visibility.Visible;
        Find<StackPanel>("AboutPage").Visibility=about?Visibility.Visible:Visibility.Collapsed;
        apply.IsDefault=!about;
    }
    void Remember(string id,string name,int volume,bool manual,bool check,bool scaled=false) {
        mixes[id]=new Mix(new Endpoint{Id=id,Name=name,Offline=true}){
            Volume=Math.Max(-1,Math.Min(100,volume)),Manual=manual,IncludesMaster=scaled};
        if(check && id!=savedSource)chosen.Add(id);
    }
    bool Load() {
        string[] lines=new string[0];
        try { if(File.Exists(file)) lines=File.ReadAllLines(file); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        bool auto=false;
        if(lines.Length>=2 && (lines[0]=="DualAudio 2" || lines[0]=="DualAudio 3")) {
            string[] header=lines[1].Split('\t');
            if(header.Length!=2)return false;
            savedSource=header[0];auto=header[1]=="on";
            foreach(string line in lines.Skip(2)){
                string[] fields=line.Split('\t');int gain;
                if(fields.Length<5 || !int.TryParse(fields[2],out gain))continue;
                if(lines[0]=="DualAudio 2")
                    Remember(fields[0],fields[1],gain==100?-1:gain,gain==0,fields[4]=="yes");
                else Remember(fields[0],fields[1],gain,fields[3]=="manual",fields[4]=="yes",fields.Length>5 && fields[5]=="post");
            }
        } else if(lines.Length==5 && lines[0]!=lines[2]) {
            savedSource=lines[0];auto=lines[4]=="on";
            Remember(lines[0],lines[1],-1,false,false);Remember(lines[2],lines[3],-1,false,true);
        }
        saved=new HashSet<string>(chosen);
        return auto;
    }
    internal void Save() {
        saveTicks=0;
        if(savedSource==null)return;
        var lines=new List<string>{"DualAudio 3",savedSource+"\t"+(router.Running?"on":"off")};
        foreach(var m in mixes.Values) {
            var d=m.Device;
            string name=d.Name.Replace('\t',' ').Replace('\n',' ').Replace('\r',' ');
            lines.Add(string.Join("\t",d.Id,name,m.Volume.ToString(),m.Manual?"manual":"auto",saved.Contains(d.Id)?"yes":"no",m.IncludesMaster?"post":"detect"));
        }
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllLines(file,lines);

            saveFailed=false;
        } catch(IOException) {saveFailed=true;} catch(UnauthorizedAccessException) {saveFailed=true;}
    }
    void Scan(bool force) {
        if(!force && (source.IsDropDownOpen || panel.IsMouseCaptureWithin)) return;
        string from=From==null?savedSource:From.Id;
        List<Endpoint> found;
        try {found=Devices.List();scanFailed=false;}
        catch(COMException) {scanFailed=true; Update();return;}
        foreach(var m in mixes.Values) {
            var old=m.Device;
            if((old.Id==from || chosen.Contains(old.Id) || router.Active.ContainsKey(old.Id)) && !found.Any(d=>d.Id==old.Id))
                found.Add(new Endpoint{Id=old.Id,Name=old.Name,Offline=true});
        }
        if(!force && found.Select(d=>d.Id+d).SequenceEqual(devices.Select(d=>d.Id+d))) return;
        updating=true;
        devices=found;
        foreach(var d in devices) {
            Mix m;
            if(mixes.TryGetValue(d.Id,out m))m.Device=d;
            else mixes[d.Id]=new Mix(d);
        }
        source.ItemsSource=devices;
        source.SelectedItem=from==null?devices.FirstOrDefault(d=>!d.Offline):devices.Find(d=>d.Id==from);
        if(From!=null)chosen.Remove(From.Id);
        updating=false;BuildRows();
    }
    void BuildRows(){
        panel.Children.Clear();rows.Clear();
        var template=(DataTemplate)window.Resources["OutputRow"];
        foreach(var d in devices.Where(x=>From==null || x.Id!=From.Id).OrderByDescending(x=>chosen.Contains(x.Id))){
            var m=mixes[d.Id];
            var card=(Border)template.LoadContent();
            var row=new Row{Card=card,Check=(CheckBox)card.FindName("Choose"),Gain=(Slider)card.FindName("Gain"),
                Manual=(CheckBox)card.FindName("Manual"),Level=(TextBlock)card.FindName("GainValue"),Mode=(TextBlock)card.FindName("Mode"),Status=(TextBlock)card.FindName("Status"),Controls=(Grid)card.FindName("Controls")};
            rows.Add(d.Id,row);
            ((TextBlock)card.FindName("Title")).Text=d.Name;
            row.Check.ToolTip=d.Name;
            row.Check.IsChecked=chosen.Contains(d.Id);
            row.Check.Checked+=delegate{chosen.Add(d.Id);Update();};
            row.Check.Unchecked+=delegate{chosen.Remove(d.Id);Update();};
            row.Manual.IsChecked=m.Manual;
            row.Manual.Checked+=delegate{
                if(m.Volume<0)m.Volume=preview>=0?preview:0;
                m.Manual=true;saveTicks=2;Update();
            };
            row.Manual.Unchecked+=delegate{m.Manual=false;saveTicks=2;Update();};
            row.Gain.ValueChanged+=delegate{
                if(row.Sync || !m.Manual)return;
                m.Volume=(int)Math.Round(row.Gain.Value);row.Level.Text=m.Volume+" %";saveTicks=2;
            };
            System.Windows.Automation.AutomationProperties.SetName(row.Check,d.Name);
            System.Windows.Automation.AutomationProperties.SetName(row.Gain,"Громкость "+d.Name);
            System.Windows.Automation.AutomationProperties.SetName(row.Manual,"Громкость вручную для "+d.Name);
            row.Gain.ToolTip="Громкость копии звука на этом устройстве";
            panel.Children.Add(card);
        }
        Update();
    }
    void Start() {
        if(From==null || chosen.Count==0 || chosen.Contains(From.Id))return;
        savedSource=From.Id;saved=new HashSet<string>(chosen);
        router.Set(mixes[From.Id],chosen.Select(id=>mixes[id]));
        Save();Update();
    }
    void Stop() {
        router.Set(null,new Mix[0]);Save();Update();
    }
    void ReadPreview() {
        if(From==null || From.Offline) {preview=-1;previewId=null;return;}
        if(router.Running && From.Id==router.Source.Id) {
            var o=router.Active.Values.FirstOrDefault(x=>x.Master>=0);
            if(o!=null){preview=o.Master;previewId=From.Id;return;}
        }
        if(!window.IsVisible && previewId==From.Id)return;
        if(previewId==From.Id && DateTime.UtcNow<nextPreview)return;
        previewId=From.Id;nextPreview=DateTime.UtcNow.AddMilliseconds(500);
        try {using(var reader=new SourceLevel(From.Id))preview=reader.Read();}
        catch(COMException){preview=-1;}
    }
    internal void Update() {
        if(updating)return;
        ReadPreview();router.Report();
        bool running=router.Running;
        bool same=running && From!=null && From.Id==router.Source.Id && chosen.SetEquals(router.Active.Keys);
        int ready=router.Active.Values.Count(o=>o.Format!="" && o.Error=="");
        bool playing=router.Active.Values.Any(o=>o.State=="Идёт звук" && !o.Silent);
        string label=!running?"Остановлено":ready==0?"Ожидание":playing?"Идёт звук":"Включено";
        if(running)label+="  ·  "+ready+" из "+router.Active.Count;
        state.Text=label;
        dot.Fill=!running?Brushes.SlateGray:ready<router.Active.Count?Brushes.Orange:accent;
        stop.IsEnabled=running;
        swap.IsEnabled=From!=null && chosen.Count==1;
        apply.IsEnabled=From!=null && chosen.Count!=0 && !same;
        apply.Content=running?"Применить изменения":"Включить дублирование";
        count.Text="Выбрано "+chosen.Count;
        foreach(var pair in rows){
            var row=pair.Value;
            var m=mixes[pair.Key];
            var d=m.Device;
            bool check=chosen.Contains(pair.Key);
            row.Sync=true;
            int value=m.Manual?m.Volume:preview;
            row.Mode.Text=m.Manual?"Громкость":"Как у источника";
            row.Gain.IsEnabled=m.Manual;
            row.Gain.Opacity=m.Manual?1:.45;
            row.Gain.Value=Math.Max(0,value);
            row.Level.Text=value<0?"—":value+" %";
            row.Sync=false;
            row.Controls.Visibility=check?Visibility.Visible:Visibility.Collapsed;
            row.Card.BorderBrush=check?highlight:edge;
            Output o;
            bool active=router.Active.TryGetValue(pair.Key,out o);
            row.Status.Foreground=active && o.Error==""?accent:Brushes.LightSlateGray;
            row.Status.Text=d.Offline?"Отключено":active?(o.Error!=""?"Ожидание":o.Silent?"Без звука":
                !check?"Ещё включено":o.Format==""?o.State:o.State=="Идёт звук"?"Идёт звук":o.Format):check?"Выбрано":"";
            row.Status.ToolTip=active?(o.Error!=""?o.Error:o.Format):null;
        }
        if(scanFailed)hint.Text="Не удалось получить список устройств. Нажмите кнопку обновления.";
        else if(saveFailed)hint.Text="Не удалось сохранить выбор. Проверьте доступ к папке DualAudio.";
        else if(running && !same)hint.Text=chosen.Count==0?"Чтобы отключить все выходы, нажмите «Остановить».":"Нажмите «Применить изменения», чтобы переключить звук на выбранные устройства.";
        else if(From==null || rows.Count==0)hint.Text="Подключите ещё одно устройство воспроизведения. Список обновится автоматически.";
        else if(chosen.Count==0)hint.Text="Отметьте один или несколько выходов для дублирования звука.";
        else if(From.Offline || chosen.Any(id=>mixes[id].Device.Offline))hint.Text=running?"Ждём подключения выбранных устройств. Звук на них возобновится автоматически.":"Подключите выбранные устройства или выберите другие выходы.";
        else if(running && router.Active.Values.Any(o=>o.Error!=""))hint.Text="Повторяем подключение. Наведите курсор на статус выхода, чтобы увидеть причину.";
        else if(!From.Default)hint.Text="В Windows выбран другой выход. Направьте звук приложения на выбранный источник.";
        else hint.Text="Громкость следует за источником. Чтобы настроить отдельный выход, отметьте «Вручную».";
        if(tray!=null) {
            trayStop.Enabled=running;
            string title="DualAudio • "+label;
            if(tray.Text!=title)tray.Text=title;
        }
    }
    void Show() {
        window.Show();window.WindowState=WindowState.Normal;window.Activate();
    }
    void Quit() {closing=true;window.Close();}
    void Run() {
        using(var icon=System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath))
        using(var menu=new Forms.ContextMenuStrip())
        using(tray=new Forms.NotifyIcon()) {
            menu.Items.Add("Открыть DualAudio",null,delegate{Show();});
            trayStop=menu.Items.Add("Остановить дублирование",null,delegate{Stop();});
            menu.Items.Add("Выход",null,delegate{Quit();});
            tray.Icon=icon;tray.ContextMenuStrip=menu;
            tray.MouseClick+=(s,e)=>{if(e.Button==Forms.MouseButtons.Left)Show();};
            tray.Visible=true;
            window.Closing+=(s,e)=>{if(!closing){e.Cancel=true;window.Hide();if(showingAbout)ShowPage(false);}};
            var app=new Application();
            app.SessionEnding+=delegate{closing=true;};
            timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(300)};
            timer.Tick+=delegate{
                if(exit.WaitOne(0)){Quit();return;}
                if(show.WaitOne(0)) Show();
                if(saveTicks>0 && --saveTicks==0) Save();
                if(++tick%10==0 && window.IsVisible) Scan(false);
                Update();
            };
            timer.Start();Update();app.Run(window);
            timer.Stop();if(saveTicks>0)Save();tray.Visible=false;
        }
    }
    [STAThread] static void Main(string[] args) {
        if(args.Length==1 && args[0]=="--stop") {exit.Set();return;}
        bool first;
        using(Mutex mutex=new Mutex(true,InstanceName,out first)) {
            if(!first){show.Set();return;}
            exit.Reset();
            using(var router=new Router()) new DualAudio(router).Run();
        }
    }
}

