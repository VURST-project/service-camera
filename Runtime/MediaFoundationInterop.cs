using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Vurst.PluginSdk;

namespace Vurst.Camera
{
    /// <summary>Small desktop Media Foundation ABI surface. Method slots follow the Windows SDK mfobjects/mfidl/mfreadwrite headers.
    /// Native source and reader pointers are released on the capture MTA. The callback retains one sample reference for the worker.</summary>
    internal static class MfNative
    {
        internal const uint FirstVideo=0xfffffffc, AllStreams=0xfffffffe;
        internal const uint ReaderError=1, EndOfStream=2, NativeTypeChanged=0x10, CurrentTypeChanged=0x20;
        internal static readonly Guid SourceType=new Guid("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3"),
            VideoCapture=new Guid("8ac3587a-4ae7-42d8-99e0-0a6013eef90f"),
            DeviceLink=new Guid("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f"),
            FriendlyName=new Guid("60d0e559-52f8-4fa2-bbce-acdb34a8ec01"),
            VideoProcessing=new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d"),
            AsyncCallback=new Guid("1e3dbeac-bb43-4c35-b507-cd644464c965"),
            MajorType=new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"),
            Video=new Guid("73646976-0000-0010-8000-00aa00389b71"),
            Subtype=new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            Rgb32=new Guid("00000016-0000-0010-8000-00aa00389b71"),
            FrameSize=new Guid("1652c33d-d6b2-4012-b834-72030849a37d"),
            FrameRate=new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
            DefaultStride=new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6"),
            Rotation=new Guid("c380465d-2271-428c-9b83-ecea3b4a85c1"),
            StreamIntrinsics=new Guid("dbac0455-0ec8-4aef-9c32-7a3ee3456f53"),
            SampleIntrinsics=new Guid("4ee3b6c5-6a15-4e72-9761-70c1db8b9fe3"),
            MediaSourceEx=new Guid("3c9b2eb9-86d5-4514-a394-f56664f9f0d8"),
            Buffer2D2=new Guid("33ae5ea6-4316-436f-8ddd-d73d22f829ec");

