using System;
using System.Buffers.Binary;

namespace Vurst.Camera
{
    public enum CameraIntrinsicsSource { Stream, Sample }
    /// <summary>Driver-reported pinhole model, in upright image pixel coordinates. FOV is undistorted, not inferred from resolution.</summary>
    public readonly struct CameraIntrinsics : IEquatable<CameraIntrinsics>
    {
        public int Width { get; }
        public int Height { get; }
        public float FocalLengthX { get; }
        public float FocalLengthY { get; }
        public float PrincipalPointX { get; }
        public float PrincipalPointY { get; }
        public CameraIntrinsicsSource Source { get; }
        public float HorizontalFov => Angle(Width, PrincipalPointX, FocalLengthX);
        public float VerticalFov => Angle(Height, PrincipalPointY, FocalLengthY);
        static float Angle(int size,float center,float focal) => (float)((Math.Atan2(center + .5, focal) +
            Math.Atan2(size - .5 - center, focal)) * 180 / Math.PI);
        public CameraIntrinsics(int width,int height,float fx,float fy,float cx,float cy,CameraIntrinsicsSource source)
        {
            if(width<=0 || width>8192 || height<=0 || height>8192 || !Finite(fx) || !Finite(fy) ||
                !Finite(cx) || !Finite(cy) || fx<=0 || fy<=0 || cx<-.5f || cx>width-.5f ||
                cy<-.5f || cy>height-.5f) throw new ArgumentException("Invalid pinhole camera intrinsics.");
            Width=width;Height=height;FocalLengthX=fx;FocalLengthY=fy;PrincipalPointX=cx;PrincipalPointY=cy;Source=source;
        }
        internal CameraIntrinsics Rotate(int deg)
        {
            switch(deg)
            {
                case 90: return new CameraIntrinsics(Height,Width,FocalLengthY,FocalLengthX,Height-1-PrincipalPointY,PrincipalPointX,Source);
                case 180: return new CameraIntrinsics(Width,Height,FocalLengthX,FocalLengthY,Width-1-PrincipalPointX,Height-1-PrincipalPointY,Source);
                case 270: return new CameraIntrinsics(Height,Width,FocalLengthY,FocalLengthX,PrincipalPointY,Width-1-PrincipalPointX,Source);
                default: return this;
            }
        }
        static bool Finite(float x)=> !float.IsNaN(x)&&!float.IsInfinity(x);
        public bool Equals(CameraIntrinsics other)=>Width==other.Width&&Height==other.Height&&
            FocalLengthX==other.FocalLengthX&&FocalLengthY==other.FocalLengthY&&
            PrincipalPointX==other.PrincipalPointX&&PrincipalPointY==other.PrincipalPointY&&Source==other.Source;
        public override bool Equals(object other)=>other is CameraIntrinsics i&&Equals(i);
        public override int GetHashCode()=>Width^Height^FocalLengthX.GetHashCode()^FocalLengthY.GetHashCode()^
            PrincipalPointX.GetHashCode()^PrincipalPointY.GetHashCode()^(int)Source;
    }

    /// <summary>Optional driver metadata. Existing SDK frame and camera service interfaces are unchanged.</summary>
    public interface ICameraMetadataProvider
    {
        CameraIntrinsics? Intrinsics { get; }
        string CameraProviderName { get; }
    }

    internal static class PinholeIntrinsics
    {
        // SDK mfapi.h: uint count then array of {uint Width, Height; float2 FocalLength,
        // PrincipalPoint; five distortion coefficients}. All fields have four-byte alignment.
        const int Size=44;
        internal static CameraIntrinsics? Read(ReadOnlySpan<byte> blob,int width,int height,int rotation,CameraIntrinsicsSource source)
        {
            if(blob.Length<4)return null;
            uint count=BinaryPrimitives.ReadUInt32LittleEndian(blob);
            if(count==0||count>256||blob.Length!=4+count*Size)return null;
            if(source==CameraIntrinsicsSource.Sample&&count!=1)return null;
            for(int i=0;i<count;i++)
            {
                var model=blob.Slice(4+i*Size,Size);
                if(BinaryPrimitives.ReadUInt32LittleEndian(model)!=(uint)width||
                    BinaryPrimitives.ReadUInt32LittleEndian(model.Slice(4))!=(uint)height)continue;
                try
                {
                    return new CameraIntrinsics(width,height,F(model.Slice(8)),F(model.Slice(12)),
                        F(model.Slice(16)),F(model.Slice(20)),source).Rotate(rotation);
                }
                catch(ArgumentException) { return null; }
            }
            // Conservative: never infer an intrinsics model or rescale an unmatched format.
            return null;
        }
        static float F(ReadOnlySpan<byte> b)=>BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(b));
    }
}
