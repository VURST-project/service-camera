using System;
using System.Collections.Generic;
using UnityEngine;
using Vurst.PluginSdk;

namespace Vurst.Camera
{
    /// <summary>Unity main-thread webcam adapter. Default state is stopped. No disk or network IO.</summary>
    public sealed class WebCamTextureDriver : ICameraDriver
    {
        WebCamTexture _texture;
        Color32[] _pixels;
        byte[] _rgba;
        long _sequence;
        int _lastFrame = -1;
        bool _disposed;
        readonly int _width, _height, _fps;
        public WebCamTextureDriver(int width = 640, int height = 480, int fps = 30)
        {
            if (width <= 0 || height <= 0 || fps <= 0) throw new ArgumentOutOfRangeException();
            _width=width; _height=height; _fps=fps;
        }
        public bool IsRunning => !_disposed && _texture != null && _texture.isPlaying;
        public IReadOnlyList<CameraDevice> ListDevices()
        {
            var result = new List<CameraDevice>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var device in WebCamTexture.devices)
                if (seen.Add(device.name)) result.Add(new CameraDevice(device.name,device.name));
            return result;
        }
        public bool TryStart(string deviceId)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WebCamTextureDriver));
            if (IsRunning) return true;
            bool available = false;
            foreach (var device in WebCamTexture.devices) if (device.name == deviceId) available = true;
            if (!available) return false;
            Stop();
            try
            {
                _texture = new WebCamTexture(deviceId,_width,_height,_fps);
                _texture.Play();
                _lastFrame = -1;
                if (IsRunning) return true;
                Stop();
                return false;
            }
            catch { Stop(); throw; }
        }
        public bool TryReadFrame(out CameraFrame frame)
        {
            frame = null;
            if (!IsRunning || !_texture.didUpdateThisFrame || _texture.width <= 16 || _texture.height <= 16 ||
                _lastFrame == Time.frameCount) return false;
            int width = _texture.width, height = _texture.height;
            if (width > 8192 || height > 8192) throw new InvalidOperationException("Unsupported input frame dimensions.");
            int count = width * height;
            if (_pixels == null || _pixels.Length != count)
            {
                _pixels = new Color32[count]; _rgba = new byte[count*4];
            }
            _pixels = _texture.GetPixels32(_pixels);
            for (int i=0;i<count;i++)
            {
                int j=i*4; var pixel = _pixels[i];
                _rgba[j]=pixel.r; _rgba[j+1]=pixel.g; _rgba[j+2]=pixel.b; _rgba[j+3]=pixel.a;
            }
            _lastFrame = Time.frameCount;
            int rotation = ((_texture.videoRotationAngle % 360) + 360) % 360;
            frame = new CameraFrame(width,height,rotation,_texture.videoVerticallyMirrored,
                _sequence++,Time.realtimeSinceStartupAsDouble,_rgba);
            return true;
        }
        public void Stop()
        {
            if (_texture) { _texture.Stop(); UnityEngine.Object.Destroy(_texture); }
            _texture=null; _pixels=null; _rgba=null;
        }
        public void Dispose() { if (_disposed) return; Stop(); _disposed=true; }
    }
}