        [DllImport("ole32.dll",ExactSpelling=true)] static extern int CoInitializeEx(IntPtr reserved,uint model);
        [DllImport("ole32.dll",ExactSpelling=true)] static extern void CoUninitialize();
        [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFStartup(uint version,uint flags);
        [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFShutdown();
        [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateAttributes(out IntPtr attrs,uint initialSize);
        [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFCreateMediaType(out IntPtr type);
        [DllImport("mfplat.dll",ExactSpelling=true)] static extern int MFGetStrideForBitmapInfoHeader(uint format,uint width,out int stride);
        [DllImport("mf.dll",ExactSpelling=true)] static extern int MFEnumDeviceSources(IntPtr attrs,out IntPtr activates,out uint count);
        [DllImport("mf.dll",ExactSpelling=true)] static extern int MFCreateDeviceSource(IntPtr attrs,out IntPtr source);
        [DllImport("mfreadwrite.dll",ExactSpelling=true)] static extern int MFCreateSourceReaderFromMediaSource(IntPtr source,IntPtr attrs,out IntPtr reader);

        internal sealed class Scope : IDisposable
        {
            readonly bool _com, _mf;
            internal Scope(bool startMf=true)
            {
                int hr=CoInitializeEx(IntPtr.Zero,0); // MTA, or existing caller apartment for enumeration
                if(hr<0&&hr!=unchecked((int)0x80010106))Check(hr,"COM initialization");
                _com=hr>=0;
                if(!startMf)return;
                try{Check(MFStartup(0x00020070,0),"Media Foundation startup");_mf=true;}
                catch{if(_com)CoUninitialize();throw;}
            }
            public void Dispose(){if(_mf)MFShutdown();if(_com)CoUninitialize();}
        }

        internal static void Check(int hr,string operation)
        {
            if(hr<0)throw new COMException(operation,hr);
        }
        static T Fn<T>(IntPtr ptr,int slot) where T:Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr),slot*IntPtr.Size));

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate uint Ref(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Query(IntPtr p,ref Guid iid,out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetU32(IntPtr p,ref Guid key,out uint value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetU64(IntPtr p,ref Guid key,out ulong value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetGuid(IntPtr p,ref Guid key,out Guid value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetString(IntPtr p,ref Guid key,out IntPtr value,out uint length);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetBlob(IntPtr p,ref Guid key,out IntPtr value,out uint length);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetU32(IntPtr p,ref Guid key,uint value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetU64(IntPtr p,ref Guid key,ulong value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetGuid(IntPtr p,ref Guid key,ref Guid value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)] delegate int SetString(IntPtr p,ref Guid key,[MarshalAs(UnmanagedType.LPWStr)] string value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetBlob(IntPtr p,ref Guid key,[In] byte[] blob,uint length);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int One(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int OutPtr(IntPtr p,out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int OutU32(IntPtr p,out uint result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int U32OutPtr(IntPtr p,uint index,out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Select(IntPtr p,uint stream,int enabled);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetNativeType(IntPtr p,uint stream,uint index,out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetCurrentType(IntPtr p,uint stream,IntPtr reserved,IntPtr type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ReadSample(IntPtr p,uint stream,uint flags,IntPtr actualStream,IntPtr resultFlags,IntPtr time,IntPtr sample);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int FlushReader(IntPtr p,uint stream);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetUnknown(IntPtr p,ref Guid key,IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int StreamDescriptor(IntPtr p,uint index,out int selected,out IntPtr desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int LockBuffer(IntPtr p,out IntPtr data,out uint capacity,out uint length);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Lock2DSize(IntPtr p,uint flags,out IntPtr row0,out int stride,out IntPtr start,out uint length);

        internal static void AddRef(IntPtr p){if(p!=IntPtr.Zero)Fn<Ref>(p,1)(p);}
        internal static void Release(ref IntPtr p){var owned=p;p=IntPtr.Zero;if(owned!=IntPtr.Zero)Fn<Ref>(owned,2)(owned);}
        static bool TryQuery(IntPtr p,Guid iid,out IntPtr result)=>Fn<Query>(p,0)(p,ref iid,out result)>=0;
        internal static IntPtr CreateAttributes(){Check(MFCreateAttributes(out var p,4),"Create attributes");return p;}
        internal static IntPtr CreateMediaType(){Check(MFCreateMediaType(out var p),"Create media type");return p;}
        internal static bool TryU32(IntPtr p,Guid key,out uint value)=>Fn<GetU32>(p,7)(p,ref key,out value)>=0;
        internal static bool TryU64(IntPtr p,Guid key,out ulong value)=>Fn<GetU64>(p,8)(p,ref key,out value)>=0;
        internal static bool TryGuid(IntPtr p,Guid key,out Guid value)=>Fn<GetGuid>(p,10)(p,ref key,out value)>=0;
        internal static void PutU32(IntPtr p,Guid key,uint value)=>Check(Fn<SetU32>(p,21)(p,ref key,value),"Set integer attribute");
        internal static void PutU64(IntPtr p,Guid key,ulong value)=>Check(Fn<SetU64>(p,22)(p,ref key,value),"Set pair attribute");
        internal static void PutGuid(IntPtr p,Guid key,Guid value)=>Check(Fn<SetGuid>(p,24)(p,ref key,ref value),"Set GUID attribute");
        internal static void PutString(IntPtr p,Guid key,string value)=>Check(Fn<SetString>(p,25)(p,ref key,value),"Set string attribute");
        internal static void PutBlob(IntPtr p,Guid key,byte[] blob)=>Check(Fn<SetBlob>(p,26)(p,ref key,blob,(uint)blob.Length),"Set blob attribute");
        static string StringAttribute(IntPtr p,Guid key)
        {
            if(Fn<GetString>(p,13)(p,ref key,out var value,out uint length)<0)return null;
            try{return value!=IntPtr.Zero&&length<=32768?Marshal.PtrToStringUni(value,(int)length):null;}
            finally{Marshal.FreeCoTaskMem(value);}
        }
        internal static byte[] BlobAttribute(IntPtr p,Guid key)
        {
            if(Fn<GetBlob>(p,16)(p,ref key,out var value,out uint length)<0)return null;
            try
            {
                if(value==IntPtr.Zero||length==0||length>4+256*44)return null;
                var data=new byte[(int)length];Marshal.Copy(value,data,0,data.Length);return data;
            }
            finally{Marshal.FreeCoTaskMem(value);}
        }
        internal static List<CameraDevice> Enumerate()
        {
            using var scope=new Scope();
            IntPtr attrs=IntPtr.Zero, array=IntPtr.Zero;uint count=0;
            var devices=new List<CameraDevice>();
            try
            {
                attrs=CreateAttributes();PutGuid(attrs,SourceType,VideoCapture);
                Check(MFEnumDeviceSources(attrs,out array,out count),"Enumerate cameras");
                // MF owns a contiguous array of IMFActivate* references allocated with CoTaskMemAlloc.
                for(uint i=0;i<count;i++)
                {
                    var activate=Marshal.ReadIntPtr(array,checked((int)i*IntPtr.Size));
                    string id=StringAttribute(activate,DeviceLink), name=StringAttribute(activate,FriendlyName);
                    if(!string.IsNullOrWhiteSpace(id))devices.Add(new CameraDevice(id,name??"Windows camera"));
                }
                return devices;
            }
            finally
            {
                if(array!=IntPtr.Zero)
                {
                    for(uint i=0;i<count;i++){var item=Marshal.ReadIntPtr(array,checked((int)i*IntPtr.Size));Release(ref item);}
                    Marshal.FreeCoTaskMem(array);
                }
                Release(ref attrs);
            }
        }
        internal static IntPtr OpenSource(string id)
        {
            var attrs=CreateAttributes();
            try{PutGuid(attrs,SourceType,VideoCapture);PutString(attrs,DeviceLink,id);Check(MFCreateDeviceSource(attrs,out var p),"Open selected camera");return p;}
            finally{Release(ref attrs);}
        }
        internal static IntPtr OpenReader(IntPtr source, MfReadCallback callback)
        {
            var attrs=CreateAttributes();
            try
            {
                // Limited RGB32 color conversion only; no resizing or frame-rate conversion.
                PutU32(attrs,VideoProcessing,1);
                IntPtr ptr=Marshal.GetComInterfaceForObject(callback,typeof(IMfReadCallback));
                try{var key=AsyncCallback;Check(Fn<SetUnknown>(attrs,27)(attrs,ref key,ptr),"Set reader callback");}
                finally{Marshal.Release(ptr);}
                Check(MFCreateSourceReaderFromMediaSource(source,attrs,out var p),"Create camera source reader");
                return p;
            }
            finally{Release(ref attrs);}
        }
        internal static void SelectVideo(IntPtr reader)
        {
            Check(Fn<Select>(reader,4)(reader,AllStreams,0),"Deselect streams");
            Check(Fn<Select>(reader,4)(reader,FirstVideo,1),"Select video stream");
        }
        internal static bool TryNativeType(IntPtr reader,uint index,out IntPtr type)=>Fn<GetNativeType>(reader,5)(reader,FirstVideo,index,out type)>=0;
        internal static void SetType(IntPtr reader,IntPtr type)=>Check(Fn<SetCurrentType>(reader,7)(reader,FirstVideo,IntPtr.Zero,type),"Set camera media type");
        internal static IntPtr CurrentType(IntPtr reader){Check(Fn<U32OutPtr>(reader,6)(reader,FirstVideo,out var p),"Get negotiated camera media type");return p;}
        internal static void ReadAsync(IntPtr reader)=>
            Check(Fn<ReadSample>(reader,9)(reader,FirstVideo,0,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero),"Read camera sample asynchronously");
        internal static void Flush(IntPtr reader)=>
            Check(Fn<FlushReader>(reader,10)(reader,AllStreams),"Flush camera reader");
        internal static void ShutdownSource(IntPtr source){if(source!=IntPtr.Zero)Fn<One>(source,12)(source);}
        internal static CameraIntrinsics? ReadStreamIntrinsics(IntPtr source,uint streamIndex,int width,int height,int rotation)
        {
            IntPtr presentation=IntPtr.Zero, descriptor=IntPtr.Zero, ex=IntPtr.Zero, attrs=IntPtr.Zero;
            try
            {
                if(Fn<OutPtr>(source,8)(source,out presentation)<0||presentation==IntPtr.Zero)return null;
                if(Fn<StreamDescriptor>(presentation,34)(presentation,streamIndex,out _,out descriptor)<0||descriptor==IntPtr.Zero)return null;
                // IMFMediaSourceEx::GetStreamAttributes uses the stream identifier, not reader index.
                if(Fn<OutU32>(descriptor,33)(descriptor,out uint id)>=0&&TryQuery(source,MediaSourceEx,out ex)&&ex!=IntPtr.Zero&&
                    Fn<U32OutPtr>(ex,14)(ex,id,out attrs)>=0&&attrs!=IntPtr.Zero)
                {
                    var model=PinholeIntrinsics.Read(BlobAttribute(attrs,StreamIntrinsics),width,height,rotation,CameraIntrinsicsSource.Stream);
                    if(model.HasValue)return model;
                }
                return PinholeIntrinsics.Read(BlobAttribute(descriptor,StreamIntrinsics),width,height,rotation,CameraIntrinsicsSource.Stream);
            }
            finally{Release(ref attrs);Release(ref ex);Release(ref descriptor);Release(ref presentation);}
        }
        internal static void CopyRgb32(IntPtr sample,int width,int height,int defaultStride,byte[] rgba)
        {
            IntPtr buffer=IntPtr.Zero, buffer2d=IntPtr.Zero;
            try
            {
                Check(Fn<OutPtr>(sample,41)(sample,out buffer),"Convert sample to contiguous buffer");
                if(TryQuery(buffer,Buffer2D2,out buffer2d)&&buffer2d!=IntPtr.Zero)
                {
                    if(Fn<Lock2DSize>(buffer2d,10)(buffer2d,1,out var row0,out int pitch,out var start,out uint len)>=0)
                    {
                        try{CopyRows(row0,pitch,start,len,width,height,rgba);return;}
                        finally{Fn<One>(buffer2d,4)(buffer2d);}
                    }
                }
                // IMFMediaBuffer::Lock provides the contiguous representation. Negative RGB stride
                // means the first physical row is the bottom row; adjust to top scanline.
                Check(Fn<LockBuffer>(buffer,3)(buffer,out var bytes,out _,out uint length),"Lock sample buffer");
                try
                {
                    if(defaultStride==0)Check(MFGetStrideForBitmapInfoHeader(22,(uint)width,out defaultStride),"Get RGB32 stride");
                    long offset=defaultStride<0?-(long)defaultStride*(height-1):0;
                    if(offset>int.MaxValue)throw new InvalidOperationException("Unsupported camera buffer stride.");
                    CopyRows(IntPtr.Add(bytes,(int)offset),defaultStride,bytes,length,width,height,rgba);
                }
                finally{Fn<One>(buffer,4)(buffer);}
            }
            finally{Release(ref buffer2d);Release(ref buffer);}
        }
        internal static void CopyRows(IntPtr row0,int pitch,IntPtr start,uint length,int width,int height,byte[] rgba)
        {
            int rowBytes=checked(width*4);
            if(row0==IntPtr.Zero||start==IntPtr.Zero||Math.Abs((long)pitch)<rowBytes||rgba.Length!=checked(rowBytes*height))
                throw new InvalidOperationException("Invalid camera sample layout.");
            long first=row0.ToInt64()-start.ToInt64(),last=first+(long)pitch*(height-1);
            if(Math.Min(first,last)<0||Math.Max(first,last)+rowBytes>length)
                throw new InvalidOperationException("Invalid camera sample buffer length.");
            if(pitch==rowBytes)Marshal.Copy(row0,rgba,0,rgba.Length);
            else for(int y=0;y<height;y++)Marshal.Copy(IntPtr.Add(row0,checked(y*pitch)),rgba,y*rowBytes,rowBytes);
            // MF RGB32 is little-endian BGRX. The SDK expects RGBA8, opaque camera alpha.
            for(int i=0;i<rgba.Length;i+=4){byte b=rgba[i];rgba[i]=rgba[i+2];rgba[i+2]=b;rgba[i+3]=255;}
        }
    }

    // COM callback follows the exact IMFSourceReaderCallback IUnknown ABI.
    [ComVisible(true),Guid("deec8d99-fa1d-4d82-84c2-2c8969944867"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMfReadCallback
    {
        [PreserveSig] int OnReadSample(int status,uint stream,uint flags,long timestamp,IntPtr sample);
        [PreserveSig] int OnFlush(uint stream);
        [PreserveSig] int OnEvent(uint stream,IntPtr mediaEvent);
    }
    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public sealed class MfReadCallback : IMfReadCallback, IDisposable
    {
        readonly object _gate=new object();
        readonly ManualResetEventSlim _ready=new ManualResetEventSlim(false),_flushed=new ManualResetEventSlim(false);
        bool _accept=true,_disposed,_hasResult;
        int _status;
        uint _stream,_flags;
        IntPtr _sample;
        public int OnReadSample(int status,uint stream,uint flags,long timestamp,IntPtr sample)
        {
            lock(_gate)
            {
                if(!_accept||_disposed)return 0;
                // One outstanding request; retain the borrowed sample before returning.
                if(_hasResult)return 0;
                if(status>=0&&sample!=IntPtr.Zero){MfNative.AddRef(sample);_sample=sample;}
                _status=status;_stream=stream;_flags=flags;_hasResult=true;_ready.Set();
                return 0;
            }
        }
        public int OnFlush(uint stream){lock(_gate){if(!_disposed)_flushed.Set();}return 0;}
        public int OnEvent(uint stream,IntPtr mediaEvent)=>0;
        internal bool Wait(int milliseconds)=>_ready.Wait(milliseconds);
        internal void Take(out int status,out uint stream,out uint flags,out IntPtr sample)
        {
            lock(_gate)
            {
                if(!_hasResult)throw new InvalidOperationException("No reader result.");
                status=_status;stream=_stream;flags=_flags;sample=_sample;_sample=IntPtr.Zero;_hasResult=false;_ready.Reset();
            }
        }
        internal void Cancel()
        {
            lock(_gate){_accept=false;_hasResult=false;MfNative.Release(ref _sample);_ready.Reset();}
        }
        internal bool WaitForFlush(int milliseconds)=>_flushed.Wait(milliseconds);
        public void Dispose()
        {
            lock(_gate)
            {
                if(_disposed)return;
                Cancel();_disposed=true;_ready.Dispose();_flushed.Dispose();
            }
        }
    }
}
