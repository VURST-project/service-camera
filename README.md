# VURST Camera Service

<img src="brand/icon.png" width="96" alt="VURST logo">

Local camera capability using an injectable camera driver and a typed per-service frame pipeline. Select a device and explicitly start it; no capture on construction or enumeration. Frames are immutable CPU RGBA8 snapshots with orientation, monotonic acquisition time and sequence. The service never persists or transmits frames. Consumers should hold only the latest needed frame.

## Windows camera provider

Create `new CameraService(new PreferredCameraDriver(width, height, fps))` from the Unity main thread. On Windows it prefers a Media Foundation Source Reader. Capture and RGB32 conversion run on a dedicated MTA worker with one latest-frame mailbox. The driver selects an available native resolution/rate nearest the request and uses its negotiated output format, with no resizing. If the native stream fails, the uniquely matched Unity WebCamTexture can be started on the Unity main thread only after the native source and reader have completely stopped. No second camera stream is opened to retrieve metadata. On other platforms WebCamTexture remains available directly.

`CameraService.Intrinsics` is optional: an actual matching `MFSampleExtension_PinholeCameraIntrinsics` or `MFStreamExtension_PinholeCameraIntrinsics` model, in upright image coordinates. The provider accepts only an exact-resolution model (one model for sample metadata). The horizontal/vertical FOV is the sum of the two pinhole edge rays through the driver-reported focal length and principal point; it is not a guess from resolution, does not correct lens distortion, and is unavailable for Unity WebCamTexture or missing/invalid metadata. The last emitted frame's metadata is cleared on stop. Drivers need not supply these attributes. See [Microsoft's camera intrinsics documentation](https://learn.microsoft.com/en-us/windows-hardware/drivers/stream/camera-intrinsics).

The preferred driver's `IsRunning` includes startup/fallback transition. Poll `TryReadFrame` from the main thread. Use `CameraProviderName`, `CameraStatus`, and `IsStopping` to show current state. Stop invalidates frames immediately; an unresponsive driver remains fenced off until native shutdown finishes, and a new native or fallback stream will not be started while that cleanup is outstanding. Requested FPS is not a guarantee. Live device operation and driver-specific intrinsics availability require an explicit hardware test.

## Optional physical camera controls

While the selected Media Foundation stream is actually capturing, `CameraService.Controls` exposes a read-only snapshot of the controls reported by its active source, including range, step, default, current value and supported manual/auto modes. Discovery uses the source's optional [IKsControl](https://learn.microsoft.com/en-us/windows-hardware/drivers/ddi/ks/nf-ks-ikscontrol-ksproperty) legacy camera and video processing property sets, or compatible IAMCameraControl/IAMVideoProcAmp interfaces on that same source. No second stream or filter is created; unsupported, unreadable or non-contiguous ranges and fallback devices are omitted. Values are in driver units (e.g. exposure may be log2 seconds), not inferred physical measurements.

Call `TrySetControl(kind, value, mode)` only on explicit user input. An accepted request is queued on the existing capture worker, with one pending request per control; it does not imply successful device modification. Poll `Controls` and `ControlStatus` for readback. Manual input is limited to the advertised range and rounded to supported steps; automatic mode uses the reported default. Discovery, capture start and stop do not write control values or persist preferences. Stop clears capabilities and discards pending requests; in-flight native calls remain inside the existing shutdown fence. Control availability and driver-specific behavior require explicit live-device validation.

## Contract checks

Clone plugin-sdk at the pinned commit as the sibling VURST-plugin-sdk directory, then run `dotnet run --project Tests~/CameraTests/CameraTests.csproj`. CI checks the service lifecycle, simulated native/fallback handoff and ordering, pinhole parsing and signed-pitch RGB conversion and camera-control mailbox/range validation on Linux and Windows; Windows additionally verifies synthetic KS control ABI, Media Foundation attributes and synthetic sample buffer conversion when the system component is installed. No test opens a camera.

MIT. See LICENSE.md.
