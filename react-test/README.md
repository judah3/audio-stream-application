# React Audio Stream Tester

This app listens to PCM16 audio chunks over WebSocket, records them to WAV, and shows near-real-time transcription through the local relay.

## What this tests

- Your WPF app is sending binary audio frames
- The stream is valid PCM16 mono 16kHz
- The recorded output sounds correct (playback + download)
- Optional: live transcript from received audio chunks

## Setup

From `react-test`:

```powershell
npm install
```

The relay loads settings from `react-test/.env` automatically.

## Run (2 terminals)

Terminal 1: run local relay server

```powershell
npm run relay
```

If port `8765` is already in use, change `PORT` in `.env` or run:

```powershell
$env:PORT=8770
npm run relay
```

Relay endpoints:

- ingest: `ws://127.0.0.1:8765/ingest`
- ingest (WPF default compatible): `ws://127.0.0.1:8765/audio`
- listen: `ws://127.0.0.1:8765/listen`
- transcript: `ws://127.0.0.1:8765/transcript`

Terminal 2: run React UI

```powershell
npm run dev
```

Open the Vite URL shown in terminal (usually `http://localhost:5173`).

## Configure your WPF sender

In your `AudioStreamingApp` window set WebSocket URL to either:

- `ws://127.0.0.1:8765/ingest`
- `ws://127.0.0.1:8765/audio`

Then click **Start Streaming** in WPF.

## Use the React tester

1. Keep listener URL as `ws://127.0.0.1:8765/listen`
2. Click **Connect**
3. Confirm chunks/bytes increase while WPF is streaming
4. Click **Start Recording**
5. Let audio run for a few seconds
6. Click **Stop Recording**
7. Play via embedded audio control and/or download `stream_capture.wav`

## Transcription Providers

Configured in `.env`:

- `TRANSCRIBE_PROVIDER=whisperlive` (local GPU)
- `TRANSCRIBE_PROVIDER=openai` (cloud API)

If `TRANSCRIBE_PROVIDER` is accidentally set as `whisperlive|openai`, relay uses the first value.

## Local WhisperLive (GPU) setup

1. Install WhisperLive (official docs):

```powershell
pip install whisper-live
```

2. Clone WhisperLive and start server with REST enabled:

```powershell
git clone https://github.com/collabora/WhisperLive.git
cd WhisperLive
python run_server.py --port 9090 --backend faster_whisper --faster_whisper_custom_model_path small --omp_num_threads 4 --no_single_model --buffer_trimming_sec 5 --vad_filter --enable_rest
```

3. Ensure `react-test/.env` points to local REST endpoint:

```env
TRANSCRIBE_PROVIDER=whisperlive
WHISPERLIVE_URL=http://127.0.0.1:9090/v1/audio/transcriptions
TRANSCRIBE_PROMPT=Transcribe verbatim English speech with proper punctuation. Do not add speaker labels. Preserve emails and numbers.
OPENAI_API_KEY=
```

Notes:

- WhisperLive docs/examples also show an OpenAI-compatible client using `/v1/audio/transcriptions`.
- Some setups use a different REST port (for example 8000). If yours differs, update `WHISPERLIVE_URL`.

## OpenAI mode (optional)

```env
TRANSCRIBE_PROVIDER=openai
OPENAI_API_KEY=your_key_here
TRANSCRIBE_MODEL=whisper-1
```

## Notes

- Expected format is raw PCM16 little-endian, mono, 16kHz (matching the WPF app).
- Live monitor playback is disabled in React to avoid echo loops while validating recording/transcription.
- If transcript output is choppy, increase `TRANSCRIBE_INTERVAL_MS` (for example `6000`) to send larger audio windows.
- If React connects but receives no chunks, check relay logs for:
  - `[ingest] sender connected ...`
  - frame counters (`binary frames`, `bytes total`)
- If transcription shows disabled, relay startup logs will tell you which env value is missing.
