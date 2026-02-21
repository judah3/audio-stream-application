import { WebSocketServer } from 'ws'

const PORT = Number(process.env.PORT ?? 8765)
const SAMPLE_RATE = 16000
const CHANNELS = 1
const BITS_PER_SAMPLE = 16

const RAW_PROVIDER = process.env.TRANSCRIBE_PROVIDER ?? 'openai'
const TRANSCRIBE_PROVIDER = RAW_PROVIDER.split('|')[0].trim().toLowerCase()
const OPENAI_API_KEY = process.env.OPENAI_API_KEY ?? ''
const TRANSCRIBE_MODEL = process.env.TRANSCRIBE_MODEL ?? 'whisper-1'
const TRANSCRIBE_INTERVAL_MS = Number(process.env.TRANSCRIBE_INTERVAL_MS ?? 4000)
const TRANSCRIBE_MIN_BYTES = Number(process.env.TRANSCRIBE_MIN_BYTES ?? 32000)
const TRANSCRIBE_LANGUAGE = process.env.TRANSCRIBE_LANGUAGE ?? ''
const TRANSCRIBE_PROMPT =
  process.env.TRANSCRIBE_PROMPT ??
  'Transcribe verbatim English speech with proper punctuation. Do not add speaker labels. Preserve emails and numbers.'
const WHISPERLIVE_URL = process.env.WHISPERLIVE_URL ?? 'http://127.0.0.1:9090/v1/audio/transcriptions'

const listeners = new Set()
const transcriptListeners = new Set()
let totalBinaryMessages = 0
let totalBytes = 0

let transcriptionChunks = []
let transcriptionBytes = 0
let transcriptionInFlight = false

const wss = new WebSocketServer({ port: PORT })

wss.on('connection', (socket, request) => {
  const url = request.url ?? '/'

  if (url.startsWith('/listen')) {
    listeners.add(socket)
    console.log(`[listen] client connected (${listeners.size} listeners)`)

    socket.on('close', () => {
      listeners.delete(socket)
      console.log(`[listen] client disconnected (${listeners.size} listeners)`)
    })

    socket.on('error', () => {
      listeners.delete(socket)
    })

    return
  }

  if (url.startsWith('/transcript')) {
    transcriptListeners.add(socket)
    console.log(`[transcript] client connected (${transcriptListeners.size} listeners)`)

    socket.on('close', () => {
      transcriptListeners.delete(socket)
      console.log(`[transcript] client disconnected (${transcriptListeners.size} listeners)`)
    })

    socket.on('error', () => {
      transcriptListeners.delete(socket)
    })

    broadcastTranscript({
      type: 'status',
      message: buildTranscriptionStatus(),
    })

    return
  }

  if (url.startsWith('/ingest') || url.startsWith('/audio')) {
    console.log(`[ingest] sender connected on ${url}`)

    socket.on('message', (data, isBinary) => {
      if (!isBinary) {
        console.log('[ingest] ignoring text frame')
        return
      }

      const payloadSize = data.length ?? data.byteLength ?? 0
      totalBinaryMessages += 1
      totalBytes += payloadSize

      if (totalBinaryMessages % 25 === 0) {
        console.log(
          `[ingest] ${totalBinaryMessages} binary frames, ${totalBytes} bytes total, ${listeners.size} listener(s)`,
        )
      }

      for (const listener of listeners) {
        if (listener.readyState === 1) {
          listener.send(data, { binary: true })
        }
      }

      if (isTranscriptionEnabled()) {
        const chunk = Buffer.isBuffer(data) ? data : Buffer.from(data)
        transcriptionChunks.push(chunk)
        transcriptionBytes += chunk.byteLength
      }
    })

    socket.on('close', () => {
      console.log('[ingest] sender disconnected')
    })

    return
  }

  socket.close(1008, 'Use /ingest, /audio, /listen, or /transcript path')
})

wss.on('listening', () => {
  console.log(`Relay listening on ws://127.0.0.1:${PORT}`)
  console.log(`Ingest endpoint: ws://127.0.0.1:${PORT}/ingest`)
  console.log(`Compatible ingest endpoint: ws://127.0.0.1:${PORT}/audio`)
  console.log(`Listener endpoint: ws://127.0.0.1:${PORT}/listen`)
  console.log(`Transcript endpoint: ws://127.0.0.1:${PORT}/transcript`)

  if (RAW_PROVIDER.includes('|')) {
    console.log(`[transcript] TRANSCRIBE_PROVIDER="${RAW_PROVIDER}" resolved to "${TRANSCRIBE_PROVIDER}".`)
  }

  console.log(`[transcript] ${buildTranscriptionStatus()}`)
})

wss.on('error', (error) => {
  if (error && typeof error === 'object' && 'code' in error && error.code === 'EADDRINUSE') {
    console.error(`Port ${PORT} is already in use.`)
    console.error('Stop the process using that port, or run with another port (example: $env:PORT=8770; npm run relay).')
    process.exit(1)
  }

  console.error('Relay failed to start:', error)
  process.exit(1)
})

