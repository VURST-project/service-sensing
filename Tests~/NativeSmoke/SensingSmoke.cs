using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using Vurst.PluginSdk;
using Vurst.Sensing;
public static class SensingSmoke
{
    public static void Run()
    {
        VerifyChannels();
        string cache=Environment.GetEnvironmentVariable("VURST_SENSING_CACHE");
        if(string.IsNullOrWhiteSpace(cache))throw new Exception("Missing validation cache.");
        using var service=new MediaPipeSensingService(Path.Combine(cache,"face_landmarker.task"),Path.Combine(cache,"hand_landmarker.task"));
        if(service.IsRunning || service.TryProcess(new CameraFrame(64,64,0,false,0,0,new byte[64*64*4]),out _))
            throw new Exception("Implicit start");
        if(!service.TryStart())throw new Exception("Model startup failed");
        var bytes=new byte[256*256*4];
        for(int i=3;i<bytes.Length;i+=4)bytes[i]=255;
        if(!service.TryProcess(new CameraFrame(256,256,0,false,1,1,bytes),out var empty) || empty.HasFace || empty.Hands.Count!=0 || empty.HasBody)
            throw new Exception("Blank image not handled");
        if(service.TryProcess(new CameraFrame(256,256,0,false,1,1,bytes),out _))throw new Exception("Duplicate frame accepted");
        long seq=2;
        CameraFrame portrait = null;
        foreach(string name in new[]{"portrait.jpg","thumb_up.jpg"})
        {
            string file=Path.Combine(cache,name);
            if(!File.Exists(file))throw new Exception("Missing fixture: "+name);
            var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
            try {
                if(!ImageConversion.LoadImage(tex,File.ReadAllBytes(file)))throw new Exception("Cannot load fixture");
                var colors=tex.GetPixels32(); var rgba=new byte[colors.Length*4];
                for(int i=0;i<colors.Length;i++){var c=colors[i];rgba[i*4]=c.r;rgba[i*4+1]=c.g;rgba[i*4+2]=c.b;rgba[i*4+3]=c.a;}
                if(!service.TryProcess(new CameraFrame(tex.width,tex.height,0,false,seq,seq,rgba),out var result))
                    throw new Exception("Fixture failed");
                Debug.Log($"VURST_SENSING_FIXTURE {name} face={result.FaceLandmarks.Count} expressions={result.Expressions.Count} hands={result.Hands.Count}");
                if(name=="portrait.jpg") {
                    VerifyPortrait(result);
                    portrait = new CameraFrame(tex.width,tex.height,0,false,2,2,rgba);
                }
                if(name=="thumb_up.jpg"&&result.Hands.Count==0)throw new Exception("Hand fixture missed");
                seq++;
            } finally{UnityEngine.Object.DestroyImmediate(tex);}
        }
        service.Stop(); if(service.IsRunning)throw new Exception("Stop failed");
        System.Threading.Tasks.Task.Run(() =>
        {
            using var worker=new MediaPipeSensingService(Path.Combine(cache,"face_landmarker.task"),Path.Combine(cache,"hand_landmarker.task"));
            if(!worker.TryStart()||!worker.TryProcess(new CameraFrame(256,256,0,false,1,1,bytes),out var sample)||sample.HasFace)
                throw new Exception("Background inference failed");
            if(!worker.TryProcess(portrait,out var detected)) throw new Exception("Background portrait inference failed");
            VerifyPortrait(detected);
            if(!worker.TryProcess(new CameraFrame(256,256,0,false,3,3,bytes),out var cleared) ||
                cleared.HasFace || cleared.HeadRotation.HasValue || cleared.LeftEyeGaze.HasValue || cleared.RightEyeGaze.HasValue)
                throw new Exception("Stale background face channels");
        }).GetAwaiter().GetResult();
        Debug.Log("VURST_SENSING_WORKER_PASS");
        VerifyBody(cache,bytes);

        Debug.Log("VURST_SENSING_PASS");
    }

