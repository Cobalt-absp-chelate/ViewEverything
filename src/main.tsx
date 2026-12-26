import { useState, useEffect, useRef, lazy, Suspense, Component, type ReactNode } from 'react'
import { createRoot } from 'react-dom/client'
import {
  Settings2,
  FolderOpen,
  X,
  Minus,
  Square,
  Plus,
  ChevronLeft,
  ChevronRight,
  ArrowUpRight,
  File,
  Check,
  ArrowLeft,
  Image,
  Music2,
  FileText,
  Table2,
  Archive,
} from 'lucide-react'
import { ThemeEffects, Surface, Button, Toggle } from './Themes'
import { formatSize, host, preview, send, type Item, type Settings } from './bridge'
import './style.css'

const Reader = lazy(() => import('./Reader'))
const themes = { minimal: '雾岚', liquid: '液态玻璃', windows: 'Windows' }
const initial: Settings = { theme: 'minimal', enabled: true, transparency: 62, shortcut: 'Space' }
const fileIcon = (ext: string) =>
  /^(png|jpg|jpeg|gif|webp|svg|avif|bmp|tiff?)$/.test(ext)
    ? Image
    : /^(mp3|flac|wav|ogg|mp4|webm)$/.test(ext)
      ? Music2
      : /^(xlsx?|csv|tsv)$/.test(ext)
        ? Table2
        : ext === 'zip'
          ? Archive
          : /^(docx?|md|txt|pdf)$/.test(ext)
            ? FileText
            : File

class Boundary extends Component<{ children: ReactNode }, { error: boolean }> {
  state = { error: false }
  static getDerivedStateFromError() {
    return { error: true }
  }
  render() {
    return this.state.error ? <div className="notice">文件无法显示</div> : this.props.children
  }
}

