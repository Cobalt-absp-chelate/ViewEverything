import { useRef, useState } from 'react'
import { ZoomIn, ZoomOut, Maximize, RotateCw, FlipHorizontal, Save, Undo2 } from 'lucide-react'
import { markDirty, preview, saveAs, type Item } from './bridge'
export default function Picture({ file }: { file: Item }) {
  const img = useRef<HTMLImageElement>(null)
  const [zoom, scale] = useState(1),
    [turn, rotate] = useState(0),
    [flip, mirror] = useState(false)
  const [light, brightness] = useState(100),
    [size, resize] = useState([0, 0])
  const [error, report] = useState(''),
    [fmt, format] = useState('png')
  const [pos, move] = useState({ x: 0, y: 0 })
  const dragging = useRef<{ x: number; y: number } | null>(null)
  const reset = () => {
    scale(1)
    move({ x: 0, y: 0 })
  }
  function change(t: number, m: boolean, b: number) {
    rotate(t % 4)
    mirror(m)
    brightness(b)
    markDirty(file.url, t % 4 !== 0 || m || b !== 100)
  }
  async function exportImage() {
    const source = img.current!
    const canvas = document.createElement('canvas')
    canvas.width = size[turn % 2]
    canvas.height = size[1 - (turn % 2)]
    try {
      const ctx = canvas.getContext('2d')!
      if (fmt === 'jpeg') {
        ctx.fillStyle = '#fff'
        ctx.fillRect(0, 0, canvas.width, canvas.height)
      }
      ctx.translate(canvas.width / 2, canvas.height / 2)
      ctx.rotate((turn * Math.PI) / 2)
      ctx.scale(flip ? -1 : 1, 1)
      ctx.filter = 'brightness(' + light + '%)'
      ctx.drawImage(source, -size[0] / 2, -size[1] / 2, size[0], size[1])
      const blob = await new Promise<Blob | null>((r) => canvas.toBlob(r, 'image/' + fmt, 0.94))
      if (!blob) throw Error()
      if (
        await saveAs(
          file.name.replace(/\.[^.]+$/, '') + '-副本.' + fmt,
          new Uint8Array(await blob.arrayBuffer()),
        )
      )
        markDirty(file.url, false)
    } catch {
      report('图片过大或无法导出')
    }
  }
  function bump(ratio: number) {
    scale(Math.max(0.05, Math.min(32, zoom * ratio)))
  }
  return (
    <div className="view">
      {!preview && (
        <div className="tools">
          <button title="缩小" onClick={() => bump(0.8)}>
            <ZoomOut />
          </button>
          <button title="适应窗口" onClick={reset}>
            <Maximize />
            {Math.round(zoom * 100)}%
          </button>
          <button title="放大" onClick={() => bump(1.25)}>
            <ZoomIn />
          </button>
          <button title="顺时针旋转" onClick={() => change(turn + 1, flip, light)}>
            <RotateCw />
          </button>
          <button title="水平翻转" aria-pressed={flip} onClick={() => change(turn, !flip, light)}>
            <FlipHorizontal />
          </button>
          亮度
          <input
            type="range"
            min="10"
            max="200"
            value={light}
            onChange={(e) => change(turn, flip, +e.target.value)}
          />
          <button
            title="还原"
            onClick={() => {
              reset()
              change(0, false, 100)
            }}
          >
            <Undo2 />
          </button>
          <select className="end" value={fmt} onChange={(e) => format(e.target.value)}>
            {['png', 'jpeg', 'webp'].map((v) => (
              <option key={v} value={v}>
                {v.toUpperCase()}
              </option>
            ))}
          </select>
          <button disabled={!size[0]} onClick={exportImage}>
            <Save />
            导出
          </button>
        </div>
      )}
      <div
        className="picture"
        onWheel={(e) => bump(e.deltaY < 0 ? 1.12 : 1 / 1.12)}
        onDoubleClick={reset}
        onPointerDown={(e) => {
          dragging.current = { x: e.clientX - pos.x, y: e.clientY - pos.y }
          e.currentTarget.setPointerCapture(e.pointerId)
        }}
        onPointerMove={(e) => {
          if (dragging.current) move({ x: e.clientX - dragging.current.x, y: e.clientY - dragging.current.y })
        }}
        onLostPointerCapture={() => (dragging.current = null)}
      >
        {error ? (
          <span>{error}</span>
        ) : (
          <img
            crossOrigin="anonymous"
            draggable={false}
            alt={file.name}
            ref={img}
            src={file.url}
            onError={() => report('无法解码此图片')}
            onLoad={(e) => resize([e.currentTarget.naturalWidth, e.currentTarget.naturalHeight])}
            style={{
              maxWidth: turn % 2 ? '96cqh' : '96cqw',
              maxHeight: turn % 2 ? '96cqw' : '96cqh',
              transform:
                'translate(' +
                pos.x +
                'px,' +
                pos.y +
                'px) rotate(' +
                turn * 90 +
                'deg) scale(' +
                (flip ? -zoom : zoom) +
                ',' +
                zoom +
                ')',
              filter: 'brightness(' + light + '%)',
            }}
          />
        )}
        {size[0] > 0 && !preview && <span className="dimensions">{size.join(' × ')}</span>}
      </div>
    </div>
  )
}
