using System;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;

class Mix {
    public Endpoint Device;
    public volatile int Volume=-1;
    public volatile bool Manual;
    public bool IncludesMaster;
    public float Gain(int sourceLevel,bool alreadyScaled) {
        if(sourceLevel<=0)return 0;
        if(Manual && Volume>=0)return Volume/100f;
        return alreadyScaled?1f:sourceLevel/100f;
    }
    public Mix(Endpoint device){Device=device;}
}
class Output : IDisposable {
    public readonly Mix Mix;
    public readonly Mix Source;
    public volatile int Master=-1;
    public bool Silent {get{return Master==0 || (Mix.Manual && Mix.Volume==0);}}
    public volatile string State="Подключение",Format="",Error="";
    public volatile bool Received;
    readonly ManualResetEvent stop=new ManualResetEvent(false);
    readonly Thread worker;
    public Output(Mix from,Mix mix) {
        Source=from;Mix=mix;
        worker=new Thread(Run){IsBackground=true};
        worker.Start();
    }
    void Run() {
        while(!stop.WaitOne(0)) {
            IDevices devices=null;
            try {
                devices=(IDevices)new Enumerator();
                bool manual=Mix.Manual;
                using(var link=new Audio())
                using(var level=new SourceLevel(Source.Device.Id)) {
                    link.Start(devices,Source.Device.Id,Mix.Device.Id,!manual && !Source.IncludesMaster);
                    Master=level.Read();
                    var poll=Stopwatch.StartNew();
                    Error=""; Format=link.Format; State="Включено";
                    var clock=Stopwatch.StartNew();
                    long last=0;
                    while(!stop.WaitOne(0) && manual==Mix.Manual) {
                        if(poll.ElapsedMilliseconds>=55) {Master=level.Read();poll.Restart();}
                        link.Pump(Mix.Gain(Master,link.PostVolume || Source.IncludesMaster));
                        if(clock.ElapsedMilliseconds>=350) {
                            if(link.ActiveFrames>0)Received=true;
                            State=link.ActiveFrames>last?"Идёт звук":"Включено";
                            last=link.ActiveFrames;clock.Restart();
                        }
                        stop.WaitOne(3);
                    }
                }
            } catch(Exception ex) {
                Error=ex is InvalidOperationException?ex.Message:
                    "Нет доступа к аудиовыходу (0x"+ex.HResult.ToString("X8")+"). Повторяем подключение.";
                State="Ожидание";Format="";Received=false;Master=-1;
                stop.WaitOne(2000);
            } finally { if(devices!=null) Marshal.ReleaseComObject(devices); }
        }
    }
    public void Dispose() {
        stop.Set();
        if(worker.Join(1500))stop.Dispose();
    }
}
class Router : IDisposable {
    public readonly Dictionary<string,Output> Active=new Dictionary<string,Output>();
    public Endpoint Source;
    public bool Running {get{return Active.Count!=0;}}
#if !DISTRIBUTION
    string last;
#endif
    public void Set(Mix source,IEnumerable<Mix> outputs) {
        Endpoint from=source==null?null:source.Device;
        var want=outputs.Where(m=>from!=null && m.Device.Id!=from.Id).ToDictionary(m=>m.Device.Id);
        foreach(var id in Active.Keys.ToList()) {
            if(!want.ContainsKey(id) || Source.Id!=from.Id){
                Active[id].Dispose();Active.Remove(id);
            }
        }
        Source=from;
        foreach(var item in want) if(!Active.ContainsKey(item.Key))
            Active.Add(item.Key,new Output(source,item.Value));
        Report();
    }
    public void Report() {
#if !DISTRIBUTION
        string summary=Running?Source.Name+" → "+string.Join(" | ",Active.Values.Select(o=>
            o.Mix.Device.Name+" "+o.Format+" "+(o.Error!=""?o.Error:o.Silent?"Без звука":o.Received?"Сигнал получен":o.State))):"Остановлено";
        if(last==summary)return;
        last=summary;
        try { File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"status.txt"),DateTime.Now.ToString("s")+" "+summary); }
        catch(IOException) {} catch(UnauthorizedAccessException) {}
#endif
    }
    public void Dispose() { Set(null,new Mix[0]); }
}
