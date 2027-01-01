using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Vurst.Camera;
using Vurst.PluginSdk;

internal static class CameraControlTests
{
    internal static int Run()
    {
        int checks=0;
        void Check(bool ok,string label){if(!ok)throw new Exception(label);checks++;}
        var range=Description(true);
        Check(KsControlRange.Read(range,true,out int min,out int max,out int step,out int? def)&&min==-10&&max==0&&step==2&&!def.HasValue,"KS signed stepping range");
        var defaults=Description(false);
        Check(KsControlRange.Read(defaults,false,out _,out _,out _,out var defaultRead)&&defaultRead==-6,"KS reported default");
        Check(!KsControlRange.Read(range.AsSpan(0,range.Length-1),true,out _,out _,out _,out _),"KS rejects truncated description");
        var invalid=(byte[])range.Clone();Write(invalid,56,0);
        Check(!KsControlRange.Read(invalid,true,out _,out _,out _,out _),"KS rejects zero step");
        invalid=(byte[])range.Clone();Write(invalid,0,1);
        Check(!KsControlRange.Read(invalid,true,out _,out _,out _,out _),"KS rejects read-only control");
        invalid=(byte[])range.Clone();Write(invalid,48,int.MaxValue);
        Check(!KsControlRange.Read(invalid,true,out _,out _,out _,out _),"KS rejects invalid count");

        var mailbox=new CameraControlMailbox();using var fake=new FakeBackend();
        Check(mailbox.Controls.Count==0&&!mailbox.TrySet(CameraControlKind.Exposure,-4,CameraControlMode.Manual),"off hides capabilities");
        mailbox.Start();
        for(int i=0;i<32;i++)mailbox.Step(fake);
        Check(mailbox.Controls.Count==1&&fake.Writes==0,"discovery read only");
        var before=mailbox.Controls;
        Check(!mailbox.TrySet(CameraControlKind.Focus,0,CameraControlMode.Manual)&&!mailbox.TrySet(CameraControlKind.Exposure,100,CameraControlMode.Manual),"unsupported/out of range rejected");
        Check(mailbox.TrySet(CameraControlKind.Exposure,-7,CameraControlMode.Manual)&&mailbox.TrySet(CameraControlKind.Exposure,-3,CameraControlMode.Manual)&&fake.Writes==0,"accepted UI request queues without invoking backend");
        mailbox.Step(fake);
        Check(fake.Writes==1&&mailbox.Controls[0].Value==-2&&before[0].Value==-6,"latest coalesced and rounded, immutable snapshot");
        Check(mailbox.TrySet(CameraControlKind.Exposure,-8,CameraControlMode.Auto),"auto queue");
        mailbox.Step(fake);
        Check(mailbox.Controls[0].Mode==CameraControlMode.Auto&&mailbox.Controls[0].Value==-6&&mailbox.Status=="Camera control applied","confirmed auto readback");
        fake.Reject=true;
        mailbox.TrySet(CameraControlKind.Exposure,-4,CameraControlMode.Manual);mailbox.Step(fake);
        Check(mailbox.Controls[0].Mode==CameraControlMode.Auto&&mailbox.Status.Contains("rejected"),"failed write preserves readback");
        fake.Reject=false;
        fake.Stop=mailbox.Stop;
        mailbox.TrySet(CameraControlKind.Exposure,-4,CameraControlMode.Manual);mailbox.Step(fake);
        Check(mailbox.Controls.Count==0&&!mailbox.TrySet(CameraControlKind.Exposure,-4,CameraControlMode.Manual),"in-flight result cannot publish after stop");
        mailbox.Start();for(int i=0;i<32;i++)mailbox.Step(fake);
        int writes=fake.Writes;mailbox.Step(fake);
        Check(fake.Writes==writes,"new session never applies old requests");
        mailbox.TrySet(CameraControlKind.Exposure,-4,CameraControlMode.Manual);mailbox.Stop();mailbox.Step(fake);
        Check(fake.Writes==writes&&mailbox.Controls.Count==0,"stop discards queued writes");

        var native=new FakeProvider();var legacy=new FakeProvider();
        using(var preferred=new PreferredCameraDriver(native,legacy))
        using(var service=new CameraService(preferred))
        {
            var device=service.ListDevices()[0];service.SelectDevice(device.Id);
            Check(service.Controls.Count==0&&!service.TrySetControl(CameraControlKind.Exposure,-4,CameraControlMode.Manual),"service off");
            Check(service.TryStart()&&service.Controls.Count==1&&service.TrySetControl(CameraControlKind.Exposure,-4,CameraControlMode.Manual)&&native.Writes==1&&legacy.Writes==0,"service routes native controls");
            native.Stop();
            Check(service.Controls.Count==0&&!service.TrySetControl(CameraControlKind.Exposure,-4,CameraControlMode.Manual),"native failure invalidates controls");
            Check(service.TryReadFrame(out _)&&service.CameraProviderName=="Unity WebCamTexture"&&service.Controls.Count==0&&legacy.Writes==0,"fallback does not expose native controls");
        }

        // Exercise exact unmanaged KsProperty call, UUID QI, ABI, range discovery and write readback.
        // This is a synthetic COM object, never an actual device or Media Foundation stream.
        if(OperatingSystem.IsWindows())
        {
            var source=new FakeKsSource();
            IntPtr ptr=Marshal.GetComInterfaceForObject(source,typeof(IFakeKsControl));
            try
            {
                using var backend=new MfCameraControls(ptr);
                Check(backend.TryDiscover(CameraControlKind.Exposure,out var info)&&info.Minimum==-10&&info.Maximum==0&&info.Step==2&&info.DefaultValue==-6&&info.Value==-6&&source.Writes==0,"synthetic KS control discovery ABI");
                Check(!backend.TryDiscover(CameraControlKind.Zoom,out _),"synthetic KS unsupported property");
                Check(backend.TrySet(info,-4,CameraControlMode.Manual,out var actual)&&actual.Value==-4&&source.Writes==1,"synthetic KS manual set/readback ABI");
                Check(backend.TrySet(actual,-4,CameraControlMode.Auto,out var auto)&&auto.Mode==CameraControlMode.Auto&&source.Writes==2,"synthetic KS auto mode ABI");
            }
            finally{Marshal.Release(ptr);}
        }
        return checks;
    }

