using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Vurst.Camera;
using Vurst.PluginSdk;

internal static class NativeCameraTests
{
    internal static int Run()
    {
        int checks=0;
        void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;}
        var model=new CameraIntrinsics(640,480,400,300,260,240,CameraIntrinsicsSource.Stream);
        float expected=(float)((Math.Atan2(260.5,400)+Math.Atan2(379.5,400))*180/Math.PI);
        Check(Math.Abs(model.HorizontalFov-expected)<.001,"principal-point aware horizontal FOV");
        Check(Math.Abs(model.Rotate(90).VerticalFov-model.HorizontalFov)<.001&&
            Math.Abs(model.Rotate(90).HorizontalFov-model.VerticalFov)<.001,"upright rotation FOV");
        byte[] blob=new byte[4+44*2];
        BinaryPrimitives.WriteUInt32LittleEndian(blob,2);
        WriteModel(blob.AsSpan(4),320,240,200,150,150,120);
        WriteModel(blob.AsSpan(48),640,480,400,300,260,240);
        var parsed=PinholeIntrinsics.Read(blob,640,480,0,CameraIntrinsicsSource.Stream);
        Check(parsed.HasValue&&parsed.Value.Equals(model),"exact active stream model");
        Check(PinholeIntrinsics.Read(blob,800,600,0,CameraIntrinsicsSource.Stream)==null,
            "unmatched format remains unknown");
        Check(PinholeIntrinsics.Read(blob,640,480,0,CameraIntrinsicsSource.Sample)==null,"sample cannot contain multiple models");
        Check(PinholeIntrinsics.Read(blob.AsSpan(0,blob.Length-1),640,480,0,CameraIntrinsicsSource.Stream)==null,"truncated blob rejected");
        byte[] malformed=(byte[])blob.Clone();
        WriteModel(malformed.AsSpan(48),640,480,float.NaN,300,260,240);
        Check(PinholeIntrinsics.Read(malformed,640,480,0,CameraIntrinsicsSource.Stream)==null,"non-finite focal length rejected");
        var sampleBlob=new byte[48];BinaryPrimitives.WriteUInt32LittleEndian(sampleBlob,1);
        WriteModel(sampleBlob.AsSpan(4),640,480,400,300,260,240);
        Check(PinholeIntrinsics.Read(sampleBlob,640,480,270,CameraIntrinsicsSource.Sample)?.Source==CameraIntrinsicsSource.Sample,
            "sample model source and orientation");

        var native=new FakeAsync(model);var legacy=new FakeLegacy();
        using(var preferred=new PreferredCameraDriver(native,legacy))
        {
            using var service=new CameraService(preferred);
            var device=service.ListDevices()[0];
            Check(service.ListDevices().Count==1&&device.Id.StartsWith("mf:"),"deduplicate same device");
            service.SelectDevice(device.Id);
            Check(!service.TryReadFrame(out _)&&native.Starts==0&&legacy.Starts==0,"no implicit capture");
            Check(service.TryStart()&&service.IsRunning&&native.Starts==1&&legacy.Starts==0,"native start pending");
            Check(service.TryReadFrame(out var first)&&first.Sequence==7&&service.Intrinsics.HasValue,"native frame and lens metadata");
            native.Fail();
            Check(service.IsRunning&&!service.TryReadFrame(out _)&&legacy.Starts==0,"do not fallback before native cleanup");
            native.Finish();
            Check(service.TryReadFrame(out var fallback)&&fallback.Sequence==8&&legacy.Starts==1&&service.Intrinsics==null,
                "fallback after cleanup; sequence monotonic; unavailable metadata");
            Check(service.CameraProviderName=="Unity WebCamTexture","provider source exposed");
            service.Stop();
            Check(!service.IsRunning&&!service.TryReadFrame(out _)&&legacy.Stops>0,"stop invalidates latest");
        }

