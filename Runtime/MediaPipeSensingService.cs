using System;
using System.Collections.Generic;
using System.IO;
using Unity.Collections;
using Mediapipe;
using Mediapipe.Tasks.Core;
using Mediapipe.Tasks.Vision.Core;
using Mediapipe.Tasks.Vision.FaceLandmarker;
using Mediapipe.Tasks.Vision.HandLandmarker;
using Vurst.PluginSdk;

namespace Vurst.Sensing
{
    /// <summary>Explicit frame consumer; CPU inference synchronously on the caller's thread.
    /// Input follows Unity camera-driver bottom-up row ordering. No device access or media retention.</summary>
    public sealed class MediaPipeSensingService : ISensingService
    {
        readonly string _faceModel, _handModel;
        readonly ServicePipeline<SensingFrame> _pipeline;
        FaceLandmarker _face;
        HandLandmarker _hands;
        long _lastSequence = -1, _lastMillis = -1;
        bool _disposed;
        public ServiceDescriptor Descriptor { get; } = new ServiceDescriptor("vurst.sensing.mediapipe",
            new Version(0,1,0), new Version(0,1,0), "sensing.face-hands");
        public bool IsRunning => !_disposed && _face != null && _hands != null;
        public MediaPipeSensingService(string faceModel, string handModel, ServicePipeline<SensingFrame> pipeline = null)
        {
            _faceModel = faceModel ?? throw new ArgumentNullException(nameof(faceModel));
            _handModel = handModel ?? throw new ArgumentNullException(nameof(handModel));
            _pipeline = pipeline ?? new ServicePipeline<SensingFrame>(
                new[]{new PipelineStage<SensingFrame>("passthrough", frame => frame)});
        }
        public bool TryStart()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(MediaPipeSensingService));
            if (IsRunning) return true;
            if (!File.Exists(_faceModel) || !File.Exists(_handModel)) return false;
            try
            {
                _face = FaceLandmarker.CreateFromOptions(new FaceLandmarkerOptions(
                    new BaseOptions(modelAssetBuffer: File.ReadAllBytes(_faceModel)),
                    runningMode: RunningMode.VIDEO, numFaces:1, outputFaceBlendshapes:true));
                _hands = HandLandmarker.CreateFromOptions(new HandLandmarkerOptions(
                    new BaseOptions(modelAssetBuffer: File.ReadAllBytes(_handModel)),
                    runningMode: RunningMode.VIDEO, numHands:2));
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
            int ow = swap ? h : w, oh = swap ? w : h;
            using var pixelBuffer = new NativeArray<byte>(checked(w*h*4),Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
            var pixels = pixelBuffer;
            var rgba = input.Rgba;
            for (int y=0;y<h;y++)
            for (int x=0;x<w;x++)
            {
                int sx=x, sy=input.VerticallyMirrored ? y : h-1-y;
                int dx=x, dy=y;
                switch(input.RotationDegrees)
                {
                    case 90: dx=h-1-y; dy=x; break;
                    case 180: dx=w-1-x; dy=h-1-y; break;
                    case 270: dx=y; dy=w-1-x; break;
                }
                int a=(sy*w+sx)*4, b=(dy*ow+dx)*4;
                for(int c=0;c<4;c++) pixels[b+c]=rgba[a+c];
            }

            // Mark input consumed before native execution. If a graph faults, restart it before another session.
            _lastSequence = input.Sequence; _lastMillis = millis;
            try
            {
                using var faceImage = new Image(ImageFormat.Types.Format.Srgba,ow,oh,ow*4,pixels);
                var face = _face.DetectForVideo(faceImage,millis);
                using var handImage = new Image(ImageFormat.Types.Format.Srgba,ow,oh,ow*4,pixels);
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
                result=_pipeline.Execute(new SensingFrame(input.Sequence,input.TimestampSeconds,facePoints,expressions,handPoints));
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
                finally { _hands=null; _lastSequence=-1; _lastMillis=-1; }
            }
        }
        public void Dispose() { if(_disposed)return; try { Stop(); } finally { _disposed=true; } }
    }
}
