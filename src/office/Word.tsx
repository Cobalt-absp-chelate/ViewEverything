import { useEffect, useState } from 'react'
import * as mammoth from 'mammoth'
import { markDirty } from '../bridge'
import { descendants, packageXml, readPackage } from './ooxml'
import {
  OfficeNotice,
  officeBytes,
  officeError,
  outputName,
  useOfficeAction,
  type OfficeProps,
} from './shared'

const htmlTags = new Set([
  'p',
  'div',
  'span',
  'h1',
  'h2',
  'h3',
  'h4',
  'h5',
  'h6',
  'strong',
  'em',
  'i',
  'b',
  'u',
  's',
  'del',
  'sup',
  'sub',
  'br',
  'hr',
  'ol',
  'ul',
  'li',
  'table',
  'thead',
  'tbody',
  'tr',
  'td',
  'th',
  'img',
])

function safeHtml(html: string) {
  const template = document.createElement('template')
  template.innerHTML = html
  for (const element of template.content.querySelectorAll('*')) {
    if (
      !htmlTags.has(element.tagName.toLowerCase()) ||
      element.namespaceURI !== 'http://www.w3.org/1999/xhtml'
    ) {
      element.replaceWith(...element.childNodes)
      continue
    }
    for (const attribute of Array.from(element.attributes)) {
      if (attribute.name === 'alt' && element.localName === 'img') continue
      if (
        attribute.name === 'src' &&
        element.localName === 'img' &&
        /^data:image\/(?:png|jpe?g|gif|webp|bmp);base64,[a-z\d+/=]+$/i.test(attribute.value)
      )
        continue
      if (['colspan', 'rowspan', 'start'].includes(attribute.name) && /^\d{1,4}$/.test(attribute.value))
        continue
      element.removeAttribute(attribute.name)
    }
  }
  return template.innerHTML
}

async function wordPreview(arrayBuffer: ArrayBuffer) {
  const result = await mammoth.convertToHtml({ arrayBuffer }, { externalFileAccess: false })
  return safeHtml(result.value)
}

function textGroups(paragraph: Element) {
  const groups: Element[][] = []
  let group: Element[] | undefined
  let hyperlink: Element | undefined
  const tree = paragraph.ownerDocument.createTreeWalker(paragraph, NodeFilter.SHOW_ELEMENT, {
    acceptNode(node) {
      const tag = (node as Element).localName
      if (['p', 'drawing', 'object', 'pict', 'del'].includes(tag)) {
        group = undefined
        return NodeFilter.FILTER_REJECT
      }
      return NodeFilter.FILTER_ACCEPT
    },
  })
  while (tree.nextNode()) {
    const node = tree.currentNode as Element
    if (!node.namespaceURI?.includes('wordprocessingml')) {
      group = undefined
      continue
    }
    if (node.localName === 't' && node.textContent) {
      let link: Element | undefined
      for (
        let ancestor = node.parentElement;
        ancestor && ancestor !== paragraph;
        ancestor = ancestor.parentElement
      ) {
        if (ancestor.localName === 'hyperlink') {
          link = ancestor
          break
        }
      }
      if (link !== hyperlink) group = undefined
      hyperlink = link
      if (!group) {
        group = []
        groups.push(group)
      }
      group.push(node)
    } else if (
      ['br', 'cr', 'tab', 'drawing', 'object', 'pict', 'fldChar', 'instrText', 'hyperlink'].includes(
        node.localName,
      )
    ) {
      group = undefined
    }
  }
  return groups
}

function replaceGroup(nodes: Element[], find: string, replace: string) {
  const runs = nodes.map((node) => node.textContent ?? '')
  const text = runs.join('')
  const matches: number[] = []
  let found = text.indexOf(find)
  while (found !== -1) {
    matches.push(found)
    found = text.indexOf(find, found + find.length)
  }
  if (!matches.length) return 0

  const offsets: number[] = []
  let offset = 0
  for (const run of runs) {
    offsets.push(offset)
    offset += run.length
  }
  let last = runs.length - 1
  // Work backwards so a replacement leaves the offsets of earlier matches intact.
  for (const start of matches.reverse()) {
    const end = start + find.length
    while (offsets[last] >= end) last--
    let first = last
    while (offsets[first] > start) first--
    if (first === last) {
      runs[first] =
        runs[first].slice(0, start - offsets[first]) + replace + runs[first].slice(end - offsets[first])
    } else {
      runs[first] = runs[first].slice(0, start - offsets[first]) + replace
      for (let index = first + 1; index < last; index++) runs[index] = ''
      runs[last] = runs[last].slice(end - offsets[last])
    }
  }
  runs.forEach((run, index) => {
    if (run === nodes[index].textContent) return
    nodes[index].textContent = run
    if (/^\s|\s$/.test(run))
      nodes[index].setAttributeNS('http://www.w3.org/XML/1998/namespace', 'xml:space', 'preserve')
  })
  return matches.length
}

