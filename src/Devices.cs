using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class Enumerator {}
[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDevices {
    void EnumAudioEndpoints(int flow,int state,out IEndpoints endpoints);
    void GetDefaultAudioEndpoint(int flow,int role,out IDevice device);
    void GetDevice([MarshalAs(UnmanagedType.LPWStr)]string id,out IDevice device);
}
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IEndpoints {
    void Count(out uint count);
    void Item(uint index,out IDevice device);
}
[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IDevice {
    void Activate(ref Guid iid,int ctx,IntPtr args,[MarshalAs(UnmanagedType.IUnknown)]out object obj);
    void OpenPropertyStore(int mode,out IProperties properties);
    void GetId([MarshalAs(UnmanagedType.LPWStr)]out string id);
    void GetState(out int state);
}
[StructLayout(LayoutKind.Sequential)] struct Key { public Guid fmt; public uint id; }
[StructLayout(LayoutKind.Explicit, Size=24)] struct Value {
    [FieldOffset(0)] public ushort type;
    [FieldOffset(8)] public IntPtr ptr;
}
[ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IProperties {
    void Count(); void At(); void GetValue(ref Key key,out Value value);
}
public class Endpoint {
    public string Id,Name;
    public bool Default,Offline;
    public override string ToString() {
        return Name+(Offline?"  ·  отключено":Default?"  ·  по умолчанию":"");
    }
}
public static class Devices {
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref Value value);
    internal static T Open<T>(IDevice d) {
        Guid iid=typeof(T).GUID; object o;
        d.Activate(ref iid,23,IntPtr.Zero,out o);
        return (T)o;
    }
    static string Name(IDevice d) {
        IProperties props; d.OpenPropertyStore(0,out props);
        try {
            Key key=new Key{fmt=new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),id=14};
            Value v; props.GetValue(ref key,out v);
            try {return v.type==31?Marshal.PtrToStringUni(v.ptr):null;}
            finally {PropVariantClear(ref v);}
        } finally {Marshal.ReleaseComObject(props);}
    }
    public static List<Endpoint> List() {
        var list=new List<Endpoint>();
        IDevices e=(IDevices)new Enumerator();
        IEndpoints all=null;
        try {
            string primary=null;
            try {
                IDevice d; e.GetDefaultAudioEndpoint(0,1,out d);
                try {d.GetId(out primary);} finally {Marshal.ReleaseComObject(d);}
            } catch(COMException) {}
            e.EnumAudioEndpoints(0,1,out all);
            uint n; all.Count(out n);
            for(uint i=0;i<n;i++) {
                IDevice d=null;
                try {
                    all.Item(i,out d);
                    string id; d.GetId(out id);
                    list.Add(new Endpoint{Id=id.ToLowerInvariant(),Name=Name(d)??id,Default=string.Equals(id,primary,StringComparison.OrdinalIgnoreCase)});
                } catch(COMException) {} finally {if(d!=null) Marshal.ReleaseComObject(d);}
            }
        } finally {
            if(all!=null) Marshal.ReleaseComObject(all);
            Marshal.ReleaseComObject(e);
        }
        list.Sort((a,b)=>a.Default!=b.Default?b.Default.CompareTo(a.Default):string.Compare(a.Name,b.Name));
        return list;
    }
}


[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IEndpointVolume {
    void Register(); void Unregister(); void Channels(); void SetDb(); void SetLevel();
    void GetMasterVolumeLevel(out float db);
    void GetMasterVolumeLevelScalar(out float level);
    void SetChannelDb(); void SetChannelLevel(); void ChannelDb(); void ChannelLevel(); void SetMute();
    void GetMute(out int muted);
}
public sealed class SourceLevel : IDisposable {
    IEndpointVolume volume;
    public SourceLevel(string id) {
        IDevices devices=(IDevices)new Enumerator();
        try {
            IDevice d; devices.GetDevice(id,out d);
            try {volume=Devices.Open<IEndpointVolume>(d);}
            finally {Marshal.ReleaseComObject(d);}
        } finally {Marshal.ReleaseComObject(devices);}
    }
    public int Read() {
        int mute;float value;
        volume.GetMute(out mute);
        if(mute!=0)return 0;
        volume.GetMasterVolumeLevelScalar(out value);
        return Math.Max(0,Math.Min(100,(int)Math.Round(value*100)));
    }
    public void Dispose() {
        if(volume!=null){Marshal.ReleaseComObject(volume);volume=null;}
    }
}