    static void VerifyBody(string cache,byte[] blank)
    {
        string faceModel=Path.Combine(cache,"face_landmarker.task"),handModel=Path.Combine(cache,"hand_landmarker.task");
        string poseModel=Path.Combine(cache,"pose_landmarker_lite.task");
        using(var missing=new MediaPipeSensingService(faceModel,handModel,null,640,poseModel+".missing"))
            if(missing.TryStart()||missing.IsRunning)throw new Exception("Explicit missing pose model started");
        var tex=new Texture2D(2,2,TextureFormat.RGBA32,false);
        CameraFrame fixture;
        try
        {
            if(!ImageConversion.LoadImage(tex,File.ReadAllBytes(Path.Combine(cache,"pose.jpg"))))throw new Exception("Cannot load body fixture");
            var colors=tex.GetPixels32();var rgba=new byte[colors.Length*4];
            for(int i=0;i<colors.Length;i++){var c=colors[i];rgba[i*4]=c.r;rgba[i*4+1]=c.g;rgba[i*4+2]=c.b;rgba[i*4+3]=c.a;}
            fixture=new CameraFrame(tex.width,tex.height,0,false,2,2,rgba);
        }
        finally{UnityEngine.Object.DestroyImmediate(tex);}
        System.Threading.Tasks.Task.Run(()=>
        {
            // Real native graphs on the same serialized worker/thread as the host.
            using var body=new MediaPipeSensingService(faceModel,handModel,null,640,poseModel);
            if(!body.TryStart()||!body.IsRunning)throw new Exception("Pose startup failed");
            if(!body.TryProcess(new CameraFrame(256,256,0,false,1,1,blank),out var empty)||empty.HasBody)
                throw new Exception("Blank unexpectedly detected body");
            if(!body.TryProcess(fixture,out var result)||!result.HasBody||
                result.Body.ImageLandmarks.Count!=33||result.Body.WorldLandmarks.Count!=33||
                result.Sequence!=fixture.Sequence||result.TimestampSeconds!=fixture.TimestampSeconds)
                throw new Exception("Full-body fixture missing synchronized 33-point result");
            var image=result.Body.ImageLandmarks;var world=result.Body.WorldLandmarks;
            SensingBodyPoint I(BodyLandmark index)=>image[(int)index];
            SensingBodyPoint W(BodyLandmark index)=>world[(int)index];
            if(!I(BodyLandmark.LeftShoulder).Visibility.HasValue||I(BodyLandmark.LeftShoulder).Visibility.Value<.5f||
                !I(BodyLandmark.RightHip).Presence.HasValue||I(BodyLandmark.RightHip).Presence.Value<.5f||
                I(BodyLandmark.Nose).Point.Y>=I(BodyLandmark.LeftHip).Point.Y||
                Math.Abs(I(BodyLandmark.LeftWrist).Point.X-I(BodyLandmark.RightWrist).Point.X)<.25f)
                throw new Exception("Image body coordinates or confidence inconsistent with fixture");
            var leftHip=W(BodyLandmark.LeftHip).Point;var rightHip=W(BodyLandmark.RightHip).Point;
            var hipCenter=new Vector3((leftHip.X+rightHip.X)*.5f,(leftHip.Y+rightHip.Y)*.5f,(leftHip.Z+rightHip.Z)*.5f);
            if(hipCenter.magnitude>.15f || W(BodyLandmark.LeftShoulder).Point.Y>=leftHip.Y ||
                W(BodyLandmark.RightAnkle).Point.Y<=rightHip.Y)
                throw new Exception("World body origin or vertical axes inconsistent with fixture");
            Debug.Log($"VURST_SENSING_BODY_FIXTURE image={image.Count} world={world.Count} shoulderVisibility={I(BodyLandmark.LeftShoulder).Visibility:F3} hipCenter={hipCenter.magnitude:F3}");
            if(body.TryProcess(fixture,out _))throw new Exception("Pose duplicate frame accepted");
            if(!body.TryProcess(new CameraFrame(256,256,0,false,3,3,blank),out var cleared)||cleared.HasBody)
                throw new Exception("Stale pose after blank");
            body.Stop();if(body.IsRunning)throw new Exception("Pose stop failed");
            if(!body.TryStart()||!body.TryProcess(fixture,out var restarted)||!restarted.HasBody)
                throw new Exception("Pose restart failed");
            body.Stop();
            using var legacy=new MediaPipeSensingService(faceModel,handModel,null,640);
            if(!legacy.TryStart()||!legacy.TryProcess(fixture,out var disabled)||disabled.HasBody)
                throw new Exception("Legacy provider enabled body implicitly");
        }).GetAwaiter().GetResult();
        using(var missing=new MediaPipeBodySensingService(poseModel+".missing",640))
            if(missing.TryStart()||missing.IsRunning)throw new Exception("Pose-only missing model started");
        var faceTask=System.Threading.Tasks.Task.Run(()=>{
            using var service=new MediaPipeSensingService(faceModel,handModel,null,640);
            if(!service.TryStart()||!service.TryProcess(fixture,out var f)||f.HasBody||f.Sequence!=fixture.Sequence)
                throw new Exception("Face-only input failed");
            return f;
        });
        var poseTask=System.Threading.Tasks.Task.Run(()=>{
            using var service=new MediaPipeBodySensingService(poseModel,640);
            if(!service.TryStart()||!service.TryProcess(fixture,out var f)||!f.HasBody||f.HasFace||f.Hands.Count!=0||
                f.Sequence!=fixture.Sequence||f.TimestampSeconds!=fixture.TimestampSeconds||service.TryProcess(fixture,out _))
                throw new Exception("Pose-only result failed");
            service.Stop();
            if(service.IsRunning||!service.TryStart()||!service.TryProcess(fixture,out var restarted)||!restarted.HasBody)
                throw new Exception("Pose-only restart failed");
            if(!service.TryProcess(new CameraFrame(256,256,0,false,3,3,blank),out var clear)||clear.HasBody)
                throw new Exception("Pose-only stale result");
            return f;
        });
        System.Threading.Tasks.Task.WaitAll(faceTask,poseTask);
        Debug.Log("VURST_SENSING_BODY_INDEPENDENT_PASS");
        Debug.Log("VURST_SENSING_BODY_PASS");
    }

