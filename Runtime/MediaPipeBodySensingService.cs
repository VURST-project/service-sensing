using System;
using System.IO;
using Unity.Collections;
using Mediapipe;
using Mediapipe.Tasks.Core;
using Mediapipe.Tasks.Vision.Core;
using Mediapipe.Tasks.Vision.PoseLandmarker;
using Vurst.PluginSdk;

namespace Vurst.Sensing
{
    /// <summary>Pose-only graph with independent lifecycle. No camera or device ownership.</summary>
    public sealed class MediaPipeBodySensingService : ISensingService
    {
        readonly string _model;
        readonly int _edge;
        PoseLandmarker _pose;
        NativeArray<byte> _pixels;
        long _lastSequence=-1,_lastMillis=-1;
        bool _disposed;
        public ServiceDescriptor Descriptor {get;} = new ServiceDescriptor("vurst.sensing.mediapipe.body",
            new Version(0,1,0),new Version(0,1,0),"sensing.body");
        public bool IsRunning=>!_disposed&&_pose!=null;
        public MediaPipeBodySensingService(string model,int maxInputEdge=0)
        {
            _model=model??throw new ArgumentNullException(nameof(model));
            if(maxInputEdge<0||maxInputEdge>8192)throw new ArgumentOutOfRangeException(nameof(maxInputEdge));
            _edge=maxInputEdge;
        }
        public bool TryStart()
        {
            if(_disposed)throw new ObjectDisposedException(nameof(MediaPipeBodySensingService));
            if(IsRunning)return true;
            if(!File.Exists(_model))return false;
            try {
                _pose=PoseLandmarker.CreateFromOptions(new PoseLandmarkerOptions(
                    new BaseOptions(modelAssetBuffer:File.ReadAllBytes(_model)),
                    runningMode:RunningMode.VIDEO,numPoses:1,outputSegmentationMasks:false));
                return true;
            }catch{Stop();throw;}
        }
        public bool TryProcess(CameraFrame input,out SensingFrame result)
        {
            result=null;
            if(!IsRunning||input==null||input.Sequence<=_lastSequence)return false;
            long millis=checked((long)(input.TimestampSeconds*1000));
            if(millis<=_lastMillis)millis=checked(_lastMillis+1);
            bool swap=input.RotationDegrees==90||input.RotationDegrees==270;
            int w=swap?input.Height:input.Width,h=swap?input.Width:input.Height;
            int edge=Math.Max(w,h);
            if(_edge>0&&edge>_edge){
                w=Math.Max(1,(int)((long)w*_edge/edge));
                h=Math.Max(1,(int)((long)h*_edge/edge));
            }
            try{
                int length=checked(w*h*4);
                if(!_pixels.IsCreated||_pixels.Length!=length){
                    if(_pixels.IsCreated)_pixels.Dispose();
                    _pixels=new NativeArray<byte>(length,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
                }
                MediaPipeFrameConversion.CopyUpright(input,_pixels,w,h);
                _lastSequence=input.Sequence;_lastMillis=millis;
                using var image=new Image(ImageFormat.Types.Format.Srgba,w,h,w*4,_pixels);
                var body=MediaPipeFrameConversion.CopyBody(_pose.DetectForVideo(image,millis));
                result=new SensingFrame(input.Sequence,input.TimestampSeconds,null,null,null,null,null,null,body);
                return true;
            }catch{Stop();throw;}
        }
        public void Stop(){
            try{_pose?.Close();}
            finally{_pose=null;if(_pixels.IsCreated)_pixels.Dispose();_pixels=default;_lastSequence=-1;_lastMillis=-1;}
        }
        public void Dispose(){if(_disposed)return;try{Stop();}finally{_disposed=true;}}
    }
}