        native=new FakeAsync(model,true);legacy=new FakeLegacy();
        using(var preferred=new PreferredCameraDriver(native,legacy))
        {
            var device=preferred.ListDevices()[0];preferred.TryStart(device.Id);
            native.Fail();native.Finish();
            Check(!preferred.TryReadFrame(out _)&&!preferred.IsRunning&&legacy.Starts==0,"ambiguous native name never guessed");
        }
        native=new FakeAsync(model);legacy=new FakeLegacy();
        using(var preferred=new PreferredCameraDriver(native,legacy))
        {
            var device=preferred.ListDevices()[0];preferred.TryStart(device.Id);preferred.Stop();
            Check(preferred.IsStopping&&!preferred.TryStart(device.Id)&&legacy.Starts==0,"stopping fence blocks new start");
            native.Finish();
            Check(preferred.TryStart(device.Id)&&native.Starts==2,"start after cleanup completed");
        }

        IntPtr data=Marshal.AllocHGlobal(24);
        try
        {
            // Two BGRX pixels per row with padding. Validate both top-down and negative stride.
            byte[] raw={1,2,3,0, 4,5,6,0, 88,88,88,88, 7,8,9,0, 10,11,12,0, 99,99,99,99};
            Marshal.Copy(raw,0,data,raw.Length);var rgba=new byte[16];
            MfNative.CopyRows(data,12,data,24,2,2,rgba);
            Check(rgba.AsSpan().SequenceEqual(new byte[]{3,2,1,255,6,5,4,255,9,8,7,255,12,11,10,255}),
                "positive padded pitch and BGRA conversion");
            MfNative.CopyRows(IntPtr.Add(data,12),-12,data,24,2,2,rgba);
            Check(rgba.AsSpan().SequenceEqual(new byte[]{9,8,7,255,12,11,10,255,3,2,1,255,6,5,4,255}),
                "negative pitch conversion");
            bool rejected=false;
            try{MfNative.CopyRows(IntPtr.Add(data,12),12,data,24,2,2,rgba);}catch(InvalidOperationException){rejected=true;}
            Check(rejected,"invalid source buffer length rejected");
        }
        finally{Marshal.FreeHGlobal(data);}

        using(var cb=new MfReadCallback())
        {
            Check(!cb.Wait(1),"callback initially empty");
            cb.OnReadSample(0,1,2,3,IntPtr.Zero);
            Check(cb.Wait(10),"callback signals ready");
            cb.Take(out var hr,out var stream,out var flags,out var ptr);
            Check(hr==0&&stream==1&&flags==2&&ptr==IntPtr.Zero&&!cb.Wait(1),"callback transfers result exactly once");
            cb.Cancel();cb.OnReadSample(0,1,2,3,IntPtr.Zero);
            Check(!cb.Wait(1),"cancel rejects late sample");
            cb.OnFlush(0);Check(cb.WaitForFlush(10),"flush acknowledgement");
        }

