import { lazy, useEffect, useRef, useState } from 'react'
import { ArrowLeft, ArrowRight, Save, WrapText, FilePenLine, Eye, CaseSensitive, Search } from 'lucide-react'
import { markDirty, preview, saveAs, formatSize, type Item } from './bridge'
import './reader.css'

const Book = lazy(() => import('./Book'))
const Office = lazy(() => import('./Office'))
const Picture = lazy(() => import('./Picture'))
const Media = lazy(() => import('./Media'))
const Archive = lazy(() => import('./Archive'))
const Markdown = lazy(() => import('./Markdown'))
export default function Reader({ file, active }: { file: Item; active: boolean }) {
  const { ext } = file
  if (ext === 'epub') return <Book file={file} />
  if (/^(docx|xlsx?|pptx|csv|tsv|pdf)$/.test(ext)) return <Office {...file} preview={preview} />
  if (/^(png|jpe?g|jfif|webp|svg|gif|bmp|ico|avif|tiff?)$/.test(ext)) return <Picture file={file} />
  if (/^(wav|flac|mp3|m4a|ogg|mp4|m4v|webm|mov|opus|aac|mkv|ogv|avi|mpeg|mpg)$/.test(ext))
    return <Media file={file} />
  if (/^(zip|jar|cbz|apk|rar|7z|tar|gz|tgz|bz2|tbz|tbz2|xz|txz)$/.test(ext)) return <Archive file={file} />
  return <TextReader file={file} active={active} />
}

