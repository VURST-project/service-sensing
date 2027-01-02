using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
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
            MediaPipeFrameConversion.CopyUpright(input,_pixels,ow,oh);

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
                    body=MediaPipeFrameConversion.CopyBody(_pose.DetectForVideo(poseImage,millis));
                }
                result=_pipeline.Execute(new SensingFrame(input.Sequence,input.TimestampSeconds,facePoints,expressions,handPoints,head,leftGaze,rightGaze,body));
                return result != null;
            }
            catch { Stop(); throw; }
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
