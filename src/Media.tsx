import { useCallback, useRef, useState } from 'react'
import {
  Camera,
  Maximize2,
  Music2,
  Pause,
  Play,
  RotateCcw,
  RotateCw,
  Scissors,
  Volume2,
  VolumeX,
} from 'lucide-react'
import { preview, saveAs, type Item } from './bridge'
import { Button, Surface } from './Themes'
import './media.css'

const videoExtensions = new Set(['mp4', 'mov', 'm4v', 'webm', 'ogv', 'mkv', 'avi', 'mpeg', 'mpg'])
const playbackSpeeds = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2]
const mediaEvents = [
  'loadedmetadata',
  'durationchange',
  'timeupdate',
  'loadeddata',
  'seeking',
  'seeked',
  'volumechange',
  'ratechange',
  'play',
  'pause',
  'ended',
  'emptied',
]

function formatTime(seconds: number) {
  const total = Math.max(0, Math.floor(seconds))
  const hours = Math.floor(total / 3600)
  const minutes = Math.floor(total / 60) % 60
  const remainder = String(total % 60).padStart(2, '0')
  return hours ? `${hours}:${String(minutes).padStart(2, '0')}:${remainder}` : `${minutes}:${remainder}`
}

function wavClip(audio: AudioBuffer, start: number, end: number) {
  const sampleRate = audio.sampleRate
  const firstFrame = Math.min(audio.length, Math.round(start * sampleRate))
  const finalFrame = Math.min(audio.length, Math.round(end * sampleRate))
  const frameCount = finalFrame - firstFrame
  const channelCount = audio.numberOfChannels
  const bytesPerFrame = channelCount * 2
  const dataSize = frameCount * bytesPerFrame

  if (frameCount < 1) throw new Error('裁剪区间太短')
  if (dataSize > 0xffffffff - 36) throw new Error('裁剪区间超出 WAV 文件的大小限制')

  const bytes = new Uint8Array(44 + dataSize)
  const view = new DataView(bytes.buffer)
  const encoder = new TextEncoder()
  bytes.set(encoder.encode('RIFF'), 0)
  view.setUint32(4, 36 + dataSize, true)
  bytes.set(encoder.encode('WAVEfmt '), 8)
  view.setUint32(16, 16, true)
  view.setUint16(20, 1, true)
  view.setUint16(22, channelCount, true)
  view.setUint32(24, sampleRate, true)
  view.setUint32(28, sampleRate * bytesPerFrame, true)
  view.setUint16(32, bytesPerFrame, true)
  view.setUint16(34, 16, true)
  bytes.set(encoder.encode('data'), 36)
  view.setUint32(40, dataSize, true)

  for (let channel = 0; channel < channelCount; channel++) {
    const samples = audio.getChannelData(channel)
    let offset = 44 + channel * 2

    for (let index = firstFrame; index < finalFrame; index++) {
      const sample = Math.max(-1, Math.min(1, samples[index]))
      view.setInt16(offset, sample * (sample < 0 ? 32768 : 32767), true)
      offset += bytesPerFrame
    }
  }

  return bytes
}

async function decodeTrack(url: string, signal: AbortSignal) {
  const response = await fetch(url, { signal })
  if (!response.ok) throw new Error('无法读取音频文件')
  const bytes = await response.arrayBuffer()
  const context = new AudioContext()
  try {
    return await context.decodeAudioData(bytes)
  } catch {
    throw new Error('无法解码这个音频格式')
  } finally {
    await context.close().catch(() => undefined)
  }
}

async function captureFrame(video: HTMLVideoElement) {
  const canvas = document.createElement('canvas')
  canvas.width = video.videoWidth
  canvas.height = video.videoHeight
  const context = canvas.getContext('2d')
  if (!context) throw new Error('无法生成截图')
  context.drawImage(video, 0, 0)
  const image = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/png'))
  if (!image) throw new Error('无法生成截图')
  return new Uint8Array(await image.arrayBuffer())
}

export default function Media({ file }: { file: Item }) {
  return <MediaPlayer key={file.url} file={file} />
}

