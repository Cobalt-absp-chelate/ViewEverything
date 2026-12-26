import { useEffect, useRef, useState } from 'react'
import {
  getDocument,
  GlobalWorkerOptions,
  PermissionFlag,
  type PDFDocumentProxy,
  type RenderTask,
} from 'pdfjs-dist'
import pdfWorker from 'pdfjs-dist/build/pdf.worker.min.mjs?url'
import { markDirty } from '../bridge'
import { OfficeNotice, Pager, officeError, outputName, useOfficeAction, type OfficeProps } from './shared'

GlobalWorkerOptions.workerSrc = pdfWorker

const pdfAssets = new Map(
  Object.entries(
    import.meta.glob<string>(
      '../../node_modules/pdfjs-dist/{cmaps,standard_fonts,wasm}/*.{bcmap,pfb,ttf,wasm}',
      { eager: true, import: 'default', query: '?url&no-inline' },
    ),
  ).map(([path, url]) => [path.split('/').at(-1), url]),
)

class PdfAssetFactory {
  async fetch({ filename }: { filename: string }) {
    const url = pdfAssets.get(filename)
    if (!url) throw new Error(`未找到 PDF 资源 ${filename}`)
    const response = await fetch(url)
    if (!response.ok) throw new Error(`无法读取 PDF 资源 ${filename}`)
    return new Uint8Array(await response.arrayBuffer())
  }
}

type PageEdit = { source: number; rotation: number }

