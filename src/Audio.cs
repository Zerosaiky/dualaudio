using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Diagnostics;

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IClient {
    void Initialize(int shareMode, uint flags, long duration, long periodicity, IntPtr format, IntPtr session);
    void GetBufferSize(out uint frames);
    void GetStreamLatency(out long latency);
    void GetCurrentPadding(out uint frames);
    void IsFormatSupported();
    void GetMixFormat(out IntPtr format);
    void GetDevicePeriod(out long normal,out long min);
    void Start(); void Stop(); void Reset(); void SetEventHandle(IntPtr e);
    void GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)]out object service);
}
[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ICapture {
    void GetBuffer(out IntPtr data,out uint frames,out uint flags,IntPtr pos,IntPtr time);
    void ReleaseBuffer(uint frames);
    void GetNextPacketSize(out uint frames);
}
[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IRender {
    void GetBuffer(uint frames,out IntPtr data);
    void ReleaseBuffer(uint frames,uint flags);
}

[StructLayout(LayoutKind.Sequential)]
struct AudioProperties { public int Size,Offload,Category,Options; }
[ComImport, Guid("726778CD-F60A-4eda-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IClient2 {
    void Initialize();void GetBufferSize();void GetStreamLatency();void GetCurrentPadding();
    void IsFormatSupported();void GetMixFormat();void GetDevicePeriod();void Start();void Stop();
    void Reset();void SetEventHandle();void GetService();void IsOffloadCapable();
    void SetClientProperties(ref AudioProperties properties);
}
class Audio : IDisposable {
    public bool PostVolume {get;private set;}
    IClient input,output;
    ICapture capture;
    IRender render;
    uint capacity;
    bool started;

    static T Service<T>(IClient client) {
        Guid iid=typeof(T).GUID; object obj;
        client.GetService(ref iid,out obj);
        return (T)obj;
    }
    int channels,rate;
    public string Format {get; private set;}
    static IClient Connect(IDevices devices,string id) {
        IDevice d; devices.GetDevice(id,out d);
        try {
            int state; d.GetState(out state);
            if(state!=1) throw new InvalidOperationException("Устройство отключено");
            return Devices.Open<IClient>(d);
        } finally {Marshal.ReleaseComObject(d);}
    }
    public void Start(IDevices devices,string source,string target,bool follow) {
        if(string.Equals(source,target,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Выберите разные устройства");
        input=Connect(devices,source);
        output=Connect(devices,target);
        IntPtr fmt=IntPtr.Zero,other=IntPtr.Zero;
        try {
            input.GetMixFormat(out fmt);
            output.GetMixFormat(out other);
            int tag=(ushort)Marshal.ReadInt16(fmt);
            channels=Marshal.ReadInt16(fmt,2);
            rate=Marshal.ReadInt32(fmt,4);
            int targetRate=Marshal.ReadInt32(other,4);
            if(channels<1 || rate<1 || Marshal.ReadInt16(fmt,14)!=32 ||
                !(tag==3 || (tag==65534 && Marshal.ReadInt32(fmt,24)==3)))
                throw new InvalidOperationException("Windows не поддерживает этот формат источника");
            Format=(rate/1000.0).ToString("0.###")+" → "+(targetRate/1000.0).ToString("0.###")+" кГц";
            if(follow) {
                try {
                    // AUDCLNT_STREAMOPTIONS_POST_VOLUME_LOOPBACK. Some drivers only expose the default tap.
                    var props=new AudioProperties{Size=16,Options=8};
                    ((IClient2)input).SetClientProperties(ref props);
                    input.Initialize(0,0x20000u,1000000,0,fmt,IntPtr.Zero);
                    PostVolume=true;
                } catch(Exception ex) {
                    if(!(ex is COMException || ex is InvalidCastException || ex is ArgumentException))throw;
                    Marshal.ReleaseComObject(input);input=null;
                    input=Connect(devices,source);
                }
            }
            if(!PostVolume)input.Initialize(0,0x20000u,1000000,0,fmt,IntPtr.Zero);
            // Windows converts the source sample rate and channel layout on the render stream.
            output.Initialize(0,0x88000000u,1000000,0,fmt,IntPtr.Zero);
        } finally {
            Marshal.FreeCoTaskMem(fmt);
            Marshal.FreeCoTaskMem(other);
        }
        capture=Service<ICapture>(input);
        render=Service<IRender>(output);
        output.GetBufferSize(out capacity);
        input.Start();
    }
    sealed class Packet {
        public long Time;
        public uint Count;
        public float[] Samples=new float[0];
        public bool Silent;
    }
    readonly Queue<Packet> pending=new Queue<Packet>();
    readonly Stack<Packet> spare=new Stack<Packet>();
    readonly Stopwatch clock=Stopwatch.StartNew();
    long lastSound;
    public long ActiveFrames;
    float previousGain=-1;
    public void Pump(float gain) {
        uint next;
        capture.GetNextPacketSize(out next);
        for(int i=0;next>0 && i<24;i++) {
            var p=spare.Count==0?new Packet():spare.Pop();
            uint count,flags; IntPtr data;
            capture.GetBuffer(out data,out count,out flags,IntPtr.Zero,IntPtr.Zero);
            if(count==0) break;
            p.Time=clock.ElapsedMilliseconds;
            p.Count=count;
            p.Silent=true;
            try {
                if((flags&2)==0) {
                    int size=checked((int)count*channels);
                    if(p.Samples.Length<size)p.Samples=new float[size];
                    Marshal.Copy(data,p.Samples,0,size);
                    for(int j=0;j<size;j++) if(Math.Abs(p.Samples[j])>0.000001f) {p.Silent=false;break;}
                }
            } finally {capture.ReleaseBuffer(count);}
            pending.Enqueue(p);
            capture.GetNextPacketSize(out next);
        }
        long now=clock.ElapsedMilliseconds;

        while(pending.Count>0) {
            var p=pending.Peek();
            // Discard stale buffers after a long scheduling pause.
            if(now-p.Time<100 && (!p.Silent || (started && now-lastSound<1800))) {
                uint used;output.GetCurrentPadding(out used);
                if(used>=rate/20 || used+p.Count>capacity) break;
                bool silent=p.Silent || gain==0;
                if(!silent) Adjust(p.Samples,(int)p.Count,channels,previousGain,gain);
                previousGain=gain;
                IntPtr dest;
                render.GetBuffer(p.Count,out dest);
                if(!silent) Marshal.Copy(p.Samples,0,dest,(int)p.Count*channels);
                render.ReleaseBuffer(p.Count,silent?2u:0u);
                if(!p.Silent)lastSound=now;
                if(!silent)ActiveFrames+=p.Count;
                if(!started){output.Start();started=true;}
            }
            spare.Push(pending.Dequeue());
        }
        if(started && now-lastSound>=2000) {
            output.Stop();output.Reset();started=false;
        }
    }
    internal static void Adjust(float[] samples,int frames,int channels,float previous,float target) {
        if(previous<0)previous=target;
        if(target==1 && previous==1)return;
        for(int f=0;f<frames;f++){
            float v=previous+(target-previous)*(f+1)/frames;
            for(int c=0;c<channels;c++)samples[f*channels+c]*=v;
        }
    }
    public void Dispose() {
        if(input!=null) try {input.Stop();} catch(COMException) {}
        if(started) try {output.Stop();} catch(COMException) {}
        foreach(object o in new object[]{capture,render,input,output})
            if(o!=null) Marshal.ReleaseComObject(o);
    }
}