const block = 512 * 1024
function hex(bytes: Uint8Array, offset: number) {
  const lines = []
  for (let i = 0; i < bytes.length; i += 16) {
    const row = Array.from(bytes.subarray(i, i + 16))
    lines.push(
      (offset + i).toString(16).padStart(8, '0') +
        '    ' +
        row
          .map((n) => n.toString(16).padStart(2, '0'))
          .join(' ')
          .padEnd(48) +
        '   ' +
        row.map((n) => (n >= 32 && n < 127 ? String.fromCharCode(n) : '·')).join(''),
    )
  }
  return lines.join('\n')
}
function detect(data: Uint8Array) {
  if (data[0] === 255 && data[1] === 254) return 'utf-16le'
  if (data[0] === 254 && data[1] === 255) return 'utf-16be'
  if (data.subarray(0, 8192).includes(0)) return 'hex'
  try {
    new TextDecoder('utf-8', { fatal: true }).decode(data.subarray(0, 65536), { stream: true })
    return 'utf-8'
  } catch {
    return 'gb18030'
  }
}
function TextReader({ file: f, active }: { file: Item; active: boolean }) {
  const doc = f.ext === 'doc',
    md = /^(md|markdown|mdown)$/.test(f.ext)
  const large = f.size > 4 * 1024 * 1024 && !doc
  const [page, setPage] = useState(0),
    [text, setText] = useState(''),
    [busy, loading] = useState(true)
  const [encoding, charset] = useState('auto'),
    [detected, detectAs] = useState('utf-8')
  const [error, report] = useState(''),
    [changed, setChanged] = useState(false)
  const [render, show] = useState(md && !large),
    [wrap, toggle] = useState(true),
    [search, query] = useState('')
  const area = useRef<HTMLTextAreaElement>(null),
    revision = useRef(0)
  const binary = detected === 'hex',
    readonly = large || preview || binary
  const span = binary ? 16384 : block
  const pages = Math.max(1, Math.ceil(f.size / span))
  useEffect(() => {
    const task = new AbortController()
    const read = async () => {
      loading(true)
      report('')
      const offset = page * span
      const part = large || binary
      const padding = large && !binary ? 4 : 0
      const start = Math.max(0, offset - padding)
      const res = await fetch(f.url, {
        signal: task.signal,
        headers: part ? { Range: 'bytes=' + start + '-' + (offset + span + padding - 1) } : {},
      })
      if (!res.ok) throw Error('无法读取文件')
      const bytes = new Uint8Array(await res.arrayBuffer())
      if (task.signal.aborted) return
      let value = ''
      if (doc) {
        const { extract } = await import('./legacy')
        value = extract(bytes)
      } else {
        const enc = encoding === 'auto' ? (page ? detected : detect(bytes)) : encoding
        detectAs(enc)
        let a = offset - start,
          b = part ? Math.min(bytes.length, a + span) : bytes.length
        if (enc === 'utf-8') {
          while (a < bytes.length && (bytes[a] & 192) === 128) a++
          while (b < bytes.length && (bytes[b] & 192) === 128) b++
        }
        value =
          enc === 'hex'
            ? hex(bytes.subarray(a, a + 16384), offset)
            : new TextDecoder(enc).decode(bytes.subarray(a, b))
      }
      if (!task.signal.aborted) {
        setText(value)
        loading(false)
        if (area.current) area.current.scrollTop = 0
      }
    }
    read().catch((e) => {
      if (!task.signal.aborted) {
        report(e.message)
        loading(false)
      }
    })
    return () => task.abort()
  }, [page, encoding, f.url, binary])
  function edit(s: string) {
    revision.current++
    setText(s)
    if (!changed) {
      setChanged(true)
      markDirty(f.url, true)
    }
  }
  async function save() {
    if (busy || readonly || (error && !text)) return
    const version = revision.current
    const name = doc ? f.name.replace(/\.doc$/i, '.txt') : f.name
    if ((await saveAs(name, text)) && version === revision.current) {
      markDirty(f.url, false)
      setChanged(false)
    }
  }
  useEffect(() => {
    if (!active || readonly) return
    const listener = (e: KeyboardEvent) => {
      if (e.ctrlKey && e.key.toLowerCase() === 's') {
        e.preventDefault()
        void save()
      }
    }
    window.addEventListener('keydown', listener)
    return () => window.removeEventListener('keydown', listener)
  })
  function find() {
    const el = area.current
    if (!el || !search) return
    let i = text.indexOf(search, el.selectionEnd)
    if (i < 0) i = text.indexOf(search)
    if (i >= 0) {
      el.focus()
      el.setSelectionRange(i, i + search.length)
      el.blur()
      el.focus()
    }
  }
  return (
    <div className="view">
      {(!preview || large || binary) && (
        <div className="tools">
          {md && !large && (
            <button onClick={() => show(!render)}>
              {render ? <FilePenLine /> : <Eye />}
              {render ? '编辑' : '预览'}
            </button>
          )}
          {!render && !binary && (
            <button title="自动换行" aria-pressed={wrap} onClick={() => toggle(!wrap)}>
              <WrapText />
            </button>
          )}
          {!render && !doc && (
            <select
              disabled={changed}
              aria-label="字符编码"
              value={encoding}
              onChange={(e) => {
                setPage(0)
                charset(e.target.value)
              }}
            >
              <option value="auto">自动 · {binary ? '十六进制' : detected.toUpperCase()}</option>
              {['utf-8', 'gb18030', 'utf-16le', 'utf-16be', 'windows-1252', 'hex'].map((v) => (
                <option key={v} value={v}>
                  {v.toUpperCase()}
                </option>
              ))}
            </select>
          )}
          {!render && !preview && (
            <>
              <input
                aria-label="查找"
                placeholder={large ? '在本段查找' : '查找'}
                value={search}
                onChange={(e) => query(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === 'Enter') find()
                }}
              />
              <button title="下一个匹配项" onClick={find}>
                <Search />
              </button>
            </>
          )}
          {f.ext === 'json' && !readonly && (
            <button
              onClick={() => {
                try {
                  edit(JSON.stringify(JSON.parse(text), null, 2))
                  report('')
                } catch {
                  report('JSON 格式有误')
                }
              }}
            >
              <CaseSensitive />
              格式化
            </button>
          )}
          {(large || binary) && (
            <>
              <button disabled={!page} onClick={() => setPage(page - 1)}>
                <ArrowLeft />
              </button>
              <input
                className="number"
                type="number"
                aria-label="分段"
                min="1"
                max={pages}
                value={page + 1}
                onChange={(e) => setPage(Math.max(0, Math.min(pages - 1, +e.target.value - 1)))}
              />
              <span>/ {pages}</span>
              <button disabled={page + 1 >= pages} onClick={() => setPage(page + 1)}>
                <ArrowRight />
              </button>
              <span>{formatSize(f.size)}</span>
            </>
          )}
          {!readonly && (
            <button className="end" disabled={busy || (!!error && !text)} onClick={save}>
              <Save />
              {doc ? '导出 TXT' : '另存为'}
            </button>
          )}
        </div>
      )}
      {error && <div className="reader-error">{error}</div>}
      {busy ? (
        <div className="loading" />
      ) : render ? (
        <Markdown text={text} />
      ) : (
        <textarea
          className={'source ' + (binary ? 'binary' : '')}
          aria-label="文件内容"
          spellCheck={false}
          wrap={wrap && !binary ? 'soft' : 'off'}
          ref={area}
          value={text}
          readOnly={readonly}
          onChange={(e) => {
            edit(e.target.value)
            report('')
          }}
        />
      )}
    </div>
  )
}
