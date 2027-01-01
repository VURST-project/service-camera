using System;
using System.Collections.Generic;
using Vurst.Camera;
using Vurst.PluginSdk;

var d = new FakeDriver(); int pre=0, post=0;
using var s = new CameraService(d,new ServicePipeline<CameraFrame>(new[]{
    new PipelineStage<CameraFrame>("frame",f=>f, new Func<CameraFrame,CameraFrame>[] {f=>{pre++;return f;}},
    new Func<CameraFrame,CameraFrame>[] {f=>{post++;return f;}})}));
Require(!s.IsRunning && !s.TryStart() && d.Starts==0,"explicit selection");
Require(s.ListDevices().Count==1,"enumeration");
s.SelectDevice("test"); Require(s.TryStart() && s.TryStart() && d.Starts==1,"start idempotent");
Require(s.TryReadFrame(out var f) && f.Sequence==1 && pre==1&&post==1,"pipeline");
try { s.SelectDevice("other"); throw new Exception("running selection accepted"); } catch(InvalidOperationException){}
s.Stop(); Require(!s.TryReadFrame(out _) && !s.IsRunning,"stop prevents reads");
s.Dispose(); Require(d.Disposed && !s.IsRunning,"dispose");
Console.WriteLine("7 camera service checks passed; "+NativeCameraTests.Run()+" native/fallback checks passed; "+CameraControlTests.Run()+" device-control checks passed");
// Explicit local opt-in only; never run this in CI. Frames are not stored or printed.
if(Array.IndexOf(args,"--live-cycle")>=0)
{
    var clock=System.Diagnostics.Stopwatch.StartNew();
    using var camera=new WindowsMediaFoundationCameraDriver(640,480,30,()=>clock.Elapsed.TotalSeconds);
    var devices=camera.ListDevices();
    string id=Environment.GetEnvironmentVariable("VURST_TEST_CAMERA_ID");
    if(string.IsNullOrWhiteSpace(id)&&devices.Count==1)id=devices[0].Id;
    Require(!string.IsNullOrWhiteSpace(id),"Select explicit camera for live test");
    for(int i=0;i<3;i++)
    {
        Require(camera.TryStart(id),"Live device start accepted");
        var until=clock.Elapsed.TotalSeconds+8;
        int frames=0;
        while(camera.IsRunning&&clock.Elapsed.TotalSeconds<until&&frames<8)
        {
            if(camera.TryReadFrame(out var _))frames++;
            System.Threading.Thread.Sleep(15);
        }
        camera.Stop();
        Require(!camera.IsRunning&&!camera.TryReadFrame(out _),"No frame after stop");
        Require(System.Threading.SpinWait.SpinUntil(()=>!camera.Busy,6000),"Live camera release fence");
        Require(frames>=8,"Live frames received");
        Console.WriteLine("LIVE_CAMERA_CYCLE_PASS "+(i+1));
    }
}
static void Require(bool pass,string name){if(!pass) throw new Exception(name);}
sealed class FakeDriver : ICameraDriver
{
    public bool IsRunning{get;private set;} public int Starts{get;private set;} public bool Disposed{get;private set;}
    public IReadOnlyList<CameraDevice> ListDevices()=>new[]{new CameraDevice("test","Synthetic")};
    public bool TryStart(string id){Starts++;return IsRunning=id=="test";}
    public bool TryReadFrame(out CameraFrame frame){frame=IsRunning?new CameraFrame(1,1,0,false,1,0,new byte[4]):null;return frame!=null;}
    public void Stop()=>IsRunning=false;
    public void Dispose()=>Disposed=true;
}