function App() {
  const [items, setItems] = useState<Item[]>([])
  const [active, select] = useState('')
  const [settings, configure] = useState(initial)
  const [startup, setStartup] = useState(false)
  const [prefs, showPrefs] = useState(false)
  const [drag, setDrag] = useState(false)
  const [error, report] = useState('')
  const [dirty, setDirty] = useState(new Set<string>())
  const [confirm, ask] = useState<Item | 'all' | null>(null)
  const [record, listen] = useState(false)
  const picker = useRef<HTMLInputElement>(null)
  const file = items.find((f) => f.id === active)
  function open(incoming: Item[]) {
    if (!incoming.length) return
    setItems((old) =>
      preview ? incoming.slice(-1) : [...new Map([...old, ...incoming].map((f) => [f.id, f])).values()],
    )
    select(incoming.at(-1)!.id)
    showPrefs(false)
  }
  function pick() {
    if (host) send('pick')
    else picker.current?.click()
  }
  function drop(files: FileList) {
    if (preview) return
    if (host) host.postMessageWithAdditionalObjects({ kind: 'drop' }, Array.from(files))
    else
      open(
        Array.from(files, (f) => ({
          id: crypto.randomUUID(),
          name: f.name,
          path: f.name,
          size: f.size,
          ext: f.name.split('.').pop()!.toLowerCase(),
          url: URL.createObjectURL(f),
        })),
      )
  }
  function update(p: Partial<Settings>) {
    const next = { ...settings, ...p }
    configure(next)
    send('settings', { settings: next })
  }
  function close(f: Item, force = false) {
    if (!force && dirty.has(f.url)) {
      ask(f)
      return
    }
    const i = items.indexOf(f),
      next = items.filter((t) => t !== f)
    if (active === f.id) select((next[i] || next[i - 1])?.id || '')
    setItems(next)
    send('release', { id: f.id })
    setDirty((old) => {
      const n = new Set(old)
      n.delete(f.url)
      return n
    })
    if (!host) URL.revokeObjectURL(f.url)
  }
  useEffect(() => {
    const receive = ({ data: m }: MessageEvent) => {
      if (m.kind === 'open') open(m.items)
      if (m.kind === 'settings') {
        configure(m.settings)
        setStartup(m.startup)
      }
      if (m.kind === 'error') report(m.message)
      if (m.kind === 'confirmClose') ask('all')
    }
    const edit = (e: Event) => {
      const { url, value } = (e as CustomEvent).detail
      setDirty((old) => {
        const n = new Set(old)
        if (value) n.add(url)
        else n.delete(url)
        return n
      })
    }
    host?.addEventListener('message', receive)
    window.addEventListener('edited', edit)
    send('ready')
    return () => {
      host?.removeEventListener('message', receive)
      window.removeEventListener('edited', edit)
    }
  }, [])
  useEffect(() => send('dirty', { value: dirty.size > 0 }), [dirty])
  useEffect(() => {
    document.querySelector('.tab.selected')?.scrollIntoView({ block: 'nearest', inline: 'nearest' })
  }, [active, settings.theme])
  useEffect(() => {
    if (error) {
      const t = setTimeout(() => report(''), 4400)
      return () => clearTimeout(t)
    }
  }, [error])
  useEffect(() => {
    function key(e: KeyboardEvent) {
      const k = e.key.toLowerCase()
      if (record) {
        e.preventDefault()
        if (k === 'escape') {
          listen(false)
          return
        }
        const value = e.code.replace(/^Key|^Digit/, '')
        if (!/^(Space|[A-Z0-9]|F([1-9]|1[0-9]|2[0-4])|Insert|Home|End|Pause|Tab|Enter)$/.test(value)) return
        update({
          shortcut: [e.ctrlKey && 'Ctrl', e.altKey && 'Alt', e.shiftKey && 'Shift', e.metaKey && 'Win', value]
            .filter(Boolean)
            .join('+'),
        })
        listen(false)
        return
      }
      if (k === 'escape') {
        if (confirm) {
          ask(null)
          send('cancelClose')
        } else if (prefs) showPrefs(false)
        else if (preview) send('close')
        return
      }
      if (preview) {
        if (k === 'arrowleft' || k === 'arrowright') {
          e.preventDefault()
          send('step', { delta: k === 'arrowleft' ? -1 : 1 })
        }
        return
      }
      if (!e.ctrlKey || confirm) return
      if (k === 'o') {
        e.preventDefault()
        pick()
      }
      if (k === 'w' && file) {
        e.preventDefault()
        close(file)
      }
      if (k === ',') {
        e.preventDefault()
        showPrefs(!prefs)
      }
      if (k === 'tab' && items.length) {
        e.preventDefault()
        select(items[(items.indexOf(file!) + (e.shiftKey ? -1 : 1) + items.length) % items.length].id)
      }
    }
    window.addEventListener('keydown', key, true)
    return () => window.removeEventListener('keydown', key, true)
  })
  const tabs = !preview && items.length > 0 && (
    <Surface as="nav" variant="bar" className="tabs">
      <div className="tablist">
        {items.map((f) => {
          const Icon = fileIcon(f.ext)
          return (
            <div
              key={f.id}
              className={'tab ' + (f === file ? 'selected' : '')}
              title={f.path}
              onMouseDown={(e) => {
                if (e.button === 1) close(f)
              }}
            >
              <button onClick={() => select(f.id)}>
                <Icon size={17} />
                <span>{f.name}</span>
                {dirty.has(f.url) && <b>•</b>}
              </button>
              <button aria-label="关闭标签" onClick={() => close(f)}>
                <X size={15} />
              </button>
            </div>
          )
        })}
      </div>
      <Button title="打开文件 (Ctrl+O)" icon={<Plus />} onClick={pick} />
    </Surface>
  )
  return (
    <ThemeEffects theme={settings.theme} transparency={settings.transparency}>
      <div
        className={'app ' + (preview ? 'preview ' : '') + (file ? 'loaded' : 'home')}
        onDragOver={(e) => {
          e.preventDefault()
          if (!preview && e.dataTransfer.types.includes('Files')) setDrag(true)
        }}
        onDragLeave={(e) => {
          if (!e.relatedTarget) setDrag(false)
        }}
        onDrop={(e) => {
          e.preventDefault()
          setDrag(false)
          drop(e.dataTransfer.files)
        }}
      >
        <input
          hidden
          multiple
          ref={picker}
          type="file"
          onChange={(e) => {
            drop(e.target.files!)
            e.target.value = ''
          }}
        />
        <Surface as="header" variant="bar" className="titlebar">
          <div
            className="grip"
            onMouseDown={(e) => {
              if (e.button === 0 && e.detail === 1) send('drag')
            }}
            onDoubleClick={() => send('max')}
          >
            <img src="/mark.svg" alt="" />
            <strong>{preview ? file?.name : 'ViewEverything'}</strong>
          </div>
          {preview ? (
            <>
              <Button title="上一个" icon={<ChevronLeft />} onClick={() => send('step', { delta: -1 })} />
              <Button title="下一个" icon={<ChevronRight />} onClick={() => send('step', { delta: 1 })} />
              <Button icon={<ArrowUpRight />} onClick={() => send('promote')}>
                打开
              </Button>
            </>
          ) : (
            <>
              <Button title="设置 (Ctrl+,)" icon={<Settings2 />} onClick={() => showPrefs(true)} />
              <i />
              <Button title="最小化" icon={<Minus />} onClick={() => send('min')} />
            </>
          )}
          <Button title="最大化或还原" icon={<Square size={14} />} onClick={() => send('max')} />
          <Button className="close" title="关闭" icon={<X />} onClick={() => send('close')} />
        </Surface>
        <div className="workspace">
          {tabs}
          <main className="stage">
            {!file && !preview && (
              <div className="welcome">
                <img src="/folio.svg" draggable="false" alt="" />
                <h1>{drag ? '松开以打开' : '拖放文件到这里'}</h1>
                <Button appearance="primary" icon={<FolderOpen />} onClick={pick}>
                  打开文件 <kbd>Ctrl O</kbd>
                </Button>
              </div>
            )}
            {items
              .filter((f) => f === file || dirty.has(f.url))
              .map((f) => (
                <div className="reader" key={f.id} hidden={f !== file}>
                  <Boundary>
                    <Suspense fallback={<div className="loading" />}>
                      <Reader file={f} active={f === file} />
                    </Suspense>
                  </Boundary>
                </div>
              ))}
          </main>
        </div>
        {file && !preview && (
          <footer>
            <span>{file.path}</span>
            <span>{formatSize(file.size)}</span>
          </footer>
        )}
        {prefs && (
          <div
            className="veil"
            onMouseDown={(e) => {
              if (e.target === e.currentTarget) {
                showPrefs(false)
                listen(false)
              }
            }}
          >
            <Surface as="section" variant="menu" className="prefs">
              <div className="row">
                <h2>设置</h2>
                <Button
                  title="关闭设置"
                  icon={<X />}
                  onClick={() => {
                    showPrefs(false)
                    listen(false)
                  }}
                />
              </div>
              <h3>外观与个性化</h3>
              <div className="choices">
                {(Object.keys(themes) as Settings['theme'][]).map((t) => (
                  <button
                    key={t}
                    aria-pressed={settings.theme === t}
                    className={'choice ' + t}
                    onClick={() => update({ theme: t })}
                  >
                    <div>
                      <i />
                      <i />
                    </div>
                    <span>
                      {themes[t]}
                      {settings.theme === t && <Check size={17} />}
                    </span>
                  </button>
                ))}
              </div>
              {settings.theme === 'liquid' && (
                <label className="row">
                  玻璃透明度
                  <input
                    type="range"
                    value={settings.transparency}
                    onChange={(e) => update({ transparency: +e.target.value })}
                  />
                  {settings.transparency}%
                </label>
              )}
              <h3>快速预览</h3>
              <Toggle
                className="row"
                label="启用快捷预览并常驻托盘"
                checked={settings.enabled}
                onChange={(e) => update({ enabled: e.target.checked })}
              />
              <div className="row">
                预览快捷键
                <Button disabled={!settings.enabled} appearance="secondary" onClick={() => listen(!record)}>
                  {record ? '按下快捷键…' : settings.shortcut.replace('Space', '空格')}
                </Button>
              </div>
              <Toggle
                className="row"
                label="登录时启动预览服务"
                checked={startup}
                onChange={(e) => {
                  setStartup(e.target.checked)
                  send('startup', { value: e.target.checked })
                }}
              />
              <div className="row">
                默认打开方式
                <Button appearance="secondary" icon={<ArrowUpRight />} onClick={() => send('associate')}>
                  在 Windows 中设置
                </Button>
              </div>
            </Surface>
          </div>
        )}
        {confirm && (
          <div className="veil">
            <Surface as="section" variant="menu" className="prefs confirm">
              <h2>放弃未保存的更改？</h2>
              <p>{confirm === 'all' ? dirty.size + ' 个文件' : confirm.name}</p>
              <div className="row">
                <Button
                  onClick={() => {
                    ask(null)
                    send('cancelClose')
                  }}
                  icon={<ArrowLeft />}
                >
                  取消
                </Button>
                <Button
                  appearance="primary"
                  onClick={() => {
                    if (confirm === 'all') send('approved')
                    else close(confirm, true)
                    ask(null)
                  }}
                >
                  放弃更改
                </Button>
              </div>
            </Surface>
          </div>
        )}
        {drag && (
          <div className="dropzone">
            <FolderOpen size={60} />
          </div>
        )}
        {error && <div className="toast">{error}</div>}
        {!preview &&
          Array.from({ length: 8 }, (_, i) => (
            <div
              key={i}
              className={'edge e' + (10 + i)}
              onMouseDown={() => send('resize', { edge: 10 + i })}
            />
          ))}
      </div>
    </ThemeEffects>
  )
}
createRoot(document.getElementById('root')!).render(<App />)
