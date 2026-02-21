import { useEffect, useMemo, useRef, useState } from 'react'

type ConnectionState = 'disconnected' | 'connecting' | 'connected' | 'error'

const SAMPLE_RATE = 16000
const CHANNELS = 1
const BITS_PER_SAMPLE = 16

function App() {
  const [wsUrl, setWsUrl] = useState('ws://127.0.0.1:8765/listen')
  const [connectionState, setConnectionState] = useState<ConnectionState>('disconnected')
  const [statusMessage, setStatusMessage] = useState('Not connected')
  const [transcriptionStatus, setTranscriptionStatus] = useState('Transcription socket not connected')
  const [chunkCount, setChunkCount] = useState(0)
  const [bytesReceived, setBytesReceived] = useState(0)
  const [recording, setRecording] = useState(false)
  const [recordedBytes, setRecordedBytes] = useState(0)
  const [recordedAudioUrl, setRecordedAudioUrl] = useState<string | null>(null)
  const [transcriptLines, setTranscriptLines] = useState<string[]>([])

  const socketRef = useRef<WebSocket | null>(null)
  const transcriptSocketRef = useRef<WebSocket | null>(null)
  const reconnectTimerRef = useRef<number | null>(null)
  const reconnectAttemptRef = useRef(0)
  const isManualDisconnectRef = useRef(false)
  const recordingEnabledRef = useRef(false)
  const recordedChunksRef = useRef<Uint8Array[]>([])

  const isConnected = connectionState === 'connected'

  const recordedDurationSeconds = useMemo(() => {
    const bytesPerSecond = SAMPLE_RATE * CHANNELS * (BITS_PER_SAMPLE / 8)
    return recordedBytes / bytesPerSecond
  }, [recordedBytes])

  useEffect(() => {
    return () => {
      disconnect()
      if (recordedAudioUrl) {
        URL.revokeObjectURL(recordedAudioUrl)
      }
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  function clearReconnectTimer() {
    if (reconnectTimerRef.current !== null) {
      window.clearTimeout(reconnectTimerRef.current)
      reconnectTimerRef.current = null
    }
  }

  function scheduleReconnect() {
    clearReconnectTimer()
    reconnectAttemptRef.current += 1
    reconnectTimerRef.current = window.setTimeout(() => {
      if (!isManualDisconnectRef.current) {
        void connect()
      }
    }, 1500)
  }

  async function connect() {
    if (
      socketRef.current &&
      (socketRef.current.readyState === WebSocket.OPEN || socketRef.current.readyState === WebSocket.CONNECTING)
    ) {
      return
    }

    clearReconnectTimer()
    isManualDisconnectRef.current = false

    setConnectionState('connecting')
    setStatusMessage('Connecting...')

    try {
      const socket = new WebSocket(wsUrl)
      socket.binaryType = 'arraybuffer'

      socket.onopen = () => {
        reconnectAttemptRef.current = 0
        setConnectionState('connected')
        setStatusMessage('Streaming audio received')
        connectTranscriptSocket(wsUrl)
      }

      socket.onmessage = async (event) => {
        const raw = await normalizeBinaryMessage(event.data)
        if (!raw) {
          return
        }

        setChunkCount((current) => current + 1)
        setBytesReceived((current) => current + raw.byteLength)

        if (recordingEnabledRef.current) {
          const copy = new Uint8Array(raw)
          recordedChunksRef.current.push(copy)
          setRecordedBytes((current) => current + copy.byteLength)
        }
      }

      socket.onerror = () => {
        setConnectionState('error')
        setStatusMessage('WebSocket error')
      }

      socket.onclose = (event) => {
        socketRef.current = null
        closeTranscriptSocket()

        if (isManualDisconnectRef.current) {
          setConnectionState('disconnected')
          setStatusMessage('Disconnected')
          return
        }

        if (!shouldReconnectForClose(event.code)) {
          setConnectionState('error')
          setStatusMessage(`Closed by server (code ${event.code}${event.reason ? `: ${event.reason}` : ''})`)
          return
        }

        setConnectionState('connecting')
        setStatusMessage(`Disconnected (code ${event.code}). Reconnecting (attempt ${reconnectAttemptRef.current + 1})...`)
        scheduleReconnect()
      }

      socketRef.current = socket
    } catch (error) {
      setConnectionState('error')
      setStatusMessage(`Connect failed: ${stringifyError(error)}`)
      scheduleReconnect()
    }
  }

  function disconnect() {
    isManualDisconnectRef.current = true
    clearReconnectTimer()

    if (socketRef.current) {
      socketRef.current.close()
      socketRef.current = null
    }

    closeTranscriptSocket()

    setConnectionState('disconnected')
    setStatusMessage('Disconnected')
    reconnectAttemptRef.current = 0
  }

  function connectTranscriptSocket(sourceWsUrl: string) {
    closeTranscriptSocket()

    const transcriptUrl = deriveTranscriptUrl(sourceWsUrl)
    const transcriptSocket = new WebSocket(transcriptUrl)

    transcriptSocket.onopen = () => {
      setTranscriptionStatus(`Connected to ${transcriptUrl}`)
    }

    transcriptSocket.onmessage = (event) => {
      const payload = parseTranscriptPayload(event.data)

      if (!payload) {
        return
      }

      if (payload.type === 'status') {
        setTranscriptionStatus(payload.message)
        return
      }

      if (payload.type === 'transcript' && payload.text) {
        const cleaned = normalizeTranscriptText(payload.text)
        if (!cleaned || shouldIgnoreTranscriptFragment(cleaned)) {
          return
        }

        setTranscriptLines((current) => {
          const timestamp = payload.ts ? `[${new Date(payload.ts).toLocaleTimeString()}] ` : ''
          const next = [...current]
          const lastIndex = next.length - 1

          // Merge chunked ASR fragments into the previous line when it is likely a continuation.
          if (lastIndex >= 0 && isLikelyContinuation(next[lastIndex])) {
            const previous = next[lastIndex].replace(/\s+$/, '')
            next[lastIndex] = `${previous} ${cleaned}`.replace(/\s+/g, ' ').trim()
          } else {
            next.push(`${timestamp}${cleaned}`.trim())
          }

          return next.slice(-100)
        })
      }
    }

    transcriptSocket.onclose = (event) => {
      transcriptSocketRef.current = null
      if (!isManualDisconnectRef.current) {
        setTranscriptionStatus(`Transcript socket closed (code ${event.code}${event.reason ? `: ${event.reason}` : ''})`)
      }
    }

    transcriptSocket.onerror = () => {
      setTranscriptionStatus('Transcript socket error')
    }

    transcriptSocketRef.current = transcriptSocket
  }

  function closeTranscriptSocket() {
    if (transcriptSocketRef.current) {
      transcriptSocketRef.current.close()
      transcriptSocketRef.current = null
    }

    setTranscriptionStatus('Transcription socket not connected')
  }

  function startRecording() {
    if (recordedAudioUrl) {
      URL.revokeObjectURL(recordedAudioUrl)
      setRecordedAudioUrl(null)
    }

    recordedChunksRef.current = []
    setRecordedBytes(0)
    recordingEnabledRef.current = true
    setRecording(true)
  }

  function stopRecording() {
    recordingEnabledRef.current = false
    setRecording(false)

    if (recordedChunksRef.current.length === 0) {
      setStatusMessage('Recording stopped (no audio received yet)')
      return
    }

    const wavBlob = buildWavBlob(recordedChunksRef.current)

    if (recordedAudioUrl) {
      URL.revokeObjectURL(recordedAudioUrl)
    }

    setRecordedAudioUrl(URL.createObjectURL(wavBlob))
    setStatusMessage('Recording ready for playback/download')
  }

  function clearRecording() {
    recordingEnabledRef.current = false
    setRecording(false)
    recordedChunksRef.current = []
    setRecordedBytes(0)

    if (recordedAudioUrl) {
      URL.revokeObjectURL(recordedAudioUrl)
      setRecordedAudioUrl(null)
    }
  }

  function clearTranscript() {
    setTranscriptLines([])
  }

  return (
    <main className="page">
      <section className="card">
        <h1>Audio Stream Test Console</h1>
        <p className="hint">
          Connect this client to your relay listener endpoint. Set the WPF sender URL to the relay ingest endpoint.
        </p>

        <label htmlFor="wsUrl">WebSocket listener URL</label>
        <div className="row">
          <input
            id="wsUrl"
            value={wsUrl}
            onChange={(event) => setWsUrl(event.target.value)}
            placeholder="ws://127.0.0.1:8765/listen"
          />
          <button onClick={() => void connect()} disabled={isConnected || connectionState === 'connecting'}>
            Connect
          </button>
          <button onClick={disconnect} disabled={!isConnected && connectionState !== 'connecting'}>
            Disconnect
          </button>
        </div>

        <div className="status-row">
          <span className={`dot dot-${connectionState}`} />
          <span>{statusMessage}</span>
        </div>

        <div className="stats">
          <div>
            <strong>Chunks:</strong> {chunkCount}
          </div>
          <div>
            <strong>Bytes:</strong> {bytesReceived}
          </div>
          <div>
            <strong>Recording:</strong> {recording ? 'ON' : 'OFF'}
          </div>
          <div>
            <strong>Recorded:</strong> {recordedDurationSeconds.toFixed(2)}s ({recordedBytes} bytes)
          </div>
        </div>

        <div className="row">
          <button onClick={startRecording} disabled={recording}>
            Start Recording
          </button>
          <button onClick={stopRecording} disabled={!recording}>
            Stop Recording
          </button>
          <button onClick={clearRecording}>Clear Recording</button>
        </div>

        {recordedAudioUrl ? (
          <div className="recording-panel">
            <audio controls src={recordedAudioUrl} />
            <a href={recordedAudioUrl} download="stream_capture.wav">
              Download WAV
            </a>
          </div>
        ) : null}

        <hr />

        <h2>Live Transcription</h2>
        <p className="hint">{transcriptionStatus}</p>
        <div className="row">
          <button onClick={clearTranscript}>Clear Transcript</button>
        </div>
        <pre className="transcript-box">{transcriptLines.length > 0 ? transcriptLines.join('\n') : 'No transcript yet.'}</pre>
      </section>
    </main>
  )
}

async function normalizeBinaryMessage(data: Blob | ArrayBuffer | string): Promise<ArrayBuffer | null> {
  if (typeof data === 'string') {
    return null
  }

  if (data instanceof ArrayBuffer) {
    return data
  }

  return data.arrayBuffer()
}

function buildWavBlob(chunks: Uint8Array[]): Blob {
  const pcmBytes = chunks.reduce((total, chunk) => total + chunk.byteLength, 0)
  const wavBuffer = new ArrayBuffer(44 + pcmBytes)
  const view = new DataView(wavBuffer)

  writeAscii(view, 0, 'RIFF')
  view.setUint32(4, 36 + pcmBytes, true)
  writeAscii(view, 8, 'WAVE')
  writeAscii(view, 12, 'fmt ')
  view.setUint32(16, 16, true)
  view.setUint16(20, 1, true)
  view.setUint16(22, CHANNELS, true)
  view.setUint32(24, SAMPLE_RATE, true)
  const byteRate = SAMPLE_RATE * CHANNELS * (BITS_PER_SAMPLE / 8)
  view.setUint32(28, byteRate, true)
  const blockAlign = CHANNELS * (BITS_PER_SAMPLE / 8)
  view.setUint16(32, blockAlign, true)
  view.setUint16(34, BITS_PER_SAMPLE, true)
  writeAscii(view, 36, 'data')
  view.setUint32(40, pcmBytes, true)

  let offset = 44
  for (const chunk of chunks) {
    new Uint8Array(wavBuffer, offset, chunk.byteLength).set(chunk)
    offset += chunk.byteLength
  }

  return new Blob([wavBuffer], { type: 'audio/wav' })
}

function writeAscii(view: DataView, offset: number, text: string) {
  for (let i = 0; i < text.length; i += 1) {
    view.setUint8(offset + i, text.charCodeAt(i))
  }
}

function stringifyError(error: unknown): string {
  if (error instanceof Error) {
    return error.message
  }

  return String(error)
}

function shouldReconnectForClose(code: number): boolean {
  if (code === 1000) {
    return true
  }

  if (code === 1002 || code === 1003 || code === 1007 || code === 1008) {
    return false
  }

  return true
}

function normalizeTranscriptText(text: string): string {
  return text
    .replace(/\s+/g, ' ')
    .replace(/\s+([,.!?;:])/g, '$1')
    .replace(/\bemail\.com\b/gi, 'email.com')
    .trim()
}

function shouldIgnoreTranscriptFragment(text: string): boolean {
  const lowered = text.toLowerCase()

  // Common chunk hallucinations from Whisper-like models in short windows.
  if (lowered === 'you' || lowered === 'you.' || lowered === 'you?') {
    return true
  }

  return false
}

function isLikelyContinuation(previousLine: string): boolean {
  const body = previousLine.replace(/^\[[^\]]+\]\s*/, '')
  if (!body) {
    return false
  }

  return !/[.!?]"?$/.test(body)
}

function deriveTranscriptUrl(listenUrl: string): string {
  const parsed = new URL(listenUrl)
  parsed.pathname = '/transcript'
  parsed.search = ''
  return parsed.toString()
}

type TranscriptPayload =
  | {
      type: 'status'
      message: string
    }
  | {
      type: 'transcript'
      text: string
      ts?: string
    }

function parseTranscriptPayload(data: string | ArrayBuffer | Blob): TranscriptPayload | null {
  if (typeof data !== 'string') {
    return null
  }

  try {
    const parsed = JSON.parse(data)
    if (!parsed || typeof parsed !== 'object' || typeof parsed.type !== 'string') {
      return null
    }

    if (parsed.type === 'status' && typeof parsed.message === 'string') {
      return {
        type: 'status',
        message: parsed.message,
      }
    }

    if (parsed.type === 'transcript' && typeof parsed.text === 'string') {
      return {
        type: 'transcript',
        text: parsed.text,
        ts: typeof parsed.ts === 'string' ? parsed.ts : undefined,
      }
    }

    return null
  } catch {
    return null
  }
}

export default App
