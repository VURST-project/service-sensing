# VURST Sensing Service

<img src="brand/icon.png" width="96" alt="VURST logo">

Experimental Unity UPM service for local MediaPipe face and hand sensing.
Consumes a camera snapshot explicitly and returns the SDK's immutable SensingFrame: one face, expression channels, and up to two hands. A no-detection frame is valid. The provider does not control the camera or save/transmit images.

## Native verification

Windows x64, Unity 6000.3.6f1, MediaPipeUnityPlugin 0.16.3, CPU.
Run from PowerShell:

```powershell
./scripts/verify-native.ps1 -UnityPath "<path to Unity.exe>"
```

The script downloads the versioned upstream package, models and two official MediaPipe test images into an external cache, checks SHA-256, and runs an isolated Unity batch-mode project. It requires internet access and an activated Unity Editor. The test covers absent/duplicate input, stop, empty detection, face and hand detection; no webcam or microphone is started. The artifacts are not distributed with this repository.

For integration, add the pinned SDK and this package to a Unity project and provide the upstream MediaPipe tarball as a local UPM dependency. Model paths are supplied explicitly to the service constructor. The caller must serialize calls and own scheduling; this preview performs synchronous CPU inference on the caller's thread. Camera input follows the existing Unity driver's bottom-up RGBA8 ordering, with vertical mirror correction and clockwise orientation metadata. Other drivers must convert to that convention. Handedness is the provider's classification, not yet calibrated to avatar orientation.

Not implemented here: real-time host integration, head pose, avatar rig mapping, live device tests, background worker scheduling, or performance budgets.

## License

Original VURST code: MIT. MediaPipeUnityPlugin and model/test assets remain separate upstream dependencies governed by their own terms. See [MediaPipeUnityPlugin](https://github.com/homuler/MediaPipeUnityPlugin), [Face Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/face_landmarker), and [Hand Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/hand_landmarker).

## Optional face orientation and gaze

`SensingFrame.HeadRotation` is a normalized quaternion from the neutral face basis to upright camera space (+X image right, +Y image up, +Z toward the camera), with no world calibration applied. `LeftEyeGaze` and `RightEyeGaze` are independent optional relative gaze cues (anatomical eyes; X right and Y up for a frontal neutral head; values in [-1, 1]). They are not absolute gaze angles or confidence values. A missing channel is null, not zero. No-face frames contain none of these channels. Legacy frame construction is unchanged.

The MediaPipe provider converts its canonical-face transformation matrix back from the Unity wrapper’s Z-reflected basis, rejects invalid/non-rigid bases, and removes scale. Relative gaze is derived independently from each eye’s in/out and up/down blendshape pairs. Missing matrices or incomplete gaze channels stay null. Camera placement, neutral calibration and mapping to a particular avatar rig are caller concerns.
