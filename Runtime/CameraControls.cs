using System;
using System.Collections.Generic;

namespace Vurst.Camera
{
    /// <summary>Driver-reported absolute controls. Units and ranges belong to the device.</summary>
    public enum CameraControlKind
    {
        Exposure, Focus, Zoom, WhiteBalance, Brightness, Contrast, Hue, Saturation, Sharpness,
        Gamma, Gain, BacklightCompensation, Pan, Tilt, Roll, Iris
    }
    public enum CameraControlMode { Manual=2, Auto=1 }

    /// <summary>Immutable, last confirmed device readback. A supported control may expose manual, auto, or both modes.</summary>
    public readonly struct CameraControlInfo
    {
        public CameraControlKind Kind {get;}
        public int Minimum {get;}
        public int Maximum {get;}
        public int Step {get;}
        public int DefaultValue {get;}
        public int Value {get;}
        public CameraControlMode Mode {get;}
        public bool SupportsAuto {get;}
        public bool SupportsManual {get;}

        public CameraControlInfo(CameraControlKind kind,int minimum,int maximum,int step,int defaultValue,int value,
            CameraControlMode mode,bool supportsAuto,bool supportsManual)
        {
            if(!Enum.IsDefined(typeof(CameraControlKind),kind)||minimum>maximum||step<=0||
                defaultValue<minimum||defaultValue>maximum||value<minimum||value>maximum||
                (mode!=CameraControlMode.Auto&&mode!=CameraControlMode.Manual)||
                (mode==CameraControlMode.Manual&&!supportsManual)||(mode==CameraControlMode.Auto&&!supportsAuto))
                throw new ArgumentException("Invalid camera control range or mode.");
            Kind=kind;Minimum=minimum;Maximum=maximum;Step=step;DefaultValue=defaultValue;Value=value;
            Mode=mode;SupportsAuto=supportsAuto;SupportsManual=supportsManual;
        }
        internal bool TryNormalize(int requested,CameraControlMode mode,out int value)
        {
            value=0;
            if(mode==CameraControlMode.Auto&&SupportsAuto){value=DefaultValue;return true;}
            if(mode!=CameraControlMode.Manual||!SupportsManual||requested<Minimum||requested>Maximum)return false;
            // Round to the device step without overflow or inventing an endpoint.
            long units=((long)requested-Minimum+Step/2L)/Step;
            units=Math.Min(units,((long)Maximum-Minimum)/Step);
            value=(int)(Minimum+units*Step);return true;
        }
        internal CameraControlInfo Readback(int value,CameraControlMode mode)=>
            new CameraControlInfo(Kind,Minimum,Maximum,Step,DefaultValue,value,mode,SupportsAuto,SupportsManual);
    }

    public interface ICameraControlProvider
    {
        IReadOnlyList<CameraControlInfo> Controls {get;}
        string ControlStatus {get;}
        /// <summary>Queue an explicit request. True only means accepted; poll Controls for actual device readback.</summary>
        bool TrySetControl(CameraControlKind kind,int value,CameraControlMode mode);
    }

    internal interface ICameraControlBackend : IDisposable
    {
        bool TryDiscover(CameraControlKind kind,out CameraControlInfo control);
        bool TrySet(CameraControlInfo control,int value,CameraControlMode mode,out CameraControlInfo readback);
    }

    /// <summary>One worker owns device I/O. The main thread sees a read-only snapshot and a bounded per-control mailbox.</summary>
    internal sealed class CameraControlMailbox
    {
        readonly object _gate=new object();
        readonly Dictionary<CameraControlKind,CameraControlInfo> _found=new Dictionary<CameraControlKind,CameraControlInfo>();
        readonly Dictionary<CameraControlKind,Request> _queued=new Dictionary<CameraControlKind,Request>();
        static readonly CameraControlKind[] Kinds=(CameraControlKind[])Enum.GetValues(typeof(CameraControlKind));
        IReadOnlyList<CameraControlInfo> _snapshot=Array.Empty<CameraControlInfo>();
        bool _active,_discovered;
        int _next;
        string _status="Camera controls unavailable";
        readonly struct Request
        {
            internal readonly int Value;internal readonly CameraControlMode Mode;
            internal Request(int value,CameraControlMode mode){Value=value;Mode=mode;}
        }
        internal IReadOnlyList<CameraControlInfo> Controls {get{lock(_gate)return _snapshot;}}
        internal string Status {get{lock(_gate)return _status;}}
        internal void Start(){lock(_gate){_active=true;_discovered=false;_next=0;_queued.Clear();_found.Clear();_snapshot=Array.Empty<CameraControlInfo>();_status="Detecting camera controls";}}
        internal void Stop(){lock(_gate){_active=false;_queued.Clear();_found.Clear();_snapshot=Array.Empty<CameraControlInfo>();_status="Camera controls unavailable";}}
        internal bool TrySet(CameraControlKind kind,int value,CameraControlMode mode)
        {
            lock(_gate)
            {
                if(!_active||!_discovered||!_found.TryGetValue(kind,out var control)||!control.TryNormalize(value,mode,out int normalized))return false;
                _queued[kind]=new Request(normalized,mode);_status="Camera control pending";return true;
            }
        }
        // Called between frames, not while holding the UI-facing gate and never on the UI thread.
        // Discover at most one property per iteration to avoid delaying the first frame by every native query.
        internal bool Step(ICameraControlBackend backend)
        {
            CameraControlKind kind;
            CameraControlInfo control=default;
            Request request=default;
            bool discover;
            lock(_gate)
            {
                if(!_active)return false;
                discover=!_discovered;
                if(discover)kind=Kinds[_next];
                else
                {
                    if(_queued.Count==0)return false;
                    using(var items=_queued.GetEnumerator()){items.MoveNext();kind=items.Current.Key;request=items.Current.Value;}
                    _queued.Remove(kind);
                    if(!_found.TryGetValue(kind,out control))return false;
                }
            }
            bool ok=false;CameraControlInfo result=default;
            try
            {
                if(backend!=null)ok=discover?backend.TryDiscover(kind,out result):
                    backend.TrySet(control,request.Value,request.Mode,out result);
            }
            catch(Exception) { } // Optional controls must never terminate capture.
            lock(_gate)
            {
                if(!_active)return !discover;
                if(discover)
                {
                    if(ok&&result.Kind==kind)_found[kind]=result;
                    _next++;
                    if(_next==Kinds.Length)
                    {
                        _discovered=true;Publish();
                        _status=_snapshot.Count>0?"Camera controls available":"Camera controls unavailable";
                    }
                }
                else
                {
                    // Failed writes are not reflected as successful. Readback is the only value published.
                    if(ok&&result.Kind==kind){_found[kind]=result;Publish();}
                    bool matched=ok&&result.Kind==kind&&result.Mode==request.Mode&&
                        (request.Mode==CameraControlMode.Auto||result.Value==request.Value);
                    _status=_queued.Count>0?"Camera control pending":matched?"Camera control applied":
                        ok?"Camera control readback differs":"Camera control rejected or readback unavailable";
                }
            }
            return !discover; // even failed readback may follow a successful device write
        }
        void Publish()
        {
            var list=new List<CameraControlInfo>(_found.Count);
            foreach(var kind in Kinds)if(_found.TryGetValue(kind,out var info))list.Add(info);
            _snapshot=list.AsReadOnly();
        }
    }
}
