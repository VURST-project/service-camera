using System;
using System.Collections.Generic;
using Vurst.PluginSdk;

namespace Vurst.Camera
{
    /// <summary>Driver boundary. Implementations own device and buffer lifecycle.</summary>
    public interface ICameraDriver : IDisposable
    {
        bool IsRunning { get; }
        IReadOnlyList<CameraDevice> ListDevices();
        bool TryStart(string deviceId);
        bool TryReadFrame(out CameraFrame frame);
        void Stop();
    }

    public sealed class CameraService : ICameraService, ICameraControlProvider
    {
        readonly ICameraDriver _driver;
        readonly ServicePipeline<CameraFrame> _pipeline;
        string _deviceId;
        bool _disposed;
        public ServiceDescriptor Descriptor { get; } = new ServiceDescriptor(
            "vurst.camera.local", new Version(0,1,0), new Version(0,1,0), "camera.rgba8");
        public bool IsRunning => !_disposed && _driver.IsRunning;
        public CameraIntrinsics? Intrinsics => IsRunning ? (_driver as ICameraMetadataProvider)?.Intrinsics : null;
        public string CameraProviderName => IsRunning ? (_driver as ICameraMetadataProvider)?.CameraProviderName ?? "Camera" : "";
        public string CameraStatus => (_driver as ICameraStatusProvider)?.CameraStatus ?? (IsRunning ? "Camera active" : "Camera off");
        public bool IsStopping => (_driver as ICameraStatusProvider)?.IsStopping ?? false;
        public IReadOnlyList<CameraControlInfo> Controls => IsRunning ? (_driver as ICameraControlProvider)?.Controls ?? Array.Empty<CameraControlInfo>() : Array.Empty<CameraControlInfo>();
        public string ControlStatus => IsRunning ? (_driver as ICameraControlProvider)?.ControlStatus ?? "Camera controls unavailable" : "Camera controls unavailable";
        public bool TrySetControl(CameraControlKind kind,int value,CameraControlMode mode)=>
            IsRunning&&(_driver as ICameraControlProvider)?.TrySetControl(kind,value,mode)==true;
        public CameraService(ICameraDriver driver, ServicePipeline<CameraFrame> pipeline = null)
        {
            _driver = driver ?? throw new ArgumentNullException(nameof(driver));
            _pipeline = pipeline ?? new ServicePipeline<CameraFrame>(
                new[] { new PipelineStage<CameraFrame>("passthrough", x => x) });
        }
        public IReadOnlyList<CameraDevice> ListDevices() { EnsureAlive(); return _driver.ListDevices(); }
        public void SelectDevice(string id)
        {
            EnsureAlive();
            if (IsRunning) throw new InvalidOperationException("Stop capture before changing device.");
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Device ID required.");
            _deviceId = id;
        }
        public bool TryStart()
        {
            EnsureAlive();
            if (IsRunning) return true;
            if (_deviceId == null) return false;
            return _driver.TryStart(_deviceId);
        }
        public bool TryReadFrame(out CameraFrame frame)
        {
            frame = null;
            if (!IsRunning || !_driver.TryReadFrame(out var input) || input == null) return false;
            frame = _pipeline.Execute(input);
            return frame != null;
        }
        public void Stop() { if (!_disposed) _driver.Stop(); }
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _driver.Stop(); } finally { _driver.Dispose(); }
        }
        void EnsureAlive() { if (_disposed) throw new ObjectDisposedException(nameof(CameraService)); }
    }
}