        // Windows native calls without enumerating, activating, or reading a real camera.
        bool windows=RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        bool mfAvailable=false;
        if(windows&&NativeLibrary.TryLoad("mfplat.dll",out IntPtr library)){mfAvailable=true;NativeLibrary.Free(library);}
        if(windows&&!mfAvailable)Console.WriteLine("Native ABI checks skipped: Windows Media Foundation system component unavailable.");
        if(mfAvailable)
        {
            using var scope=new MfNative.Scope();
            IntPtr attrs=MfNative.CreateAttributes(), mem=IntPtr.Zero, sample=IntPtr.Zero;
            try
            {
                MfNative.PutGuid(attrs,MfNative.MajorType,MfNative.Video);
                Check(MfNative.TryGuid(attrs,MfNative.MajorType,out var type)&&type==MfNative.Video,"native attributes GUID ABI");
                MfNative.PutU64(attrs,MfNative.FrameSize,((ulong)640<<32)|480);
                Check(MfNative.TryU64(attrs,MfNative.FrameSize,out ulong packed)&&packed==((ulong)640<<32|480),"native frame size ABI");
                MfNative.PutU32(attrs,MfNative.DefaultStride,unchecked((uint)-2560));
                Check(MfNative.TryU32(attrs,MfNative.DefaultStride,out uint stride)&&unchecked((int)stride)==-2560,"native stride ABI");
                MfNative.PutBlob(attrs,MfNative.StreamIntrinsics,blob);
                Check(PinholeIntrinsics.Read(MfNative.BlobAttribute(attrs,MfNative.StreamIntrinsics),640,480,0,CameraIntrinsicsSource.Stream)?.Equals(model)==true,
                    "native blob attribute ABI");
                MfNative.Check(MFCreateMemoryBuffer(16,out mem),"Create synthetic buffer");
                MfNative.Check(Fn<Lock>(mem,3)(mem,out IntPtr pixels,out _,out _),"Lock synthetic buffer");
                try{Marshal.Copy(new byte[]{1,2,3,0,4,5,6,0,7,8,9,0,10,11,12,0},0,pixels,16);}
                finally{Fn<NoArg>(mem,4)(mem);}
                MfNative.Check(Fn<SetLen>(mem,6)(mem,16),"Set synthetic buffer length");
                MfNative.Check(MFCreateSample(out sample),"Create synthetic sample");
                MfNative.Check(Fn<AddBuffer>(sample,42)(sample,mem),"Add synthetic buffer");
                var rgba=new byte[16];
                MfNative.CopyRgb32(sample,2,2,-8,rgba);
                Check(rgba.AsSpan().SequenceEqual(new byte[]{9,8,7,255,12,11,10,255,3,2,1,255,6,5,4,255}),
                    "real native sample conversion ABI");
            }
            finally{MfNative.Release(ref sample);MfNative.Release(ref mem);MfNative.Release(ref attrs);}
        }
        return checks;
    }
    static void WriteModel(Span<byte> b,uint w,uint h,float fx,float fy,float cx,float cy)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(b,w);BinaryPrimitives.WriteUInt32LittleEndian(b.Slice(4),h);
        BinaryPrimitives.WriteInt32LittleEndian(b.Slice(8),BitConverter.SingleToInt32Bits(fx));
        BinaryPrimitives.WriteInt32LittleEndian(b.Slice(12),BitConverter.SingleToInt32Bits(fy));
        BinaryPrimitives.WriteInt32LittleEndian(b.Slice(16),BitConverter.SingleToInt32Bits(cx));
        BinaryPrimitives.WriteInt32LittleEndian(b.Slice(20),BitConverter.SingleToInt32Bits(cy));
    }
    [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateMemoryBuffer(uint length,out IntPtr buffer);
    [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateSample(out IntPtr sample);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Lock(IntPtr p,out IntPtr data,out uint capacity,out uint length);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int NoArg(IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetLen(IntPtr p,uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AddBuffer(IntPtr p,IntPtr mem);
    static T Fn<T>(IntPtr p,int slot) where T:Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p),slot*IntPtr.Size));

    sealed class FakeAsync: IAsyncCameraDriver,ICameraMetadataProvider
    {
        readonly bool _duplicate;
        readonly CameraIntrinsics _model;
        internal int Starts;
        internal FakeAsync(CameraIntrinsics model,bool duplicate=false){_model=model;_duplicate=duplicate;}
        public bool Busy{get;private set;}
        public bool IsRunning{get;private set;}
        public CameraIntrinsics? Intrinsics=>IsRunning?_model:null;
        public string CameraProviderName=>"Media Foundation";
        public IReadOnlyList<CameraDevice> ListDevices()=>_duplicate?new[]{new CameraDevice("native-a","Matched"),new CameraDevice("native-b","Matched")}:new[]{new CameraDevice("native-a","Matched")};
        public bool TryStart(string id){if(Busy)return false;Starts++;Busy=IsRunning=true;return true;}
        public bool TryReadFrame(out CameraFrame frame){frame=IsRunning?new CameraFrame(1,1,0,true,7,1,new byte[4]):null;return frame!=null;}
        internal void Fail()=>IsRunning=false;
        internal void Finish()=>Busy=false;
        public void Stop()=>IsRunning=false;
        public void Dispose()=>Stop();
    }
    sealed class FakeLegacy:ICameraDriver
    {
        internal int Starts,Stops;
        public bool IsRunning{get;private set;}
        public IReadOnlyList<CameraDevice> ListDevices()=>new[]{new CameraDevice("legacy-a","Matched")};
        public bool TryStart(string id){Starts++;IsRunning=true;return true;}
        public bool TryReadFrame(out CameraFrame frame){frame=IsRunning?new CameraFrame(1,1,0,true,0,2,new byte[4]):null;return frame!=null;}
        public void Stop(){Stops++;IsRunning=false;}
        public void Dispose()=>Stop();
    }
}
