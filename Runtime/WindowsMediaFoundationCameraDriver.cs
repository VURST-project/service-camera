using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Vurst.PluginSdk;

namespace Vurst.Camera
{
    internal interface IAsyncCameraDriver : ICameraDriver
    {
        // True until native source/reader cleanup finishes, including failed startup.
        bool Busy { get; }
    }

    /// <summary>Windows source reader camera. Capture starts only after explicit TryStart; native IO stays on an MTA worker.
    /// One bounded latest-frame mailbox; no extra stream is opened to query intrinsics.</summary>
    public sealed class WindowsMediaFoundationCameraDriver : IAsyncCameraDriver, ICameraMetadataProvider, ICameraControlProvider
    {
        readonly int _width,_height,_fps;
        readonly Func<double> _clock;
        readonly object _gate=new object();
        Thread _worker;
        CameraFrame _latest;
        readonly CameraControlMailbox _controls=new CameraControlMailbox();
        public IReadOnlyList<CameraControlInfo> Controls=>_controls.Controls;
        public string ControlStatus=>_controls.Status;
        public bool TrySetControl(CameraControlKind kind,int value,CameraControlMode mode)=>_controls.TrySet(kind,value,mode);
        CameraIntrinsics? _intrinsics,_readIntrinsics;
        bool _requested,_disposed;
        long _sequence;
        static int _nativeWorkerClaim;
        public static bool AnyBusy => Volatile.Read(ref _nativeWorkerClaim)!=0;
        public bool Busy { get { lock(_gate)return _worker!=null; } }
        public bool IsRunning { get { lock(_gate)return _requested&&!_disposed&&_worker!=null; } }
        public CameraIntrinsics? Intrinsics { get { lock(_gate)return IsRunning?_readIntrinsics:null; } }
        public string CameraProviderName => "Media Foundation";

        public WindowsMediaFoundationCameraDriver(int width,int height,int fps,Func<double> monotonicClock)
        {
            if(width<=0||height<=0||fps<=0)throw new ArgumentOutOfRangeException();
            _width=width;_height=height;_fps=fps;_clock=monotonicClock??throw new ArgumentNullException(nameof(monotonicClock));
        }
        static bool Supported => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        public IReadOnlyList<CameraDevice> ListDevices()
        {
            lock(_gate){if(_disposed)throw new ObjectDisposedException(nameof(WindowsMediaFoundationCameraDriver));}
            if(!Supported)return Array.Empty<CameraDevice>();
            try{return MfNative.Enumerate();}
            catch(Exception e) when(e is COMException || e is DllNotFoundException || e is EntryPointNotFoundException || e is PlatformNotSupportedException)
            {return Array.Empty<CameraDevice>();}
        }
        public bool TryStart(string deviceId)
        {
            lock(_gate)
            {
                if(_disposed)throw new ObjectDisposedException(nameof(WindowsMediaFoundationCameraDriver));
                if(_requested&&_worker!=null)return true;
                if(!Supported||_worker!=null||string.IsNullOrWhiteSpace(deviceId))return false;
                double now=_clock();if(now<0||double.IsNaN(now)||double.IsInfinity(now))return false;
                if(Interlocked.CompareExchange(ref _nativeWorkerClaim,1,0)!=0)return false;
                _requested=true;_latest=null;_intrinsics=null;_readIntrinsics=null;_controls.Start();
                _worker=new Thread(()=>Capture(deviceId,now)){Name="VURST Windows camera capture",IsBackground=true};
                try{_worker.Start();return true;}
                catch{_worker=null;_requested=false;_controls.Stop();Interlocked.Exchange(ref _nativeWorkerClaim,0);return false;}
            }
        }
        public bool TryReadFrame(out CameraFrame frame)
        {
            lock(_gate)
            {
                frame=IsRunning?_latest:null;_latest=null;if(frame!=null)_readIntrinsics=_intrinsics;return frame!=null;
            }
        }
        bool Requested { get { lock(_gate)return _requested&&!_disposed; } }

