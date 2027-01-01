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
Console.WriteLine("7 camera service checks passed; "+NativeCameraTests.Run()+" native/fallback checks passed");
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
