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
                if(name=="portrait.jpg"&&!result.HasFace)throw new Exception("Face fixture missed");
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
        }).GetAwaiter().GetResult();
        Debug.Log("VURST_SENSING_WORKER_PASS");
        Debug.Log("VURST_SENSING_PASS");
    }
}
