using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Mediapipe;
using Mediapipe.Tasks.Core;
using Mediapipe.Tasks.Vision.Core;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using Mediapipe.Tasks.Vision.HandLandmarker;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using Vurst.PluginSdk;

namespace Vurst.Sensing
{
    /// <summary>Explicit frame consumer; CPU inference synchronously on the caller's thread.
    /// Input follows Unity camera-driver bottom-up row ordering. No device access or media retention.</summary>
    public sealed class MediaPipeSensingService : ISensingService
    {
        readonly string _faceModel, _handModel, _poseModel;
        readonly int _maxInputEdge;
        readonly ServicePipeline<SensingFrame> _pipeline;
        FaceLandmarker _face;
        HandLandmarker _hands;
        PoseLandmarker _pose;
        long _lastSequence = -1, _lastMillis = -1;
        bool _disposed;
        NativeArray<byte> _pixels;
        public ServiceDescriptor Descriptor { get; } = new ServiceDescriptor("vurst.sensing.mediapipe",
            new Version(0,1,0), new Version(0,1,0), "sensing.face-hands");
        public bool IsRunning => !_disposed && _face != null && _hands != null && (_poseModel == null || _pose != null);
        public MediaPipeSensingService(string faceModel,string handModel,ServicePipeline<SensingFrame> pipeline=null)
            : this(faceModel,handModel,pipeline,0) {}
        public MediaPipeSensingService(string faceModel,string handModel,ServicePipeline<SensingFrame> pipeline,int maxInputEdge)
            : this(faceModel,handModel,pipeline,maxInputEdge,null) {}
        /// <summary>Supply an explicit Pose Landmarker model to enable optional body inference. Null leaves it disabled.</summary>
        public MediaPipeSensingService(string faceModel,string handModel,ServicePipeline<SensingFrame> pipeline,int maxInputEdge,string poseModelPath)
        {
            if(maxInputEdge<0||maxInputEdge>8192)throw new ArgumentOutOfRangeException(nameof(maxInputEdge));
            _maxInputEdge=maxInputEdge;
            _faceModel = faceModel ?? throw new ArgumentNullException(nameof(faceModel));
            _handModel = handModel ?? throw new ArgumentNullException(nameof(handModel));
            _poseModel = poseModelPath;
            _pipeline = pipeline ?? new ServicePipeline<SensingFrame>(
                new[]{new PipelineStage<SensingFrame>("passthrough", frame => frame)});
        }
        public bool TryStart()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MediaPipeSensingService));
            if (IsRunning) return true;
            if (!File.Exists(_faceModel) || !File.Exists(_handModel) || (_poseModel!=null&&!File.Exists(_poseModel))) return false;
            try
            {
                _face = FaceLandmarker.CreateFromOptions(new FaceLandmarkerOptions(
                    new BaseOptions(modelAssetBuffer: File.ReadAllBytes(_faceModel)),
                    runningMode: RunningMode.VIDEO, numFaces:1, outputFaceBlendshapes:true, outputFaceTransformationMatrixes:true));
                _hands = HandLandmarker.CreateFromOptions(new HandLandmarkerOptions(
                    new BaseOptions(modelAssetBuffer: File.ReadAllBytes(_handModel)),
                    runningMode: RunningMode.VIDEO, numHands:2));
                if(_poseModel!=null)
                    _pose=PoseLandmarker.CreateFromOptions(new PoseLandmarkerOptions(
                        new BaseOptions(modelAssetBuffer:File.ReadAllBytes(_poseModel)),
                        runningMode:RunningMode.VIDEO,numPoses:1,outputSegmentationMasks:false));
                return true;
            }
            catch { Stop(); throw; }
        }
        public bool TryProcess(CameraFrame input, out SensingFrame result)
        {
            result = null;
            if (!IsRunning || input == null || input.Sequence <= _lastSequence) return false;
            long millis = checked((long)(input.TimestampSeconds * 1000));
            if (millis <= _lastMillis) millis = checked(_lastMillis + 1);
            int w = input.Width, h = input.Height;
            bool swap = input.RotationDegrees == 90 || input.RotationDegrees == 270;
            int ow=swap?h:w,oh=swap?w:h;
            int longEdge=Math.Max(ow,oh);
            if(_maxInputEdge>0&&longEdge>_maxInputEdge)
            {
                ow=Math.Max(1,(int)((long)ow*_maxInputEdge/longEdge));
                oh=Math.Max(1,(int)((long)oh*_maxInputEdge/longEdge));
            }
            int length=checked(ow*oh*4);
            if(!_pixels.IsCreated||_pixels.Length!=length)
            {
                if(_pixels.IsCreated)_pixels.Dispose();
                _pixels=new NativeArray<byte>(length,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
            }
            CopyUpright(input,_pixels,ow,oh);

            // Mark input consumed before native execution. If a graph faults, restart it before another session.
            _lastSequence = input.Sequence; _lastMillis = millis;
            try
            {
                using var faceImage = new Image(ImageFormat.Types.Format.Srgba,ow,oh,ow*4,_pixels);
                var face = _face.DetectForVideo(faceImage,millis);
                using var handImage = new Image(ImageFormat.Types.Format.Srgba,ow,oh,ow*4,_pixels);
                var hands = _hands.DetectForVideo(handImage,millis);
                var facePoints = new List<SensingPoint>();
                var expressions = new Dictionary<string,float>(StringComparer.Ordinal);
                var handPoints = new List<SensedHand>();
                if(face.faceLandmarks != null && face.faceLandmarks.Count > 0)
                {
                    foreach(var p in face.faceLandmarks[0].landmarks) facePoints.Add(new SensingPoint(p.x,p.y,p.z));
                    if(face.faceBlendshapes != null && face.faceBlendshapes.Count > 0)
                        foreach(var c in face.faceBlendshapes[0].categories)
                            if(!string.IsNullOrWhiteSpace(c.categoryName)) expressions[c.categoryName]=c.score;
                }
                if(hands.handLandmarks != null)
                    for(int i=0;i<hands.handLandmarks.Count;i++)
                    {
                        var points = new List<SensingPoint>();
                        foreach(var p in hands.handLandmarks[i].landmarks) points.Add(new SensingPoint(p.x,p.y,p.z));
                        var side=HandSide.Unknown; float score=0;
                        if(hands.handedness != null && i<hands.handedness.Count && hands.handedness[i].categories.Count>0)
                        {
                            var c=hands.handedness[i].categories[0];
                            side=c.categoryName=="Left" ? HandSide.Left : c.categoryName=="Right" ? HandSide.Right : HandSide.Unknown;
                            score=c.score;
                        }
                        handPoints.Add(new SensedHand(side,score,points));
                    }
                var head = facePoints.Count > 0 && face.facialTransformationMatrixes != null && face.facialTransformationMatrixes.Count > 0
                    ? MediaPipeFaceChannels.HeadRotation(face.facialTransformationMatrixes[0]) : null;
                var leftGaze = facePoints.Count > 0 ? MediaPipeFaceChannels.EyeGaze(expressions, true) : null;
                var rightGaze = facePoints.Count > 0 ? MediaPipeFaceChannels.EyeGaze(expressions, false) : null;
                SensedBody body=null;
                if(_pose!=null)
                {
                    using var poseImage = new Image(ImageFormat.Types.Format.Srgba,ow,oh,ow*4,_pixels);
                    body=CopyBody(_pose.DetectForVideo(poseImage,millis));
                }
                result=_pipeline.Execute(new SensingFrame(input.Sequence,input.TimestampSeconds,facePoints,expressions,handPoints,head,leftGaze,rightGaze,body));
                return result != null;
            }
            catch { Stop(); throw; }
        }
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
        public void Stop()
        {
            try { _face?.Close(); }
            finally
            {
                _face=null;
                try { _hands?.Close(); }
                finally
                {
                    _hands=null;
                    try{_pose?.Close();}
                    finally{_pose=null;if(_pixels.IsCreated)_pixels.Dispose();_pixels=default;_lastSequence=-1;_lastMillis=-1;}
                }
            }
        }
        public void Dispose() { if(_disposed)return; try { Stop(); } finally { _disposed=true; } }
    }
}
