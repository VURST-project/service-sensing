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
        if(!service.TryProcess(new CameraFrame(256,256,0,false,1,1,bytes),out var empty) || empty.HasFace || empty.Hands.Count!=0)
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
        Debug.Log("VURST_SENSING_PASS");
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
