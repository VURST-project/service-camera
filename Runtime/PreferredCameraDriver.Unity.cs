using UnityEngine;

namespace Vurst.Camera
{
    public sealed partial class PreferredCameraDriver
    {
        /// <summary>Unity caller owns enumeration, fallback, and lifecycle on its main thread.</summary>
        public PreferredCameraDriver(int width=640,int height=480,int fps=30)
            :this(new WindowsMediaFoundationCameraDriver(width,height,fps,()=>Time.realtimeSinceStartupAsDouble),
                new WebCamTextureDriver(width,height,fps)){}
    }
}