async function changeWord(bytes: ArrayBuffer, find: string, replace: string) {
  const zip = await readPackage(bytes)
  let total = 0
  for (const path of Object.keys(zip.files)) {
    if (!/^word\/(?:document|header\d*|footer\d*|footnotes|endnotes)\.xml$/i.test(path)) continue
    const file = zip.file(path)
    if (!file) continue
    const xml = packageXml(await file.async('string'))
    let count = 0
    for (const paragraph of descendants(xml, 'p')) {
      if (!paragraph.namespaceURI?.includes('wordprocessingml')) continue
      for (const group of textGroups(paragraph)) count += replaceGroup(group, find, replace)
    }
    if (count > 0) zip.file(path, new XMLSerializer().serializeToString(xml))
    total += count
  }
  return {
    total,
    next: total ? await zip.generateAsync({ type: 'arraybuffer', compression: 'DEFLATE' }) : bytes,
  }
}

export default function Word({ url, name, preview }: OfficeProps) {
  const [source, setSource] = useState<ArrayBuffer>()
  const [original, setOriginal] = useState<ArrayBuffer>()
  const [saved, setSaved] = useState<ArrayBuffer>()
  const [html, setHtml] = useState('')
  const [error, setError] = useState('')
  const [editing, setEditing] = useState(false)
  const [find, setFind] = useState('')
  const [replace, setReplace] = useState('')
  const action = useOfficeAction()

  useEffect(() => {
    const controller = new AbortController()
    void officeBytes(url, controller.signal)
      .then(async (bytes) => {
        const html = await wordPreview(bytes)
        if (controller.signal.aborted) return
        setHtml(html)
        setOriginal(bytes)
        setSource(bytes)
        setSaved(bytes)
      })
      .catch((error) => {
        if (!controller.signal.aborted) setError(officeError(error))
      })
    return () => controller.abort()
  }, [url])
  useEffect(() => {
    if (!preview && source && saved) markDirty(url, source !== saved)
  }, [url, preview, source, saved])

  async function applyReplacement() {
    if (!source || !find || find === replace) return
    await action.run(async () => {
      const { total, next } = await changeWord(source, find, replace)
      if (!total) return '没有找到匹配的文字'
      setHtml(await wordPreview(next))
      setSource(next)
      return `已替换 ${total} 处`
    })
  }

  return (
    <>
      {!preview && source && (
        <div className="tools office-tools" aria-label="Word 工具">
          <button disabled={action.busy} aria-expanded={editing} onClick={() => setEditing(!editing)}>
            查找替换
          </button>
          <button
            disabled={action.busy || original === source}
            onClick={() => {
              if (!original) return
              void action.run(async () => {
                setHtml(await wordPreview(original))
                setSource(original)
                return '已恢复原文'
              })
            }}
          >
            恢复原文
          </button>
          <button
            disabled={action.busy}
            onClick={() =>
              void action.exportFile(
                outputName(name, ' - 副本.docx'),
                async () => new Uint8Array(source),
                () => setSaved(source),
              )
            }
          >
            导出 DOCX
          </button>
          <button
            disabled={action.busy}
            onClick={() =>
              void action.exportFile(
                outputName(name, '.txt'),
                async () => (await mammoth.extractRawText({ arrayBuffer: source })).value,
              )
            }
          >
            导出文本
          </button>
        </div>
      )}
      {editing && (
        <form
          className="office-editor"
          onSubmit={(event) => {
            event.preventDefault()
            void applyReplacement()
          }}
        >
          <input
            value={find}
            onChange={(event) => setFind(event.target.value)}
            placeholder="查找文字"
            aria-label="查找文字"
          />
          <input
            value={replace}
            onChange={(event) => setReplace(event.target.value)}
            placeholder="替换为"
            aria-label="替换为"
          />
          <button disabled={!find || find === replace || action.busy}>全部替换</button>
        </form>
      )}
      {(action.status || action.busy) && (
        <div className="office-status" role="status">
          {action.busy ? '正在处理…' : action.status}
        </div>
      )}
      <div className="office-scroll office-paper-bg">
        {error ? (
          <OfficeNotice error>无法打开 Word 文档。{error}</OfficeNotice>
        ) : !source ? (
          <OfficeNotice>正在打开 Word 文档…</OfficeNotice>
        ) : (
          <article className="office-word-paper" dangerouslySetInnerHTML={{ __html: html }} />
        )}
      </div>
    </>
  )
}
