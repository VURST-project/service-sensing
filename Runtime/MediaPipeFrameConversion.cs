using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using Vurst.PluginSdk;

namespace Vurst.Sensing
{
    // Shared stateless conversion only: each service owns its native image buffer and graph.
    internal static class MediaPipeFrameConversion
    {
        // The upstream result is hip-centered metric world coordinates with depth away from the
        // camera. Both sets retain the upright image's orientation and anatomical index order.
        internal static SensedBody CopyBody(PoseLandmarkerResult result)
        {
            if(result.poseLandmarks==null||result.poseWorldLandmarks==null||
                result.poseLandmarks.Count==0||result.poseWorldLandmarks.Count==0)return null;
            var image=result.poseLandmarks[0].landmarks;
            var world=result.poseWorldLandmarks[0].landmarks;
            if(image==null||world==null||image.Count!=SensedBody.LandmarkCount||world.Count!=SensedBody.LandmarkCount)return null;
            var imagePoints=new SensingBodyPoint[SensedBody.LandmarkCount];
            var worldPoints=new SensingBodyPoint[SensedBody.LandmarkCount];
            bool Finite(float v)=>!float.IsNaN(v)&&!float.IsInfinity(v);
            float? Probability(float? v)=>v.HasValue&&Finite(v.Value)&&v.Value>=0&&v.Value<=1?v:null;
            for(int i=0;i<SensedBody.LandmarkCount;i++)
            {
                var p=image[i];var q=world[i];
                if(!Finite(p.x)||!Finite(p.y)||!Finite(p.z)||!Finite(q.x)||!Finite(q.y)||!Finite(q.z))return null;
                imagePoints[i]=new SensingBodyPoint(new SensingPoint(p.x,p.y,p.z),Probability(p.visibility),Probability(p.presence));
                worldPoints[i]=new SensingBodyPoint(new SensingPoint(q.x,q.y,q.z),Probability(q.visibility),Probability(q.presence));
            }
            return new SensedBody(imagePoints,worldPoints);
        }

        internal static unsafe void CopyUpright(CameraFrame input,NativeArray<byte> pixels,int outputWidth,int outputHeight)
        {
            var destination=new Span<byte>(NativeArrayUnsafeUtility.GetUnsafePtr(pixels),pixels.Length);
            var rgba=input.Rgba;
            int w=input.Width,h=input.Height;
            bool swap=input.RotationDegrees==90||input.RotationDegrees==270;
            int fullWidth=swap?h:w,fullHeight=swap?w:h;
            if(outputWidth!=fullWidth||outputHeight!=fullHeight)
            {
                for(int y=0;y<outputHeight;y++)
                for(int x=0;x<outputWidth;x++)
                {
                    int dx=x*fullWidth/outputWidth,dy=y*fullHeight/outputHeight;
                    int sx=dx,sy=dy;
                    switch(input.RotationDegrees)
                    {
                        case 90:sx=dy;sy=h-1-dx;break;
                        case 180:sx=w-1-dx;sy=h-1-dy;break;
                        case 270:sx=w-1-dy;sy=dx;break;
                    }
                    sy=input.VerticallyMirrored?sy:h-1-sy;
                    rgba.Slice((sy*w+sx)*4,4).CopyTo(destination.Slice((y*outputWidth+x)*4,4));
                }
                return;
            }
            // Common webcam orientation: one contiguous row copy rather than one managed loop per pixel.
            if(input.RotationDegrees==0)
            {
                int stride=w*4;
                if(input.VerticallyMirrored){rgba.CopyTo(destination);return;}
                for(int y=0;y<h;y++)rgba.Slice((h-1-y)*stride,stride).CopyTo(destination.Slice(y*stride,stride));
                return;
            }
            for(int y=0;y<h;y++)
            for(int x=0;x<w;x++)
            {
                int sy=input.VerticallyMirrored?y:h-1-y,dx=x,dy=y;
                switch(input.RotationDegrees)
                {
                    case 90:dx=h-1-y;dy=x;break;
                    case 180:dx=w-1-x;dy=h-1-y;break;
                    case 270:dx=y;dy=w-1-x;break;
                }
                int a=(sy*w+x)*4,b=(dy*outputWidth+dx)*4;
                rgba.Slice(a,4).CopyTo(destination.Slice(b,4));
            }
        }
    }
}