        void Capture(string id,double start)
        {
            var timer=Stopwatch.StartNew();
            IntPtr source=IntPtr.Zero,reader=IntPtr.Zero;
            MfNative.Scope scope=null;
            MfReadCallback callback=null;
            MfCameraControls controlBackend=null;
            bool requestedSample=false;
            try
            {
                scope=new MfNative.Scope();
                if(!Requested)return;
                source=MfNative.OpenSource(id);
                if(!Requested)return;
                callback=new MfReadCallback();
                reader=MfNative.OpenReader(source,callback);
                MfNative.SelectVideo(reader);
                Configure(reader);
                var format=CurrentFormat(reader);
                byte[] rgba=null;
                CameraIntrinsics? streamModel=null;
                uint modelStream=uint.MaxValue;
                while(Requested)
                {
                    IntPtr sample=IntPtr.Zero;
                    try
                    {
                        MfNative.ReadAsync(reader);requestedSample=true;
                        // The capture worker can observe stop even if a device never returns a frame.
                        while(Requested&&!callback.Wait(50)){}
                        if(!Requested)break;
                        callback.Take(out int status,out uint stream,out uint flags,out sample);
                        requestedSample=false;MfNative.Check(status,"Read camera callback");
                        if((flags&(MfNative.ReaderError|MfNative.EndOfStream))!=0)break;
                        if((flags&(MfNative.NativeTypeChanged|MfNative.CurrentTypeChanged))!=0)
                        {format=CurrentFormat(reader);modelStream=uint.MaxValue;}
                        if(sample==IntPtr.Zero)continue;
                        if(modelStream!=stream)
                        {
                            streamModel=MfNative.ReadStreamIntrinsics(source,stream,format.Width,format.Height,format.Rotation);
                            modelStream=stream;
                        }
                        // Per-sample attributes override the stream model. An explicitly present but
                        // invalid sample model must NOT silently use stale stream metadata.
                        byte[] sampleBlob=MfNative.BlobAttribute(sample,MfNative.SampleIntrinsics);
                        CameraIntrinsics? current=sampleBlob!=null?
                            PinholeIntrinsics.Read(sampleBlob,format.Width,format.Height,format.Rotation,CameraIntrinsicsSource.Sample):streamModel;
                        int length=checked(format.Width*format.Height*4);
                        if(rgba==null||rgba.Length!=length)rgba=new byte[length];
                        MfNative.CopyRgb32(sample,format.Width,format.Height,format.Stride,rgba);
                        // Top-down storage (VerticallyMirrored=true per SDK convention) and
                        // rotation metadata let the existing consumers orient bytes exactly once.
                        var frame=new CameraFrame(format.Width,format.Height,format.Rotation,true,
                            _sequence++,start+timer.Elapsed.TotalSeconds,rgba);
                        lock(_gate)if(_requested&&!_disposed){_latest=frame;_intrinsics=current;}
                        // Discover only after the first successful frame. Optional controls may be slow:
                        // keep them on the source-owning worker, one property per captured frame.
                        if(Requested)
                        {
                            controlBackend??=new MfCameraControls(source);
                            if(_controls.Step(controlBackend))
                            {
                                // Zoom/focus/position controls can change camera intrinsics.
                                // Re-query the stream model, never carry a pre-control model forward.
                                modelStream=uint.MaxValue;streamModel=null;
                            }
                        }
                    }
                    finally{MfNative.Release(ref sample);}
                }
            }
            // Driver/negotiation/runtime absence is reflected by IsRunning & Busy. Do not log device IDs or image data.
            catch(Exception) { }
            finally
            {
                lock(_gate){_requested=false;_latest=null;_intrinsics=null;_readIntrinsics=null;_controls.Stop();}
                // The Source Reader owns source shutdown by default. Never call source.Shutdown
                // concurrently with a reader read/flush or before releasing an existing reader.
                try
                {
                    try{controlBackend?.Dispose();}catch(Exception){}
                    callback?.Cancel();
                    if(reader!=IntPtr.Zero&&requestedSample)
                    {
                        try{MfNative.Flush(reader);callback.WaitForFlush(2000);}
                        catch(Exception){}
                    }
                    if(reader!=IntPtr.Zero)MfNative.Release(ref reader);
                    else MfNative.ShutdownSource(source);
                }
                catch(Exception){}
                finally
                {
                    try{MfNative.Release(ref source);callback?.Dispose();}
                    finally{try{scope?.Dispose();}finally{lock(_gate){_worker=null;Interlocked.Exchange(ref _nativeWorkerClaim,0);}}}
                }
            }
        }