    internal static byte[] Description(bool range)
    {
        byte[] b=new byte[range?72:60];
        Write(b,0,3);Write(b,4,b.Length);Write(b,32,1);
        Write(b,40,range?2:3);Write(b,44,range?16:4);Write(b,48,1);Write(b,52,range?0:1);
        if(range){Write(b,56,2);Write(b,64,-10);Write(b,68,0);}else Write(b,56,-6);
        return b;
    }
    static void Write(byte[] b,int offset,int value)=>BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(offset),value);
    sealed class FakeBackend : ICameraControlBackend
    {
        public int Writes;public bool Reject;public Action Stop;
        public bool TryDiscover(CameraControlKind kind,out CameraControlInfo info)
        {
            info=kind==CameraControlKind.Exposure?new CameraControlInfo(kind,-10,0,2,-6,-6,CameraControlMode.Manual,true,true):default;
            return kind==CameraControlKind.Exposure;
        }
        public bool TrySet(CameraControlInfo control,int value,CameraControlMode mode,out CameraControlInfo readback)
        {Writes++;readback=control.Readback(value,mode);Stop?.Invoke();return !Reject;}
        public void Dispose(){}
    }
    sealed class FakeProvider : ICameraDriver,ICameraControlProvider
    {
        public int Writes;
        public bool IsRunning{get;private set;}
        public IReadOnlyList<CameraDevice> ListDevices()=>new[]{new CameraDevice("test","Synthetic")};
        public bool TryStart(string id){IsRunning=true;return true;}
        public bool TryReadFrame(out CameraFrame frame){frame=IsRunning?new CameraFrame(1,1,0,false,1,0,new byte[4]):null;return frame!=null;}
        public void Stop()=>IsRunning=false;
        public void Dispose()=>Stop();
        public IReadOnlyList<CameraControlInfo> Controls=>new[]{new CameraControlInfo(CameraControlKind.Exposure,-10,0,2,-6,-6,CameraControlMode.Manual,true,true)};
        public string ControlStatus=>"Available";
        public bool TrySetControl(CameraControlKind kind,int value,CameraControlMode mode){Writes++;return true;}
    }
}

[ComVisible(true),Guid("28F54685-06FD-11D2-B27A-00A0C9223196"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IFakeKsControl
{
    [PreserveSig] int KsProperty(IntPtr property,uint propertyLength,IntPtr data,uint length,out uint returned);
}
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class FakeKsSource : IFakeKsControl
{
    int _value=-6,_mode=2;
    public int Writes{get;private set;}
    public int KsProperty(IntPtr property,uint propertyLength,IntPtr data,uint length,out uint returned)
    {
        returned=0;
        if(propertyLength<24)return unchecked((int)0x80070057);
        var bytes=new byte[16];Marshal.Copy(property,bytes,0,16);
        if(new Guid(bytes)!=new Guid("C6E13370-30AC-11D0-A18C-00A0C9118956")||Marshal.ReadInt32(property,16)!=4)return unchecked((int)0x80004005);
        int request=Marshal.ReadInt32(property,20);
        if(request==0x200||request==0x10000)
        {
            var response=CameraControlTests.Description(request==0x200);
            if(length<response.Length)return unchecked((int)0x800700EA);
            Marshal.Copy(response,0,data,response.Length);returned=(uint)response.Length;return 0;
        }
        if(request==1&&propertyLength>=36&&length>=36)
        {
            Marshal.WriteInt32(data,24,_value);Marshal.WriteInt32(data,28,_mode);Marshal.WriteInt32(data,32,3);returned=36;return 0;
        }
        if(request==2&&propertyLength>=36&&length>=36)
        {
            _value=Marshal.ReadInt32(data,24);_mode=Marshal.ReadInt32(data,28);Writes++;return 0;
        }
        return unchecked((int)0x80004005);
    }
}
