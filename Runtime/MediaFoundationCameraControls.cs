using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Vurst.Camera
{
    /// <summary>Windows SDK KS property descriptions only; never infer a range/default from units or resolution.</summary>
    internal static class KsControlRange
    {
        internal static bool Read(ReadOnlySpan<byte> data,bool requireGetSet,out int minimum,out int maximum,out int step,out int? defaultValue)
        {
            minimum=maximum=step=0;defaultValue=null;
            if(data.Length<40)return false;
            uint size=U(data,4), count=U(data,32);
            if(size<40||size>data.Length||count>64||(requireGetSet&&(U(data,0)&3)!=3))return false;
            int offset=40;bool range=false;
            for(int i=0;i<count;i++)
            {
                if(offset>size-16)return false;
                uint kind=U(data,offset), memberSize=U(data,offset+4), members=U(data,offset+8), flags=U(data,offset+12);
                offset+=16;
                long length=(long)memberSize*members;
                if(length<0||length>size-offset)return false;
                // Multiple separate ranges or valid-value lists cannot safely be represented as a slider.
                if(kind==1||kind==2)
                {
                    if(range||members!=1||(kind==1&&memberSize!=8)||(kind==2&&memberSize!=16))return false;
                    if(kind==1){minimum=I(data,offset);maximum=I(data,offset+4);step=1;}
                    else {step=I(data,offset);minimum=I(data,offset+8);maximum=I(data,offset+12);}
                    range=minimum<=maximum&&step>0;
                    if(!range)return false;
                }
                else if(kind==3&&(flags&1)!=0)
                {
                    if(defaultValue.HasValue||members!=1||memberSize!=4)return false;
                    defaultValue=I(data,offset);
                }
                else if(kind==3&&requireGetSet)return false;
                offset+=(int)length;
            }
            return requireGetSet?range:defaultValue.HasValue;
        }
        static uint U(ReadOnlySpan<byte> b,int o)=>BinaryPrimitives.ReadUInt32LittleEndian(b.Slice(o,4));
        static int I(ReadOnlySpan<byte> b,int o)=>BinaryPrimitives.ReadInt32LittleEndian(b.Slice(o,4));
    }

    /// <summary>Acquire only optional interfaces on the already-open media source. All COM calls and release
    /// happen on its owning capture worker. IKsControl is the MF-supported path; compatible IAM interfaces on
    /// that same source are optional fallback, never a second capture filter.</summary>
    internal sealed class MfCameraControls : ICameraControlBackend
    {
        static readonly Guid KsId=new Guid("28F54685-06FD-11D2-B27A-00A0C9223196");
        static readonly Guid CameraId=new Guid("C6E13370-30AC-11D0-A18C-00A0C9118956");
        static readonly Guid VideoId=new Guid("C6E13360-30AC-11D0-A18C-00A0C9118956");
        const int Get=1,Set=2,BasicSupport=0x200,DefaultValues=0x10000;
        IntPtr _ks,_camera,_video;
        readonly Dictionary<CameraControlKind,bool> _usingKs=new Dictionary<CameraControlKind,bool>();
        internal MfCameraControls(IntPtr source)
        {
            try
            {
                _ks=Query(source,KsId);_camera=Query(source,CameraId);_video=Query(source,VideoId);
            }
            catch(Exception){Dispose();}
        }
        static IntPtr Query(IntPtr source,Guid id)
        {
            if(source==IntPtr.Zero)return IntPtr.Zero;
            return Marshal.QueryInterface(source,ref id,out var p)>=0?p:IntPtr.Zero;
        }
        static T Fn<T>(IntPtr p,int slot) where T:Delegate=>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p),slot*IntPtr.Size));
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int KsProperty(IntPtr p,IntPtr property,uint propLength,IntPtr data,uint dataLength,out uint returned);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AmRange(IntPtr p,int property,out int minimum,out int maximum,out int step,out int defaultValue,out int flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AmGet(IntPtr p,int property,out int value,out int flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AmSet(IntPtr p,int property,int value,int flags);

        static bool Property(CameraControlKind kind,out Guid group,out int property)
        {
            group=CameraId;
            switch(kind)
            {
                case CameraControlKind.Pan:property=0;return true;
                case CameraControlKind.Tilt:property=1;return true;
                case CameraControlKind.Roll:property=2;return true;
                case CameraControlKind.Zoom:property=3;return true;
                case CameraControlKind.Exposure:property=4;return true;
                case CameraControlKind.Iris:property=5;return true;
                case CameraControlKind.Focus:property=6;return true;
            }
            group=VideoId;
            switch(kind)
            {
                case CameraControlKind.Brightness:property=0;return true;
                case CameraControlKind.Contrast:property=1;return true;
                case CameraControlKind.Hue:property=2;return true;
                case CameraControlKind.Saturation:property=3;return true;
                case CameraControlKind.Sharpness:property=4;return true;
                case CameraControlKind.Gamma:property=5;return true;
                case CameraControlKind.WhiteBalance:property=7;return true;
                case CameraControlKind.BacklightCompensation:property=8;return true;
                case CameraControlKind.Gain:property=9;return true;
            }
            property=0;return false;
        }
        IntPtr Am(Guid group)=>group==CameraId?_camera:_video;
        // KSPROPERTY is 24 bytes. KSPROPERTY_CAMERACONTROL_S / VIDEOPROCAMP_S have three
        // 32-bit values at offsets 24,28,32 and end padding on the Windows ABI.
        static byte[] Header(Guid group,int property,int operation,int size=24,int value=0,int mode=0)
        {
            var b=new byte[size];group.ToByteArray().CopyTo(b,0);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16),property);
            BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(20),operation);
            if(size>=36){BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(24),value);BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(28),mode);}
            return b;
        }
        bool Ks(byte[] property,byte[] data,out int length)
        {
            length=0;if(_ks==IntPtr.Zero)return false;
            var p=GCHandle.Alloc(property,GCHandleType.Pinned);
            var d=GCHandle.Alloc(data,GCHandleType.Pinned);
            try
            {
                int hr=Fn<KsProperty>(_ks,3)(_ks,p.AddrOfPinnedObject(),(uint)property.Length,d.AddrOfPinnedObject(),(uint)data.Length,out uint returned);
                if(hr<0||returned>data.Length)return false;
                length=(int)returned;return true;
            }
            finally{d.Free();p.Free();}
        }
        bool ReadKs(Guid group,int property,out int value,out int flags,out int caps)
        {
            value=flags=caps=0;
            var input=Header(group,property,Get,40);var data=(byte[])input.Clone();
            if(!Ks(input,data,out int length)||length<36)return false;
            value=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24));flags=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(28));caps=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(32));
            return true;
        }
        static CameraControlMode Mode(int flags)
        {
            if((flags&3)==1)return CameraControlMode.Auto;
            if((flags&3)==2)return CameraControlMode.Manual;
            throw new ArgumentException("Unknown camera control mode.");
        }
        bool DiscoverKs(CameraControlKind kind,Guid group,int property,out CameraControlInfo info)
        {
            info=default;
            if(_ks==IntPtr.Zero)return false;
            var basic=new byte[4096];
            if(!Ks(Header(group,property,BasicSupport),basic,out int len)||
                !KsControlRange.Read(basic.AsSpan(0,len),true,out int min,out int max,out int step,out int? def))return false;
            if(!def.HasValue)
            {
                var defaults=new byte[4096];
                if(!Ks(Header(group,property,DefaultValues),defaults,out len)||
                    !KsControlRange.Read(defaults.AsSpan(0,len),false,out _,out _,out _,out def))return false;
            }
            if(!def.HasValue||!ReadKs(group,property,out int value,out int flags,out int caps))return false;
            info=new CameraControlInfo(kind,min,max,step,def.Value,value,Mode(flags),(caps&1)!=0,(caps&2)!=0);return true;
        }
        bool DiscoverAm(CameraControlKind kind,Guid group,int property,out CameraControlInfo info)
        {
            info=default;var p=Am(group);if(p==IntPtr.Zero)return false;
            if(Fn<AmRange>(p,3)(p,property,out int min,out int max,out int step,out int def,out int caps)<0||
                Fn<AmGet>(p,5)(p,property,out int value,out int flags)<0)return false;
            info=new CameraControlInfo(kind,min,max,step,def,value,Mode(flags),(caps&1)!=0,(caps&2)!=0);return true;
        }
        public bool TryDiscover(CameraControlKind kind,out CameraControlInfo control)
        {
            control=default;if(!Property(kind,out var group,out int property))return false;
            try{if(DiscoverKs(kind,group,property,out control)){_usingKs[kind]=true;return true;}}catch(Exception){}
            try{if(DiscoverAm(kind,group,property,out control)){_usingKs[kind]=false;return true;}}catch(Exception){}
            return false;
        }
        public bool TrySet(CameraControlInfo control,int value,CameraControlMode mode,out CameraControlInfo readback)
        {
            readback=default;
            if(!_usingKs.TryGetValue(control.Kind,out bool ks)||!Property(control.Kind,out var group,out int property)||
                !control.TryNormalize(value,mode,out int normalized))return false;
            int actual,flags;
            if(ks)
            {
                var command=Header(group,property,Set,40,normalized,(int)mode);
                var data=(byte[])command.Clone();
                if(!Ks(command,data,out _)||!ReadKs(group,property,out actual,out flags,out _))return false;
            }
            else
            {
                var p=Am(group);
                if(p==IntPtr.Zero||Fn<AmSet>(p,4)(p,property,normalized,(int)mode)<0||
                    Fn<AmGet>(p,5)(p,property,out actual,out flags)<0)return false;
            }
            readback=control.Readback(actual,Mode(flags));return true;
        }
        public void Dispose()
        {
            MfNative.Release(ref _ks);MfNative.Release(ref _camera);MfNative.Release(ref _video);
        }
    }
}
