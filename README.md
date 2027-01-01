# VURST Camera Service

<img src="brand/icon.png" width="96" alt="VURST logo">
Local camera capability using an injectable camera driver and a typed per-service frame pipeline. The default driver is Unity WebCamTexture. Select a device and explicitly start it; no camera activation on construction. Frames are immutable CPU RGBA8 snapshots with orientation, monotonic acquisition time and sequence. All capture operations are on the Unity main thread; the service never persists or transmits frames. Consumers should retain only the latest needed frame. Physical camera operation is a separate opt-in hardware test.
MIT. See LICENSE.md.

Contract checks: clone plugin-sdk at the pinned commit as the sibling VURST-plugin-sdk directory, then run dotnet run --project Tests~/CameraTests/CameraTests.csproj. CI automatically checks out this dependency.
