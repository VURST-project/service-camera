# VURST Camera Service

<img src="brand/icon.png" width="96" alt="VURST logo">

差し替え可能なカメラドライバーとサービス単位の型付きパイプラインを持つ。デバイスを選択し、明示的に開始する。生成時や列挙時にはカメラを起動しない。フレームは変更不可のCPU RGBA8で、向き・単調増加時刻・連番を保持する。保存・送信はしない。利用側は必要な最新フレームのみ保持する。

## Windowsカメラプロバイダー

Unityのメインスレッドで `new CameraService(new PreferredCameraDriver(width, height, fps))` を生成する。WindowsではMedia FoundationのSource Readerを優先する。撮影とRGB32への色変換は専用MTAワーカーで行い、最新フレームだけを保持する。要求に近いデバイスのネイティブ解像度・FPSを選び、実際に合意した出力形式を使う。リサイズは行わない。ネイティブ撮影に失敗した場合は、ソースとリーダーの停止が完了してから、同名で一意に対応するUnity WebCamTextureにメインスレッド上で切り替える。メタデータの取得だけを目的に別のカメラストリームを開くことはない。その他のプラットフォームではWebCamTextureが利用できる。

`CameraService.Intrinsics` は任意。実際の `MFSampleExtension_PinholeCameraIntrinsics` または `MFStreamExtension_PinholeCameraIntrinsics` から得た、正立画像のピクセル座標におけるピンホールモデルを返す。実際の解像度と一致するモデルのみ受け付け、サンプル属性は1モデルに限定する。水平・垂直FOVはドライバーが提供する焦点距離と主点から左右・上下の視線角を合計した値で、解像度からの推測でもレンズ歪み補正でもない。Unity WebCamTextureや有効な属性がない場合は取得不可となる。最後に取得したフレームのメタデータを返し、停止時に消去する。ドライバー側でこれらの属性が必ず提供されるわけではない。[Microsoftの公式資料](https://learn.microsoft.com/en-us/windows-hardware/drivers/stream/camera-intrinsics)を参照。

優先ドライバーの `IsRunning` は起動・切り替え中も含む。メインスレッドから `TryReadFrame` をポーリングし、`CameraProviderName`、`CameraStatus`、`IsStopping` で状態を表示できる。停止すると直ちにフレームが無効になり、応答しないドライバーのネイティブ停止が完了するまで次のネイティブ／フォールバックストリームは起動しない。FPSの要求値は実測値を保証しない。実デバイスでの動作と内部パラメータの取得可否は、明示的な実機検証が必要。

## 物理カメラの制御（任意）

選択したMedia Foundationストリームの取得中に、`CameraService.Controls` が実際のデバイスから取得した制御項目の読み取り専用スナップショットを返す。範囲・刻み・既定値・現在値・自動／手動の対応状況を含む。同じソースの任意の [IKsControl](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ks/nf-ks-ikscontrol-ksproperty) または互換IAMCameraControl/IAMVideoProcAmpインターフェースを使い、別ストリームやフィルタは作成しない。非対応・取得不能・非連続の範囲、フォールバック時のデバイスは表示対象外。値の単位はドライバー依存であり、物理量を推定しない。

`TrySetControl(kind, value, mode)` は利用者が明示的に操作した場合のみ呼び出す。要求の受理は変更成功を意味しない。カメラの取得ワーカーに項目ごと最新1件をキューし、`Controls` と `ControlStatus` で読戻しを確認する。手動値は取得した範囲に制限して刻みに丸め、自動の場合は既定値を使用する。項目取得・撮影開始・停止時の自動書き込みや設定の永続化は行わない。停止時に項目と待機中の要求を破棄し、処理中のネイティブ操作は既存の停止フェンス内で完了する。実デバイスでの対応状況と動作確認には明示的な実機検証が必要。

## 契約検証

plugin-sdkを指定コミットで隣のVURST-plugin-sdkディレクトリにcloneし、`dotnet run --project Tests~/CameraTests/CameraTests.csproj` を実行。CIではLinuxとWindowsでサービスのライフサイクル、ネイティブとフォールバックの模擬切り替え・順序維持、ピンホールモデルの読み取り、符号付きピッチのRGB変換を検証する。Windowsでシステムコンポーネントが利用可能な場合は、Media Foundationの属性・合成サンプルバッファの変換も検証する。テストで実カメラは開かない。

MIT。LICENSE.md参照。