    static void VerifyPortrait(SensingFrame result)
    {
        if(!result.HasFace || !result.HeadRotation.HasValue || !result.LeftEyeGaze.HasValue || !result.RightEyeGaze.HasValue)
            throw new Exception("Face fixture missing measured channels");
        var r=result.HeadRotation.Value;
        if(Math.Abs(r.X*r.X+r.Y*r.Y+r.Z*r.Z+r.W*r.W-1)>1e-4)
            throw new Exception("Face fixture rotation not unit");
        Debug.Log($"VURST_SENSING_POSE_PASS q=({r.X:F3},{r.Y:F3},{r.Z:F3},{r.W:F3})");
    }

    static void VerifyChannels()
    {
        var type=typeof(MediaPipeSensingService).Assembly.GetType("Vurst.Sensing.MediaPipeFaceChannels",true);
        var head=type.GetMethod("HeadRotation",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
        var gaze=type.GetMethod("EyeGaze",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic);
        var reflection = Matrix4x4.Scale(new Vector3(1,1,-1));
        foreach(var angles in new[]{ Vector3.zero, new Vector3(25,0,0), new Vector3(0,35,0), new Vector3(0,0,-40), new Vector3(10,20,30) })
        {
            var expected=Quaternion.Euler(angles);
            var wrapper=reflection*Matrix4x4.TRS(Vector3.one,expected,Vector3.one*2)*reflection;
            var actual=(SensingRotation?)head.Invoke(null,new object[]{wrapper});
            if(!actual.HasValue || Mathf.Abs(Quaternion.Dot(expected,new Quaternion(actual.Value.X,actual.Value.Y,actual.Value.Z,actual.Value.W)))<.9999f)
                throw new Exception("Synthetic basis conversion failed");
        }
        if(head.Invoke(null,new object[]{Matrix4x4.zero})!=null || head.Invoke(null,new object[]{reflection})!=null)
            throw new Exception("Invalid pose basis accepted");
        var scores=new System.Collections.Generic.Dictionary<string,float>();
        foreach(var side in new[]{"Left","Right"}) {
            scores["eyeLookIn"+side]=.8f;
            scores["eyeLookOut"+side]=.2f;
            scores["eyeLookUp"+side]=.4f;
            scores["eyeLookDown"+side]=.1f;
        }
        var left=(SensingGaze?)gaze.Invoke(null,new object[]{scores,true});
        var right=(SensingGaze?)gaze.Invoke(null,new object[]{scores,false});
        if(!left.HasValue || !right.HasValue || left.Value.X>=0 || right.Value.X<=0 || left.Value.Y<=0)
            throw new Exception("Gaze axes incorrect");
        scores.Remove("eyeLookInLeft");
        if(gaze.Invoke(null,new object[]{scores,true})!=null)throw new Exception("Incomplete gaze accepted");
        Debug.Log("VURST_SENSING_CHANNELS_PASS");
    }
}
