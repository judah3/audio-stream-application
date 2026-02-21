# AudioStreamingApp (WPF, .NET 8)

A Windows 10+ WPF app that captures audio from a selected running application and streams PCM16 audio over WebSocket in real time.

## Features

- Process picker (visible-window apps only): shows `ProcessName (PID) - WindowTitle`
- Start/Stop streaming controls
- Status indicator: `Not Connected`, `Streaming`, `Stopped`
- Minimize-to-tray behavior:
  - Minimizing hides the window and keeps streaming in background
  - Tray icon remains active
  - Double-click tray icon to restore the window
- WebSocket streaming with reconnect logic
- Logging to `logs/app.log`

## Audio Capture Behavior

1. The app first attempts **per-process loopback capture** using:
   - `ActivateAudioInterfaceAsync`
   - `AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK`
   - virtual device path `VAD\\Process_Loopback`
2. If per-process loopback is unavailable or fails, the app automatically falls back to **full-system WASAPI loopback capture**.
3. Captured audio is transcoded to **PCM16 / 16kHz / mono** before being sent.

## Per-App Capture Limitations (Windows)

- Per-process loopback relies on newer Windows audio APIs and is not guaranteed on all Windows 10 builds.
- On unsupported builds/configurations, the app falls back to full-system loopback.
- In practical terms, this feature is expected to work on modern Windows 10/11 systems that support process loopback activation APIs (commonly associated with build 20348+ API availability).
- Even when API is present, specific apps/audio paths may still fail and trigger fallback.

## Build

Prerequisites:

- Windows 10 or Windows 11
- .NET 8 SDK

Build commands (from repository root):

```powershell
cd .\AudioStreamingApp
dotnet restore
dotnet build
```

Run:

```powershell
dotnet run --project .\AudioStreamingApp\AudioStreamingApp.csproj
```

## Usage

1. Launch the app.
2. Select a source app in **Source Application**.
3. Enter WebSocket URL (for example: `ws://127.0.0.1:8765/audio`).
4. Click **Start Streaming**.
5. To keep it running in background, minimize the window (it moves to tray).
6. Click **Stop Streaming** to end capture/streaming.

## Test with a simple Python WebSocket server

Install dependency:

```powershell
pip install websockets
```

Example server (`server.py`):

```python
import asyncio
import websockets

async def handler(websocket):
    print("client connected")
    total = 0
    try:
        async for message in websocket:
            if isinstance(message, bytes):
                total += len(message)
                print(f"received {len(message)} bytes (total={total})")
            else:
                print("text:", message)
    except websockets.ConnectionClosed:
        print("client disconnected")

async def main():
    async with websockets.serve(handler, "127.0.0.1", 8765):
        print("listening on ws://127.0.0.1:8765")
        await asyncio.Future()

asyncio.run(main())
```

Run:

```powershell
python .\server.py
```

Use URL in WPF app:

- `ws://127.0.0.1:8765/audio`

## Test with a simple JavaScript (Node.js) WebSocket server

Install dependency:

```powershell
npm install ws
```

Example server (`server.js`):

```javascript
const WebSocket = require('ws');

const wss = new WebSocket.Server({ host: '127.0.0.1', port: 8765 });

wss.on('connection', (ws, req) => {
  console.log('client connected', req.url);
  let total = 0;

  ws.on('message', (data, isBinary) => {
    if (isBinary) {
      total += data.length;
      console.log(`received ${data.length} bytes (total=${total})`);
    } else {
      console.log('text:', data.toString());
    }
  });

  ws.on('close', () => console.log('client disconnected'));
});

console.log('listening on ws://127.0.0.1:8765');
```

Run:

```powershell
node .\server.js
```

Use URL in WPF app:

- `ws://127.0.0.1:8765/audio`

## Project Structure

- `MainWindow.xaml` / `MainWindow.xaml.cs`: UI, tray behavior, start/stop orchestration
- `Services/ProcessEnumerationService.cs`: visible-window process listing
- `Services/Audio/AudioCaptureService.cs`: per-process capture attempt + fallback orchestration
- `Services/Audio/ProcessLoopbackCapture.cs`: low-level process loopback activation/interfacing
- `Services/Audio/Pcm16AudioTranscoder.cs`: transcode to PCM16 16kHz mono
- `Services/Networking/WebSocketStreamingService.cs`: WebSocket connect/send/reconnect
- `Services/Logging/FileLogger.cs`: file logging

## Notes

- WebSocket payloads are binary frames containing raw PCM16 mono 16kHz chunks.
- No executable binaries are checked in; this repository contains source only.
