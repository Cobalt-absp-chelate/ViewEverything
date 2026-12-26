import { useEffect, useRef, useState } from 'react'
import { ChevronLeft, ChevronRight, Save } from 'lucide-react'
import DOMPurify from 'dompurify'
import { preview, saveAs, type Item } from './bridge'
import { descendants, packagePath, packageXml, readPackage } from './office/ooxml'

async function openBook(url: string, signal: AbortSignal) {
  const res = await fetch(url, { signal })
  if (!res.ok) throw Error('无法读取电子书')
  const zip = await readPackage(await res.arrayBuffer())
  async function xml(path: string) {
    const entry = zip.file(path)
    if (!entry) throw Error('电子书缺少目录')
    return packageXml(await entry.async('string'))
  }
  const container = await xml('META-INF/container.xml')
  const opf = descendants(container, 'rootfile')[0]?.getAttribute('full-path') || ''
  const content = await xml(opf)
  const manifest = new Map(
    descendants(content, 'item').map((node) => [
      node.getAttribute('id'),
      packagePath(opf, decodeURIComponent(node.getAttribute('href') || '')),
    ]),
  )
  const chapters = descendants(content, 'itemref')
    .map((node) => manifest.get(node.getAttribute('idref')))
    .filter((path): path is string => !!path && !!zip.file(path))
  if (!chapters.length) throw Error('找不到可阅读的章节')
  return { zip, chapters }
}
export default function Book({ file }: { file: Item }) {
  const [book, setBook] = useState<Awaited<ReturnType<typeof openBook>>>()
  const [chapter, go] = useState(0),
    [html, render] = useState(''),
    [error, report] = useState('')
  const [size, resize] = useState(18)
  const page = useRef<HTMLElement>(null)
  useEffect(() => {
    const task = new AbortController()
    openBook(file.url, task.signal)
      .then(setBook)
      .catch((e) => {
        if (!task.signal.aborted) report(e.message)
      })
    return () => task.abort()
  }, [file.url])
  useEffect(() => {
    if (!book) return
    let cancelled = false
    const path = book.chapters[chapter]
    report('')
    render('')
    async function read() {
      const source = await book!.zip.file(path)!.async('string')
      const body = DOMPurify.sanitize(source, {
        RETURN_DOM: true,
        USE_PROFILES: { html: true },
        FORBID_TAGS: ['style', 'form', 'input', 'video', 'audio', 'button', 'link', 'source'],
        FORBID_ATTR: ['style', 'srcset', 'href', 'id', 'name'],
      })
      if (!body) throw Error('章节内容为空')
      for (const img of body.querySelectorAll('img')) {
        if (cancelled) return
        const src = packagePath(path, decodeURIComponent(img.getAttribute('src') || ''))
        const data = book!.zip.file(src)
        const type = src.match(/\.(png|jpe?g|gif|webp)$/i)?.[1]?.toLowerCase()
        img.removeAttribute('src')
        if (data && type)
          img.src =
            'data:image/' + (type === 'jpg' ? 'jpeg' : type) + ';base64,' + (await data.async('base64'))
      }
      if (!cancelled) render(body.innerHTML)
    }
    read().catch(() => {
      if (!cancelled) report('无法显示本章')
    })
    return () => {
      cancelled = true
    }
  }, [book, chapter])
  return (
    <div className="view">
      {book && (
        <div className="tools">
          <button title="上一章" disabled={!chapter} onClick={() => go(chapter - 1)}>
            <ChevronLeft />
          </button>
          <select aria-label="章节" value={chapter} onChange={(e) => go(+e.target.value)}>
            {book.chapters.map((path, i) => (
              <option key={i} value={i}>
                {i + 1} / {book.chapters.length} · {path.split('/').pop()}
              </option>
            ))}
          </select>
          <button
            title="下一章"
            disabled={chapter === book.chapters.length - 1}
            onClick={() => go(chapter + 1)}
          >
            <ChevronRight />
          </button>
          <button disabled={size <= 14} onClick={() => resize(size - 2)}>
            A−
          </button>
          <button disabled={size >= 36} onClick={() => resize(size + 2)}>
            A+
          </button>
          {!preview && (
            <button
              className="end"
              onClick={() =>
                saveAs(
                  file.name.replace(/\.epub$/i, '') + '-' + (chapter + 1) + '.txt',
                  page.current?.innerText || '',
                )
              }
            >
              <Save />
              导出本章
            </button>
          )}
        </div>
      )}
      {error ? (
        <div className="notice">{error}</div>
      ) : !book ? (
        <div className="loading" />
      ) : (
        <div key={chapter} className="scroll">
          <article
            ref={page}
            className="markdown"
            style={{ fontSize: size }}
            dangerouslySetInnerHTML={{ __html: html }}
          />
        </div>
      )}
    </div>
  )
}