function MediaPlayer({ file }: { file: Item }) {
  const isVideo = videoExtensions.has(file.ext.toLowerCase())
  const media = useRef<HTMLMediaElement>(null)
  const audioBuffer = useRef<AudioBuffer | null>(null)
  const task = useRef<AbortController | null>(null)
  const [ready, setReady] = useState(false)
  const [playing, setPlaying] = useState(false)
  const [duration, setDuration] = useState(0)
  const [position, setPosition] = useState(0)
  const [volume, setVolume] = useState(1)
  const [muted, setMuted] = useState(false)
  const [speed, setSpeed] = useState(1)
  const [frameAvailable, setFrameAvailable] = useState(false)
  const [trim, showTrim] = useState(false)
  const [start, setStart] = useState('0')
  const [end, setEnd] = useState('')
  const [busy, setBusy] = useState(false)
  const [status, setStatus] = useState('')
  const [failure, setFailure] = useState(false)

  const attachMedia = useCallback((node: HTMLMediaElement | null) => {
    media.current = node
    if (!node) return
    const listeners = new AbortController()

    function syncPlayback() {
      if (!node) return
      setReady(!node.error && node.readyState >= HTMLMediaElement.HAVE_METADATA)
      setDuration(Number.isFinite(node.duration) ? node.duration : 0)
      setPosition(node.currentTime)
      setVolume(node.volume)
      setMuted(node.muted)
      setSpeed(node.playbackRate)
      setPlaying(!node.paused && !node.ended && !node.error)
      setFrameAvailable(!node.error && !node.seeking && node.readyState >= HTMLMediaElement.HAVE_CURRENT_DATA)
    }

    for (const event of mediaEvents) {
      node.addEventListener(event, syncPlayback, { signal: listeners.signal })
    }
    node.addEventListener(
      'error',
      () => {
        syncPlayback()
        setStatus('无法播放该文件，当前系统可能不支持此编码')
        setFailure(true)
      },
      { signal: listeners.signal },
    )
    syncPlayback()

    return () => {
      listeners.abort()
      task.current?.abort()
      node.pause()
      media.current = null
    }
  }, [])

  function seek(value: number) {
    const node = media.current
    if (!node || !duration) return
    node.currentTime = Math.max(0, Math.min(value, duration))
    setPosition(node.currentTime)
  }

  async function togglePlayback() {
    const node = media.current
    if (!node) return
    if (!node.paused) {
      node.pause()
      return
    }

    try {
      await node.play()
    } catch {
      if (media.current === node) reportError('无法开始播放该文件')
    }
  }

  function reportError(message: string) {
    setStatus(message)
    setFailure(true)
  }

  function toggleTrim() {
    if (!trim && !end) setEnd(String(duration))
    showTrim(!trim)
  }

  async function exportCopy(suffix: string, makeBytes: (signal: AbortSignal) => Promise<Uint8Array>) {
    if (task.current) return
    const controller = new AbortController()
    task.current = controller
    setBusy(true)
    setStatus('')
    setFailure(false)

    try {
      const output = await makeBytes(controller.signal)
      if (controller.signal.aborted) return
      const baseName = file.name.replace(/\.[^.]+$/, '') || file.name
      const saved = await saveAs(baseName + suffix, output)
      if (saved && !controller.signal.aborted) setStatus('已保存副本')
    } catch (error) {
      if (!controller.signal.aborted) reportError(error instanceof Error ? error.message : '无法导出文件')
    } finally {
      task.current = null
      if (!controller.signal.aborted) setBusy(false)
    }
  }

  function exportTrim() {
    const from = Number(start)
    const to = Number(end)
    if (
      !start.trim() ||
      !end.trim() ||
      !Number.isFinite(from) ||
      !Number.isFinite(to) ||
      from < 0 ||
      to <= from ||
      to > duration
    ) {
      reportError('请输入有效的开始和结束时间')
      return
    }

    void exportCopy('-裁剪.wav', async (signal) => {
      const audio = audioBuffer.current ?? (await decodeTrack(file.url, signal))
      signal.throwIfAborted()
      audioBuffer.current = audio
      return wavClip(audio, from, to)
    })
  }

  function exportFrame() {
    const video = media.current
    if (
      !(video instanceof HTMLVideoElement) ||
      !video.videoWidth ||
      video.seeking ||
      video.readyState < HTMLMediaElement.HAVE_CURRENT_DATA
    )
      return
    const timestamp = formatTime(video.currentTime).replaceAll(':', '-')
    void exportCopy(`-${timestamp}.png`, () => captureFrame(video))
  }

  async function fullscreen() {
    const player = media.current?.closest('.media')
    if (!player) return
    try {
      if (document.fullscreenElement === player) await document.exitFullscreen()
      else await player.requestFullscreen()
    } catch {
      reportError('无法切换到全屏')
    }
  }

  return (
    <div className={`media ${isVideo ? 'media-video' : 'media-audio'}`}>
      <div className="media-stage">
        {isVideo ? (
          <video
            ref={attachMedia}
            crossOrigin="anonymous"
            src={file.url}
            preload="auto"
            playsInline
            aria-label={file.name}
            onClick={() => {
              if (ready) void togglePlayback()
            }}
            onDoubleClick={() => {
              if (ready) void fullscreen()
            }}
          />
        ) : (
          <>
            <audio ref={attachMedia} src={file.url} preload="metadata" />
            <div className="media-track">
              <span className="media-cover" aria-hidden="true">
                <Music2 size={58} strokeWidth={1.3} />
              </span>
              <h2 title={file.name}>{file.name}</h2>
              <span className="media-format">{file.ext.toUpperCase()}</span>
            </div>
          </>
        )}
      </div>
      <Surface className="media-controls" as="section" variant="bar" aria-label="播放控制">
        <div className="media-timeline">
          <span>{formatTime(position)}</span>
          <input
            type="range"
            aria-label="播放进度"
            aria-valuetext={formatTime(position)}
            min={0}
            max={duration || 1}
            step={0.01}
            value={Math.min(position, duration)}
            disabled={!duration}
            onChange={(event) => seek(event.currentTarget.valueAsNumber)}
          />
          <span>{duration ? formatTime(duration) : '—'}</span>
        </div>
        <div className="media-transport">
          <div className="media-control-group">
            <Button
              title="后退 5 秒"
              aria-label="后退 5 秒"
              disabled={!duration}
              icon={<RotateCcw />}
              onClick={() => seek(position - 5)}
            />
            <Button
              appearance="primary"
              title={playing ? '暂停' : '播放'}
              aria-label={playing ? '暂停' : '播放'}
              disabled={!ready}
              icon={playing ? <Pause /> : <Play />}
              onClick={() => void togglePlayback()}
            />
            <Button
              title="前进 5 秒"
              aria-label="前进 5 秒"
              disabled={!duration}
              icon={<RotateCw />}
              onClick={() => seek(position + 5)}
            />
          </div>
          <div className="media-control-group">
            <Button
              title={muted || !volume ? '取消静音' : '静音'}
              aria-label={muted || !volume ? '取消静音' : '静音'}
              icon={muted || !volume ? <VolumeX /> : <Volume2 />}
              onClick={() => {
                const node = media.current
                if (!node) return
                if (!node.volume) {
                  node.volume = 0.8
                  node.muted = false
                } else {
                  node.muted = !node.muted
                }
              }}
            />
            <input
              type="range"
              className="media-volume"
              aria-label="音量"
              min={0}
              max={1}
              step={0.05}
              value={muted ? 0 : volume}
              onChange={(event) => {
                const node = media.current
                if (!node) return
                node.volume = event.currentTarget.valueAsNumber
                node.muted = false
              }}
            />
            <select
              className="media-speed"
              title="播放速度"
              aria-label="播放速度"
              value={speed}
              onChange={(event) => {
                if (media.current) media.current.playbackRate = Number(event.currentTarget.value)
              }}
            >
              {playbackSpeeds.map((rate) => (
                <option key={rate} value={rate}>
                  {rate}×
                </option>
              ))}
            </select>
          </div>
          {isVideo ? (
            <div className="media-control-group">
              {!preview && (
                <Button
                  title="保存当前帧"
                  aria-label="保存当前帧"
                  icon={<Camera />}
                  disabled={!frameAvailable || busy}
                  onClick={exportFrame}
                />
              )}
              <Button
                title="全屏"
                aria-label="全屏"
                icon={<Maximize2 />}
                disabled={!ready}
                onClick={() => void fullscreen()}
              />
            </div>
          ) : (
            !preview && (
              <Button aria-expanded={trim} disabled={!duration} icon={<Scissors />} onClick={toggleTrim}>
                裁剪
              </Button>
            )
          )}
        </div>
        {trim && (
          <div className="media-trim">
            <label>
              开始（秒）
              <input
                type="number"
                min={0}
                max={duration}
                step="any"
                value={start}
                onChange={(event) => setStart(event.currentTarget.value)}
              />
            </label>
            <Button disabled={busy} onClick={() => setStart(String(Math.min(position, duration)))}>
              使用当前位置
            </Button>
            <label>
              结束（秒）
              <input
                type="number"
                min={0}
                max={duration}
                step="any"
                value={end}
                onChange={(event) => setEnd(event.currentTarget.value)}
              />
            </label>
            <Button disabled={busy} onClick={() => setEnd(String(Math.min(position, duration)))}>
              使用当前位置
            </Button>
            <Button appearance="secondary" disabled={busy} onClick={exportTrim}>
              导出 WAV
            </Button>
          </div>
        )}
        {(busy || status) && (
          <div className="media-status" role={failure ? 'alert' : 'status'}>
            {busy ? '正在处理…' : status}
          </div>
        )}
      </Surface>
    </div>
  )
}
