using System.Collections.Generic;
using UnityEngine;
using Vurst.PluginSdk;

namespace Vurst.Sensing
{
    // The native task returns canonical-face to metric-camera coordinates.
    // homuler's MatrixDataExtension has already conjugated by diag(1,1,-1).
    // Undo that conversion to preserve the SDK's provider-neutral camera basis.
    internal static class MediaPipeFaceChannels
    {
        internal static SensingRotation? HeadRotation(Matrix4x4 matrix)
        {
            var x = new Vector3(matrix.m00, matrix.m10, -matrix.m20);
            var y = new Vector3(matrix.m01, matrix.m11, -matrix.m21);
            var z = new Vector3(-matrix.m02, -matrix.m12, matrix.m22);
            if (!Finite(x) || !Finite(y) || !Finite(z) ||
                x.sqrMagnitude < 1e-12f || y.sqrMagnitude < 1e-12f || z.sqrMagnitude < 1e-12f)
                return null;
            x.Normalize(); y.Normalize(); z.Normalize();
            // Reject non-rigid/reflected or degenerate bases; tolerate measurement noise.
            if (Mathf.Abs(Vector3.Dot(x,y)) > .01f || Mathf.Abs(Vector3.Dot(y,z)) > .01f ||
                Mathf.Abs(Vector3.Dot(z,x)) > .01f || Vector3.Dot(Vector3.Cross(x,y),z) < .99f)
                return null;
            var q = Quaternion.LookRotation(z,y);
            return new SensingRotation(q.x,q.y,q.z,q.w);
        }

        internal static SensingGaze? EyeGaze(IReadOnlyDictionary<string,float> scores, bool left)
        {
            string side = left ? "Left" : "Right";
            if (!scores.TryGetValue("eyeLookIn"+side,out float inward) ||
                !scores.TryGetValue("eyeLookOut"+side,out float outward) ||
                !scores.TryGetValue("eyeLookUp"+side,out float up) ||
                !scores.TryGetValue("eyeLookDown"+side,out float down))
                return null;
            // Subject left eye appears on image right, when facing the camera.
            return new SensingGaze(left ? outward-inward : inward-outward, up-down);
        }

        static bool Finite(Vector3 value) => Finite(value.x) && Finite(value.y) && Finite(value.z);
        static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