        readonly struct Format
        {
            internal readonly int Width,Height,Stride,Rotation;
            internal readonly ulong Fps;
            internal Format(int w,int h,ulong fps,int stride=0,int rotation=0){Width=w;Height=h;Fps=fps;Stride=stride;Rotation=rotation;}
        }
        static bool TryFormat(IntPtr type,out Format format)
        {
            format=default;
            if(!MfNative.TryU64(type,MfNative.FrameSize,out ulong size))return false;
            int w=(int)(size>>32),h=(int)(size&0xffffffffu);
            if(w<=0||h<=0||w>8192||h>8192)return false;
            MfNative.TryU64(type,MfNative.FrameRate,out ulong rate);
            MfNative.TryU32(type,MfNative.DefaultStride,out uint stride);
            MfNative.TryU32(type,MfNative.Rotation,out uint angle);
            if(angle!=0&&angle!=90&&angle!=180&&angle!=270)return false;
            format=new Format(w,h,rate,unchecked((int)stride),(int)angle);return true;
        }
        static Format CurrentFormat(IntPtr reader)
        {
            var type=MfNative.CurrentType(reader);
            try
            {
                if(!TryFormat(type,out var format)||!MfNative.TryGuid(type,MfNative.Subtype,out var sub)||sub!=MfNative.Rgb32)
                    throw new InvalidOperationException("Camera did not negotiate RGB32.");
                return format;
            }
            finally{MfNative.Release(ref type);}
        }
        void Configure(IntPtr reader)
        {
            IntPtr best=IntPtr.Zero,output=IntPtr.Zero;
            double bestScore=double.MaxValue;
            Format bestFormat=default;
            try
            {
                for(uint index=0;index<1024;index++)
                {
                    if(!Requested)throw new OperationCanceledException();
                    if(!MfNative.TryNativeType(reader,index,out var type))break;
                    try
                    {
                        if(!TryFormat(type,out var format))continue;
                        double actualFps=(uint)format.Fps>0?(double)(format.Fps>>32)/(uint)format.Fps:_fps;
                        double score=Math.Abs(Math.Log((double)format.Width/_width))+Math.Abs(Math.Log((double)format.Height/_height))+
                            .2*Math.Abs(Math.Log(Math.Max(1,actualFps)/_fps));
                        if(score<bestScore)
                        {
                            MfNative.Release(ref best);best=type;type=IntPtr.Zero;bestScore=score;bestFormat=format;
                        }
                    }
                    finally{MfNative.Release(ref type);}
                }
                if(best==IntPtr.Zero)throw new InvalidOperationException("No supported camera media type.");
                // Negotiate actual native device mode, then request RGB32 at exactly the same dimensions and rate.
                MfNative.SetType(reader,best);
                output=MfNative.CreateMediaType();
                MfNative.PutGuid(output,MfNative.MajorType,MfNative.Video);
                MfNative.PutGuid(output,MfNative.Subtype,MfNative.Rgb32);
                MfNative.PutU64(output,MfNative.FrameSize,((ulong)(uint)bestFormat.Width<<32)|(uint)bestFormat.Height);
                if(bestFormat.Fps!=0)MfNative.PutU64(output,MfNative.FrameRate,bestFormat.Fps);
                MfNative.SetType(reader,output);
                var actual=CurrentFormat(reader);
                if(actual.Width!=bestFormat.Width||actual.Height!=bestFormat.Height)
                    throw new InvalidOperationException("Camera output changed the native frame size.");
            }
            finally{MfNative.Release(ref output);MfNative.Release(ref best);}
        }

        public void Stop()
        {
            lock(_gate)
            {
                _requested=false;_latest=null;_intrinsics=null;_readIntrinsics=null;_controls.Stop();
                // Cancellation is observed by the owner worker. No COM calls or waits
                // on the UI thread and no out-of-band shutdown of an active source.
            }
        }
        public void Dispose(){lock(_gate){if(_disposed)return;Stop();_disposed=true;}}
    }
}
