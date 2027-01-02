# VURST Sensing Service

<img src="brand/icon.png" width="96" alt="VURST logo">

MediaPipeによるローカル顔・手・オプションのボディ検出の実験用Unity UPMサービス。カメラのスナップショットを明示的に受け取り、SDKの不変なSensingFrame（顔1人、表情スコア、最大2つの手、任意で1人のボディ）を返す。未検出は正常な結果。カメラの制御、画像保存・送信は行わない。

## 実モデル検証

Windows x64、Unity 6000.3.6f1、MediaPipeUnityPlugin 0.16.3、CPU。

```powershell
./scripts/verify-native.ps1 -UnityPath "<Unity.exeのパス>"
```

公式のUPM・モデル・検証用画像をリポジトリ外に取得し、SHA-256を検証して独立したUnityプロジェクトでテストする。インターネット接続と有効なUnity Editorが必要。未開始・重複入力・停止・未検出・顔・手・ボディの検出を確認する。カメラとマイクは起動せず、取得物は再配布しない。

組み込み時はSDKと本パッケージ、MediaPipeのUPM tarballを追加し、モデルパスを明示する。呼び出し側で処理順序と実行頻度を管理する。この版は呼び出しスレッド上の同期CPU推論。入力は既存Unityカメラドライバーの下から上へのRGBA8行順を前提とし、上下反転と右回り回転を補正する。他のドライバーはこの形式に変換する。左右手の分類はプロバイダーの出力で、アバター向けの校正は未実施。

アバター骨格への対応、リアルタイム推論の実行頻度管理、カメラ制御はホストの責務とし、本プロバイダーでは扱わない。

## ライセンス

VURST独自コードはMIT。MediaPipeUnityPlugin、モデル、検証用画像は別の上流依存物であり、それぞれの条件に従う。[MediaPipeUnityPlugin](https://github.com/homuler/MediaPipeUnityPlugin)・[Face Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/face_landmarker)・[Hand Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/hand_landmarker)を参照。

## 任意の顔向き・視線チャンネル

`SensingFrame.HeadRotation` は正面の顔から正立カメラ座標への単位クォータニオン（+X 画像右、+Y 画像上、+Z カメラ側）で、実空間の設置補正は含みません。`LeftEyeGaze` / `RightEyeGaze` は左右の目（人物基準）ごとの相対視線の手掛かりです。正面では X が画像右、Y が上で、値域は [-1, 1] です。絶対視線角や信頼度ではありません。未取得チャンネルは 0 ではなく null、顔未検出時はすべて null です。従来のフレームコンストラクターも利用できます。

MediaPipe プロバイダーは Unity ラッパーが Z 軸反転した変換行列を戻し、不正な基底を除外してスケールを取り除きます。相対視線はそれぞれの目の内外・上下のブレンドシェイプから求めます。行列がなかったり視線チャンネルが不完全な場合は null のままです。設置補正、正面基準の調整、モデルのリグへの反映は呼び出し側の責務です。

## オプションのボディ推論

コンストラクタの第5引数 `poseModelPath` で、顔・手に加えPose Landmarkerを有効化する。[Pose Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/pose_landmarker) の公式Liteモデルを使用し、nullなら従来通り無効、指定パスのモデルが存在しない場合は起動失敗となる。CPU推論では同じ正立・必要に応じ縮小した入力とタイムスタンプを使用し、セグメンテーションマスクは取得しない。1人の推定結果から画像と腰中心のメートル座標を各33点、visibility/presence確率があれば返す。欠落・不正な結果では顔と手を維持し、ボディだけをクリアする。単眼による推定であって校正済みの絶対座標ではない。停止・推論失敗時は他のグラフと同様に解放する。

## 独立ボディサービス

顔・手には `MediaPipeSensingService(faceModel, handModel, pipeline, maxInputEdge)`、ボディには `MediaPipeBodySensingService(poseModel, maxInputEdge)` を使います。両方とも既存の `ISensingService` を実装し、個別にグラフ・ピクセル・ライフサイクルを管理します。同じ不変のカメラフレームを共有し、別のカメラは開きません。個別の周期で一つのスレッドに呼び出しを直列化し、片方を停止・再開してももう片方は停止しません。ボディ単独の結果には顔・手が含まれず、診断表示で合成する際はシーケンスと時刻を一致させます。5引数の旧コンストラクターは互換のため残します。
