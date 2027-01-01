using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Vurst.PluginSdk;

namespace Vurst.Camera
{
    public interface ICameraStatusProvider
    {
        string CameraStatus { get; }
        bool IsStopping { get; }
    }

    /// <summary>Prefer a single native Windows stream. Main-thread fallback is allowed only after
    /// native capture and shutdown have both ended. Duplicate names are never guessed.</summary>
    public sealed partial class PreferredCameraDriver : ICameraDriver, ICameraMetadataProvider, ICameraStatusProvider, ICameraControlProvider
    {
        readonly ICameraDriver _native,_fallback;
        readonly Dictionary<string,Route> _routes=new Dictionary<string,Route>(StringComparer.Ordinal);
        Route _selected;
        bool _requested,_nativeMode,_nativeCancelled,_received,_disposed;
        long _sequence=-1,_offset;
        bool _sequenceInitialized;
        Stopwatch _pendingTimer;
        const double StartTimeoutSeconds=8;
        sealed class Route
        {
            internal string Native, Legacy;
        }
        public PreferredCameraDriver(ICameraDriver native,ICameraDriver fallback)
        {
            _native=native??throw new ArgumentNullException(nameof(native));_fallback=fallback??throw new ArgumentNullException(nameof(fallback));
        }
        public bool IsRunning=>!_disposed&&_requested;
        bool NativeBusy=>WindowsMediaFoundationCameraDriver.AnyBusy||(_native is IAsyncCameraDriver a?a.Busy:_native.IsRunning);
        public bool IsStopping=>!IsRunning&&NativeBusy;
        public CameraIntrinsics? Intrinsics=>IsRunning&&_nativeMode&&!_nativeCancelled&&_native.IsRunning?
            (_native as ICameraMetadataProvider)?.Intrinsics:null;
        ICameraControlProvider ControlProvider=>IsRunning&&_nativeMode&&!_nativeCancelled&&_native.IsRunning?_native as ICameraControlProvider:null;
        public IReadOnlyList<CameraControlInfo> Controls=>ControlProvider?.Controls??Array.Empty<CameraControlInfo>();
        public string ControlStatus=>ControlProvider?.ControlStatus??"Camera controls unavailable";
        public bool TrySetControl(CameraControlKind kind,int value,CameraControlMode mode)=>ControlProvider?.TrySetControl(kind,value,mode)==true;
        public string CameraProviderName=>!IsRunning?"":_nativeMode?"Media Foundation":"Unity WebCamTexture";
        public string CameraStatus {get;private set;}="Camera off";
        public IReadOnlyList<CameraDevice> ListDevices()
        {
            EnsureAlive();
            var devices=new List<CameraDevice>();
            var native=_native.ListDevices();var legacy=_fallback.ListDevices();
            _routes.Clear();
            foreach(var n in native)
            {
                var id="mf:"+n.Id;
                if(_routes.ContainsKey(id))continue;
                var route=new Route{Native=n.Id};
                // WebCamTexture identifies by device name and cannot resolve ambiguous names.
                var matches=legacy.Where(l=>StringComparer.OrdinalIgnoreCase.Equals(l.DisplayName,n.DisplayName)).ToList();
                if(matches.Count==1&&native.Count(x=>StringComparer.OrdinalIgnoreCase.Equals(x.DisplayName,n.DisplayName))==1)
                    route.Legacy=matches[0].Id;
                _routes.Add(id,route);devices.Add(new CameraDevice(id,n.DisplayName));
            }
            foreach(var l in legacy)
            {
                if(native.Any(n=>StringComparer.OrdinalIgnoreCase.Equals(n.DisplayName,l.DisplayName)))continue;
                string id="unity:"+l.Id;
                if(_routes.ContainsKey(id))continue;
                _routes.Add(id,new Route{Legacy=l.Id});devices.Add(new CameraDevice(id,l.DisplayName));
            }
            return devices;
        }
        public bool TryStart(string deviceId)
        {
            EnsureAlive();
            if(IsRunning)return true;
            if(NativeBusy){CameraStatus="Native camera is stopping";return false;}
            if(!_routes.TryGetValue(deviceId,out var route))
            {
                ListDevices();
                if(!_routes.TryGetValue(deviceId,out route))return false;
            }
            _selected=route;_requested=true;_nativeCancelled=false;_received=false;_sequenceInitialized=false;
            _nativeMode=route.Native!=null;
            if(_nativeMode)
            {
                bool accepted;
                try{accepted=_native.TryStart(route.Native);}catch(Exception){accepted=false;}
                if(accepted){_pendingTimer=Stopwatch.StartNew();CameraStatus="Starting Media Foundation";return true;}
                // A false start can still have an in-flight shutdown; keep pending until idle.
                _native.Stop();
                if(NativeBusy){_nativeCancelled=true;CameraStatus="Waiting for native shutdown";return true;}
                _nativeMode=false;
            }
            return StartFallback();
        }
        bool StartFallback()
        {
            if(NativeBusy)return false;
            _nativeMode=false;_sequenceInitialized=false;_pendingTimer=Stopwatch.StartNew();_received=false;
            if(_selected?.Legacy==null){_requested=false;CameraStatus="Native camera unavailable";return false;}
            try
            {
                if(_fallback.TryStart(_selected.Legacy)){CameraStatus="Starting Unity WebCamTexture (intrinsics unavailable)";return true;}
            }
            catch(Exception) { }
            _fallback.Stop();_requested=false;CameraStatus="Camera unavailable";return false;
        }
        public bool TryReadFrame(out CameraFrame frame)
        {
            frame=null;
            if(!IsRunning)return false;
            if(_nativeMode)
            {
                if(!_nativeCancelled&&_native.IsRunning)
                {
                    if(_native.TryReadFrame(out var nativeFrame)&&nativeFrame!=null)
                    {_received=true;CameraStatus="Media Foundation active";frame=Sequence(nativeFrame);return true;}
                    if(!_received&&_pendingTimer.Elapsed.TotalSeconds>StartTimeoutSeconds)
                    {_nativeCancelled=true;_native.Stop();CameraStatus="Waiting for native shutdown";}
                    else return false;
                }
                if(NativeBusy){CameraStatus="Waiting for native shutdown";return false;}
                if(!StartFallback())return false;
            }
            if(!_fallback.IsRunning||(!_received&&_pendingTimer.Elapsed.TotalSeconds>StartTimeoutSeconds))
            {_fallback.Stop();_requested=false;CameraStatus="Camera unavailable";return false;}
            if(!_fallback.TryReadFrame(out var fallbackFrame)||fallbackFrame==null)return false;
            _received=true;CameraStatus="Unity WebCamTexture active (intrinsics unavailable)";frame=Sequence(fallbackFrame);return true;
        }
        CameraFrame Sequence(CameraFrame input)
        {
            // A fallback may start at sequence zero; keep downstream anti-stale ordering intact.
            if(!_sequenceInitialized){_offset=Math.Max(0,_sequence+1-input.Sequence);_sequenceInitialized=true;}
            long next=checked(input.Sequence+_offset);
            if(next<=_sequence)next=checked(_sequence+1);
            _sequence=next;
            return next==input.Sequence?input:new CameraFrame(input.Width,input.Height,input.RotationDegrees,
                input.VerticallyMirrored,next,input.TimestampSeconds,input.Rgba);
        }
        public void Stop()
        {
            _requested=false;_selected=null;_pendingTimer=null;_nativeMode=false;CameraStatus="Camera off";
            try{_native.Stop();}finally{_fallback.Stop();}
        }
        public void Dispose()
        {
            if(_disposed)return;
            try{Stop();}finally{_disposed=true;try{_native.Dispose();}finally{_fallback.Dispose();}}
        }
        void EnsureAlive(){if(_disposed)throw new ObjectDisposedException(nameof(PreferredCameraDriver));}
    }
}