setInterval(async () => {
  if (!isTranscriptionEnabled()) {
    return
  }

  if (transcriptionInFlight) {
    return
  }

  if (transcriptionBytes < TRANSCRIBE_MIN_BYTES) {
    return
  }

  transcriptionInFlight = true

  const pcmBuffer = Buffer.concat(transcriptionChunks, transcriptionBytes)
  transcriptionChunks = []
  transcriptionBytes = 0

  try {
    const wav = pcm16ToWav(pcmBuffer)
    const text = await transcribeAudio(wav)

    if (text) {
      broadcastTranscript({
        type: 'transcript',
        text,
        ts: new Date().toISOString(),
      })
    }
  } catch (error) {
    const message = stringifyError(error)
    console.error('[transcript] transcription error:', message)
    broadcastTranscript({
      type: 'status',
      message: `Transcription error: ${message}`,
    })
  } finally {
    transcriptionInFlight = false
  }
}, TRANSCRIBE_INTERVAL_MS)

async function transcribeAudio(wavBuffer) {
  if (TRANSCRIBE_PROVIDER === 'whisperlive') {
    return transcribeWithWhisperLive(wavBuffer)
  }

  return transcribeWithOpenAi(wavBuffer)
}

async function transcribeWithOpenAi(wavBuffer) {
  const form = new FormData()
  const file = new File([wavBuffer], 'chunk.wav', { type: 'audio/wav' })

  form.append('file', file)
  form.append('model', TRANSCRIBE_MODEL)

  if (TRANSCRIBE_LANGUAGE) {
    form.append('language', TRANSCRIBE_LANGUAGE)
  }
  // if (TRANSCRIBE_PROMPT) {
  //   form.append('prompt', TRANSCRIBE_PROMPT)
  // }

  const response = await fetch('https://api.openai.com/v1/audio/transcriptions', {
    method: 'POST',
    headers: {
      Authorization: `Bearer ${OPENAI_API_KEY}`,
    },
    body: form,
  })

  if (!response.ok) {
    const details = await response.text()
    throw new Error(`HTTP ${response.status}: ${details}`)
  }

  const json = await response.json()
  const text = typeof json.text === 'string' ? json.text.trim() : ''
  return text
}

async function transcribeWithWhisperLive(wavBuffer) {
  const form = new FormData()
  const file = new File([wavBuffer], 'chunk.wav', { type: 'audio/wav' })

  form.append('file', file)
  form.append('model', TRANSCRIBE_MODEL)

  if (TRANSCRIBE_LANGUAGE) {
    form.append('language', TRANSCRIBE_LANGUAGE)
  }
  // if (TRANSCRIBE_PROMPT) {
  //   form.append('prompt', TRANSCRIBE_PROMPT)
  // }

  const response = await fetch(WHISPERLIVE_URL, {
    method: 'POST',
    body: form,
  })

  if (!response.ok) {
    const details = await response.text()
    throw new Error(`HTTP ${response.status}: ${details}`)
  }

  const json = await response.json()
  const text = typeof json.text === 'string' ? json.text.trim() : ''
  return text
}

function isTranscriptionEnabled() {
  if (TRANSCRIBE_PROVIDER === 'whisperlive') {
    return Boolean(WHISPERLIVE_URL)
  }

  if (TRANSCRIBE_PROVIDER === 'openai') {
    return Boolean(OPENAI_API_KEY)
  }

  return false
}

function buildTranscriptionStatus() {
  if (TRANSCRIBE_PROVIDER === 'whisperlive') {
    if (!WHISPERLIVE_URL) {
      return 'Transcription disabled: WHISPERLIVE_URL is empty.'
    }

    return `Transcription enabled (provider=whisperlive, url=${WHISPERLIVE_URL}, model=${TRANSCRIBE_MODEL}, interval=${TRANSCRIBE_INTERVAL_MS}ms, minBytes=${TRANSCRIBE_MIN_BYTES})`
  }

  if (TRANSCRIBE_PROVIDER === 'openai') {
    if (!OPENAI_API_KEY) {
      return 'Transcription disabled: OPENAI_API_KEY not set for provider=openai.'
    }

    return `Transcription enabled (provider=openai, model=${TRANSCRIBE_MODEL}, interval=${TRANSCRIBE_INTERVAL_MS}ms, minBytes=${TRANSCRIBE_MIN_BYTES})`
  }

  return `Transcription disabled: unsupported TRANSCRIBE_PROVIDER=${TRANSCRIBE_PROVIDER}. Use whisperlive or openai.`
}

function pcm16ToWav(pcmBytes) {
  const blockAlign = CHANNELS * (BITS_PER_SAMPLE / 8)
  const byteRate = SAMPLE_RATE * blockAlign
  const wavSize = 44 + pcmBytes.length
  const wav = Buffer.allocUnsafe(wavSize)

  wav.write('RIFF', 0, 4, 'ascii')
  wav.writeUInt32LE(36 + pcmBytes.length, 4)
  wav.write('WAVE', 8, 4, 'ascii')
  wav.write('fmt ', 12, 4, 'ascii')
  wav.writeUInt32LE(16, 16)
  wav.writeUInt16LE(1, 20)
  wav.writeUInt16LE(CHANNELS, 22)
  wav.writeUInt32LE(SAMPLE_RATE, 24)
  wav.writeUInt32LE(byteRate, 28)
  wav.writeUInt16LE(blockAlign, 32)
  wav.writeUInt16LE(BITS_PER_SAMPLE, 34)
  wav.write('data', 36, 4, 'ascii')
  wav.writeUInt32LE(pcmBytes.length, 40)
  pcmBytes.copy(wav, 44)

  return wav
}

function broadcastTranscript(payload) {
  const message = JSON.stringify(payload)

  for (const listener of transcriptListeners) {
    if (listener.readyState === 1) {
      listener.send(message)
    }
  }
}

function stringifyError(error) {
  if (error instanceof Error) {
    return error.message
  }

  return String(error)
}