export default function Pdf({ url, name, preview }: OfficeProps) {
  const [doc, setDoc] = useState<PDFDocumentProxy>()
  const [pages, setPages] = useState<PageEdit[]>([])
  const [savedPages, setSavedPages] = useState<PageEdit[]>()
  const [history, setHistory] = useState<PageEdit[][]>([])
  const [index, setIndex] = useState(0)
  const [zoom, setZoom] = useState(1)
  const [width, setWidth] = useState(800)
  const [loadError, setLoadError] = useState('')
  const [pageError, setPageError] = useState('')
  const [rendering, setRendering] = useState(false)
  const [editable, setEditable] = useState(false)
  const [copyable, setCopyable] = useState(false)
  const [passwordRequest, setPasswordRequest] = useState<{
    submit: (value: string) => void
    reason: number
  }>()
  const stage = useRef<HTMLDivElement>(null)
  const canvasHost = useRef<HTMLDivElement>(null)
  const action = useOfficeAction()
  const current = pages[index]

  useEffect(() => {
    let current = true
    const task = getDocument({
      url,
      BinaryDataFactory: PdfAssetFactory,
      useWorkerFetch: false,
      cMapUrl: './cmaps/',
      standardFontDataUrl: './standard_fonts/',
      wasmUrl: './wasm/',
      useSystemFonts: true,
      disableAutoFetch: true,
      disableStream: true,
      rangeChunkSize: 128 * 1024,
      enableXfa: false,
    })
    task.onPassword = (submit: (value: string) => void, reason: number) => {
      if (current) setPasswordRequest({ submit, reason })
    }
    task.promise.then(
      (pdf) => {
        if (!current) return
        const plan = Array.from({ length: pdf.numPages }, (_, source) => ({ source, rotation: 0 }))
        setPasswordRequest(undefined)
        setDoc(pdf)
        setPages(plan)
        setSavedPages(plan)
        void pdf.getPermissions().then(
          (permissions) => {
            if (!current) return
            setEditable(permissions === null)
            setCopyable(permissions === null || permissions.has(PermissionFlag.COPY))
          },
          () => undefined,
        )
      },
      (error) => {
        if (current) setLoadError(officeError(error))
      },
    )
    return () => {
      current = false
      void task.destroy().catch(() => undefined)
    }
  }, [url])
  useEffect(() => {
    if (!preview && savedPages)
      markDirty(
        url,
        !savedPages.every(
          (page, i) => page.source === pages[i]?.source && page.rotation === pages[i]?.rotation,
        ) || savedPages.length !== pages.length,
      )
  }, [url, preview, pages, savedPages])

  useEffect(() => {
    const target = stage.current
    if (!target) return
    const resize = new ResizeObserver(([entry]) => {
      if (entry.contentRect.width > 0) setWidth(Math.max(120, entry.contentRect.width))
    })
    resize.observe(target)
    return () => resize.disconnect()
  }, [])

  useEffect(() => {
    const host = canvasHost.current
    if (!doc || !current || !host) return
    let active = true
    let render: RenderTask | undefined
    let canvas: HTMLCanvasElement | undefined
    setPageError('')
    setRendering(true)

    void (async () => {
      const page = await doc.getPage(current.source + 1)
      if (!active) return
      const rotation = (page.rotate + current.rotation) % 360
      const base = page.getViewport({ scale: 1, rotation })
      const viewport = page.getViewport({ scale: Math.min(width / base.width, 1.45) * zoom, rotation })
      const pixels = Math.min(devicePixelRatio || 1, 2, 4096 / Math.max(viewport.width, viewport.height))
      canvas = document.createElement('canvas')
      canvas.width = Math.max(1, Math.floor(viewport.width * pixels))
      canvas.height = Math.max(1, Math.floor(viewport.height * pixels))
      canvas.style.width = `${viewport.width}px`
      canvas.style.height = `${viewport.height}px`
      canvas.setAttribute('aria-label', `PDF 第 ${index + 1} 页`)
      const canvasContext = canvas.getContext('2d', { alpha: false })
      if (!canvasContext) throw new Error('无法创建 PDF 画布')
      render = page.render({ canvas, canvasContext, viewport, transform: [pixels, 0, 0, pixels, 0, 0] })
      await render.promise
      if (active) host.replaceChildren(canvas)
    })()
      .catch((error) => {
        if (active) setPageError(officeError(error))
      })
      .finally(() => {
        if (active) setRendering(false)
        else if (canvas) canvas.width = canvas.height = 0
      })

    return () => {
      active = false
      render?.cancel()
    }
  }, [doc, current, index, width, zoom])

  function edit(next: PageEdit[]) {
    setHistory((previous) => [...previous.slice(-39), pages])
    setPages(next)
    setIndex(Math.min(index, next.length - 1))
  }

  function move(direction: -1 | 1) {
    const next = [...pages]
    const target = index + direction
    const page = next[target]
    next[target] = next[index]
    next[index] = page
    edit(next)
    setIndex(target)
  }

  async function savePdf(plan: PageEdit[]) {
    if (!doc) throw new Error('PDF 尚未载入')
    const bytes = await doc.getData()
    if (plan.length === doc.numPages && plan.every((page, index) => page.source === index && !page.rotation))
      return bytes
    const { PDFDocument, PDFName, degrees } = await import('pdf-lib')
    const original = await PDFDocument.load(bytes)
    if (plan.length < doc.numPages) {
      const copy = await PDFDocument.create()
      const copied = await copy.copyPages(
        original,
        plan.map(({ source }) => source),
      )
      for (const [index, page] of copied.entries()) {
        const rotation = plan[index].rotation
        if (rotation) page.setRotation(degrees((page.getRotation().angle + rotation) % 360))
        copy.addPage(page)
      }
      const title = original.getTitle()
      if (title) copy.setTitle(title)
      const author = original.getAuthor()
      if (author) copy.setAuthor(author)
      return await copy.save({ updateFieldAppearances: false })
    }
    // Reorder within a complete copy so document-level metadata and forms survive.
    const positions = new Map(plan.map(({ source }, position) => [source, position]))
    const ordered = original.getPages()
    const retained = new Set(ordered.filter((_, index) => positions.get(index) === index))
    const inherited = ['Resources', 'MediaBox', 'CropBox', 'Rotate'].map((name) => PDFName.of(name))
    for (let page = ordered.length - 1; page >= 0; page--) {
      if (retained.has(ordered[page])) continue
      const node = ordered[page].node
      for (const key of inherited) {
        const value = node.getInheritableAttribute(key)
        if (value) node.set(key, value)
      }
      original.removePage(page)
    }
    for (const [position, change] of plan.entries()) {
      const page = ordered[change.source]
      if (!retained.has(page)) original.insertPage(position, page)
      if (change.rotation) page.setRotation(degrees((page.getRotation().angle + change.rotation) % 360))
    }
    return await original.save({ updateFieldAppearances: false })
  }

  async function exportText() {
    if (!doc || !current || !copyable) throw new Error('此 PDF 无法提取文字')
    const page = await doc.getPage(current.source + 1)
    const result = await page.getTextContent()
    return result.items.map((item) => ('str' in item ? item.str + (item.hasEOL ? '\n' : '') : '')).join('')
  }

  return (
    <>
      {doc && current && (
        <div className="tools office-tools" aria-label="PDF 工具">
          <Pager index={index} count={pages.length} setIndex={setIndex} label="页" locked={action.busy} />
          <div className="office-tool-group">
            <button
              disabled={zoom <= 0.5}
              onClick={() => setZoom((value) => Math.max(0.5, value - 0.25))}
              aria-label="缩小"
            >
              −
            </button>
            <button onClick={() => setZoom(1)} title="恢复适合宽度">
              {Math.round(zoom * 100)}%
            </button>
            <button
              disabled={zoom >= 3}
              onClick={() => setZoom((value) => Math.min(3, value + 0.25))}
              aria-label="放大"
            >
              +
            </button>
          </div>
          {!preview && (
            <>
              {editable && (
                <div className="office-tool-group">
                  <button
                    disabled={action.busy}
                    onClick={() =>
                      edit(
                        pages.map((page, position) =>
                          position === index ? { ...page, rotation: (page.rotation + 90) % 360 } : page,
                        ),
                      )
                    }
                  >
                    旋转
                  </button>
                  <button disabled={!index || action.busy} onClick={() => move(-1)}>
                    前移
                  </button>
                  <button disabled={index >= pages.length - 1 || action.busy} onClick={() => move(1)}>
                    后移
                  </button>
                  <button
                    disabled={pages.length < 2 || action.busy}
                    onClick={() => edit(pages.filter((_, position) => position !== index))}
                  >
                    移除
                  </button>
                  <button
                    disabled={!history.length || action.busy}
                    onClick={() => {
                      const previous = history[history.length - 1]
                      setPages(previous)
                      setHistory(history.slice(0, -1))
                      setIndex(Math.min(index, previous.length - 1))
                    }}
                  >
                    撤销
                  </button>
                </div>
              )}
              <div className="office-tool-group">
                <button
                  disabled={action.busy}
                  onClick={() =>
                    void action.exportFile(
                      outputName(name, ' - 副本.pdf'),
                      () => savePdf(pages),
                      () => setSavedPages(pages),
                    )
                  }
                >
                  导出 PDF
                </button>
                {editable && (
                  <button
                    disabled={action.busy}
                    onClick={() =>
                      void action.exportFile(outputName(name, ` - 第 ${index + 1} 页.pdf`), () =>
                        savePdf([current]),
                      )
                    }
                  >
                    导出本页
                  </button>
                )}
                {copyable && (
                  <button
                    disabled={action.busy}
                    onClick={() =>
                      void action.exportFile(outputName(name, ` - 第 ${index + 1} 页.txt`), exportText)
                    }
                  >
                    提取本页文字
                  </button>
                )}
              </div>
            </>
          )}
        </div>
      )}
      {(action.status || action.busy) && (
        <div className="office-status" role="status">
          {action.busy ? '正在处理…' : action.status}
        </div>
      )}
      {passwordRequest && (
        <form
          className="office-editor"
          onSubmit={(event) => {
            event.preventDefault()
            const password = String(new FormData(event.currentTarget).get('password') ?? '')
            setPasswordRequest(undefined)
            passwordRequest.submit(password)
          }}
        >
          <label>{passwordRequest.reason === 2 ? '密码有误，请重试' : '请输入 PDF 密码'}</label>
          <input name="password" type="password" autoFocus required aria-label="PDF 密码" />
          <button>打开</button>
        </form>
      )}
      <div className="office-scroll office-pdf" ref={stage}>
        {loadError && <OfficeNotice error>无法打开 PDF。{loadError}</OfficeNotice>}
        {pageError && <OfficeNotice error>无法渲染页面。{pageError}</OfficeNotice>}
        {((!doc && !loadError && !passwordRequest) || rendering) && (
          <div className="office-page-status" role="status">
            {doc ? '正在渲染页面…' : '正在打开 PDF…'}
          </div>
        )}
        <div className="office-pdf-sheet" hidden={Boolean(pageError || loadError)} ref={canvasHost} />
      </div>
    </>
  )
}
