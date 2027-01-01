# VURST Camera Service

<img src="brand/icon.png" width="96" alt="VURST logo">
差し替え可能なカメラドライバーとサービス単位の型付きパイプラインを持つ。標準ドライバーはUnity WebCamTexture。デバイスの選択・明示的な開始までカメラを起動しない。フレームは変更不可のCPU RGBA8で、向き・単調増加時刻・連番を保持する。Unityメインスレッドで操作。保存や通信なし。利用側は必要な最新フレームのみ保持する。物理カメラ検証は別途明示的に行う。
MIT。LICENSE.md参照。

契約検証：plugin-sdkを指定コミットで隣のVURST-plugin-sdkディレクトリへcloneし、dotnet run --project Tests~/CameraTests/CameraTests.csprojを実行。CIでは自動取得する。
