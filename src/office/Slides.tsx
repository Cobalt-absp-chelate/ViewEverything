import { useEffect, useRef, useState, type CSSProperties } from 'react'
import type JSZip from 'jszip'
import { markDirty } from '../bridge'
import {
  child,
  childrenByName,
  descendants,
  packageRelationships,
  packageXml,
  readPackage,
  relationshipId,
} from './ooxml'
import {
  OfficeNotice,
  Pager,
  officeBytes,
  officeError,
  outputName,
  useOfficeAction,
  type OfficeProps,
} from './shared'

type Deck = { source: ArrayBuffer; zip: JSZip; slides: string[]; width: number; height: number }
type SlideRun = { text: string; key?: number; style: CSSProperties }
type SlideParagraph = { runs: SlideRun[]; style: CSSProperties }
type SlideShape = {
  style: CSSProperties
  text?: SlideParagraph[]
  image?: { url: string; style: CSSProperties }
  label?: string
  children?: SlideShape[]
}
type Slide = { path: string; background: string; shapes: SlideShape[]; text: Map<number, string> }
type SlideEdits = Record<string, Record<number, string>>
type RenderContext = {
  deck: Deck
  width: number
  height: number
  relationships: Map<string, string>
  colors: Map<string, string>
  placeholders: Map<string, Element>
  textIds: Map<Element, number>
  urls: Set<string>
  signal: AbortSignal
}

const percentage = (part: number, total: number) => `${(part * 100) / total}%`

function number(element: Element | undefined, key: string, fallback = 0) {
  const value = element?.getAttribute(key)
  return value && Number.isFinite(Number(value)) ? Number(value) : fallback
}

function color(parent: Element | undefined, theme: Map<string, string>) {
  if (!parent) return undefined
  for (const element of Array.from(parent.children)) {
    const code = element.getAttribute('val')
    const hex = element.localName === 'sysClr' ? element.getAttribute('lastClr') : code
    if (['srgbClr', 'sysClr'].includes(element.localName) && hex && /^[a-f\d]{6}$/i.test(hex))
      return '#' + hex
    if (element.localName === 'schemeClr' && code) return theme.get(code)
  }
  return undefined
}

function fill(element: Element | undefined, theme: Map<string, string>) {
  if (child(element, 'noFill')) return 'transparent'
  return color(child(element, 'solidFill'), theme)
}

function pptTextNodes(xml: Document) {
  return descendants(xml, 't').filter((node) => node.namespaceURI?.includes('drawingml'))
}

async function openDeck(source: ArrayBuffer): Promise<Deck> {
  const zip = await readPackage(source)
  const main = 'ppt/presentation.xml'
  const file = zip.file(main)
  if (!file) throw new Error('未找到演示文稿内容')
  const xml = packageXml(await file.async('string'))
  const rels = await packageRelationships(zip, main)
  const order = descendants(xml, 'sldId').flatMap((entry) => {
    const path = rels.get(relationshipId(entry, 'id') ?? '')
    return path && zip.file(path) ? [path] : []
  })
  if (!order.length) throw new Error('演示文稿中没有可显示的幻灯片')
  const size = descendants(xml, 'sldSz')[0]
  return {
    source,
    zip,
    slides: order,
    width: number(size, 'cx', 9144000),
    height: number(size, 'cy', 6858000),
  }
}

function shapeTree(xml: Document | undefined) {
  return xml && child(child(xml.documentElement, 'cSld'), 'spTree')
}

function placeholder(element: Element) {
  for (const details of Array.from(element.children)) {
    const value = child(child(details, 'nvPr'), 'ph')
    if (value) return value
  }
}

function placeholderKeys(element: Element) {
  const ph = placeholder(element)
  if (!ph) return []
  const type = ph.getAttribute('type') ?? 'body'
  const idx = ph.getAttribute('idx')
  return idx ? [`idx:${idx}`, type] : [type]
}

function shapeProperties(element: Element | undefined) {
  return child(element, 'spPr') ?? child(element, 'grpSpPr')
}

function transform(element: Element | undefined) {
  return child(shapeProperties(element), 'xfrm') ?? child(element, 'xfrm')
}

function paragraphText(paragraph: Element, context: RenderContext, inherited?: Element): SlideParagraph {
  const properties = child(paragraph, 'pPr')
  const original = child(inherited, 'pPr')
  const defaults = child(properties, 'defRPr')
  const ancestorDefaults = child(original, 'defRPr')
  const alignment = properties?.getAttribute('algn') ?? original?.getAttribute('algn')
  const textAlign =
    alignment === 'ctr' ? 'center' : alignment === 'r' ? 'right' : alignment === 'just' ? 'justify' : 'left'
  const left = number(properties, 'marL')
  const bullet = child(properties, 'buChar')?.getAttribute('char')
  const runs: SlideRun[] = bullet ? [{ text: bullet + ' ', style: {} }] : []
  for (const run of Array.from(paragraph.children)) {
    if (run.localName === 'br') {
      runs.push({ text: '\n', style: {} })
      continue
    }
    if (!['r', 'fld'].includes(run.localName)) continue
    const node = child(run, 't')
    if (!node) continue
    const props = child(run, 'rPr')
    const size = number(props, 'sz', number(defaults, 'sz', number(ancestorDefaults, 'sz', 1800)))
    const bold =
      props?.getAttribute('b') ?? defaults?.getAttribute('b') ?? ancestorDefaults?.getAttribute('b')
    const italic =
      props?.getAttribute('i') ?? defaults?.getAttribute('i') ?? ancestorDefaults?.getAttribute('i')
    const underlined = props?.getAttribute('u') ?? defaults?.getAttribute('u')
    runs.push({
      text: node.textContent ?? '',
      key: context.textIds.get(node),
      style: {
        color:
          fill(props, context.colors) ??
          fill(defaults, context.colors) ??
          fill(ancestorDefaults, context.colors),
        fontSize: `${(size * 12700) / context.deck.width}cqw`,
        fontWeight: bold === '1' || bold === 'true' ? 700 : undefined,
        fontStyle: italic === '1' || italic === 'true' ? 'italic' : undefined,
        textDecoration: underlined && underlined !== 'none' ? 'underline' : undefined,
      },
    })
  }
  return { runs, style: { textAlign, paddingLeft: percentage(left, context.width) } }
}

function shapeText(element: Element, context: RenderContext, ancestor?: Element) {
  const body = child(element, 'txBody')
  if (body) {
    const fallback = childrenByName(child(ancestor, 'txBody'), 'p')
    return childrenByName(body, 'p').map((paragraph, index) =>
      paragraphText(paragraph, context, fallback[index] ?? fallback[0]),
    )
  }
  const table = descendants(element, 'tbl')[0]
  if (table) {
    return childrenByName(table, 'tr').map((row) => ({
      runs: childrenByName(row, 'tc').flatMap((cell, index) => [
        ...(index ? [{ text: '  |  ', style: {} }] : []),
        ...childrenByName(child(cell, 'txBody'), 'p').flatMap(
          (paragraph) => paragraphText(paragraph, context).runs,
        ),
      ]),
      style: {},
    }))
  }
}

const imageTypes: Record<string, string> = {
  png: 'image/png',
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
  gif: 'image/gif',
  webp: 'image/webp',
  bmp: 'image/bmp',
}

async function shapeImage(element: Element, context: RenderContext) {
  const source = child(element, 'blipFill')
  const blip = child(source, 'blip')
  const crop = child(source, 'srcRect')
  const path = context.relationships.get(relationshipId(blip, 'embed') ?? '')
  const mime = path && imageTypes[path.split('.').at(-1)?.toLowerCase() ?? '']
  const image = path && context.deck.zip.file(path)
  if (!mime || !image) return undefined
  const bytes = await image.async('arraybuffer')
  if (context.signal.aborted) return undefined
  const url = URL.createObjectURL(new Blob([bytes], { type: mime }))
  context.urls.add(url)
  const left = number(crop, 'l')
  const top = number(crop, 't')
  const width = Math.max(1000, 100000 - left - number(crop, 'r'))
  const height = Math.max(1000, 100000 - top - number(crop, 'b'))
  return {
    url,
    style: {
      left: percentage(-left, width),
      top: percentage(-top, height),
      width: percentage(100000, width),
      height: percentage(100000, height),
    },
  }
}

async function renderShape(
  element: Element,
  context: RenderContext,
  groupOffset = { x: 0, y: 0 },
): Promise<SlideShape | undefined> {
  if (!['sp', 'pic', 'cxnSp', 'graphicFrame', 'grpSp'].includes(element.localName)) return undefined
  const ancestor = placeholderKeys(element)
    .map((key) => context.placeholders.get(key))
    .find(Boolean)
  const placement = transform(element) ?? transform(ancestor)
  const offset = child(placement, 'off')
  const extent = child(placement, 'ext')
  const properties = shapeProperties(element)
  const line = child(properties, 'ln')
  const stroke = fill(line, context.colors)
  const body = child(child(element, 'txBody'), 'bodyPr') ?? child(child(ancestor, 'txBody'), 'bodyPr')
  const anchor = body?.getAttribute('anchor')
  const geometry = child(properties, 'prstGeom')?.getAttribute('prst')
  const text = shapeText(element, context, ancestor)
  const width = Math.max(1, number(extent, 'cx', context.width * 0.8))
  const height = Math.max(1, number(extent, 'cy', context.height * 0.15))
  const rotation = number(placement, 'rot') / 60000
  const flips = `scale(${placement?.getAttribute('flipH') === '1' ? -1 : 1}, ${placement?.getAttribute('flipV') === '1' ? -1 : 1})`
  const style: CSSProperties = {
    left: percentage(number(offset, 'x', context.width * 0.1) - groupOffset.x, context.width),
    top: percentage(number(offset, 'y', context.height * 0.1) - groupOffset.y, context.height),
    width: percentage(width, context.width),
    height: percentage(height, context.height),
    transform: `rotate(${rotation}deg) ${flips}`,
    backgroundColor: fill(properties, context.colors),
    border:
      stroke && stroke !== 'transparent'
        ? `max(1px, ${(number(line, 'w', 12700) * 100) / context.deck.width}cqw) solid ${stroke}`
        : undefined,
    borderRadius: geometry === 'ellipse' ? '50%' : geometry === 'roundRect' ? '10%' : undefined,
    justifyContent: anchor === 'ctr' ? 'center' : anchor === 'b' ? 'end' : 'start',
    padding: text
      ? ['tIns', 'rIns', 'bIns', 'lIns']
          .map((key) => `${(number(body, key, 45720) * 100) / context.deck.width}cqw`)
          .join(' ')
      : undefined,
  }
  if (element.localName === 'grpSp') {
    const childOffset = child(placement, 'chOff')
    const childExtent = child(placement, 'chExt')
    const shapes = await Promise.all(
      Array.from(element.children).map((shape) =>
        renderShape(
          shape,
          {
            ...context,
            width: Math.max(1, number(childExtent, 'cx', width)),
            height: Math.max(1, number(childExtent, 'cy', height)),
          },
          { x: number(childOffset, 'x'), y: number(childOffset, 'y') },
        ),
      ),
    )
    return { style, children: shapes.filter((shape): shape is SlideShape => Boolean(shape)) }
  }
  if (element.localName === 'cxnSp') {
    const pixel = Math.max(1, (number(line, 'w', 12700) * 100) / context.deck.width)
    return {
      style: { ...style, border: undefined },
      children: [
        {
          style: {
            top: '0%',
            left: '0%',
            width: percentage(Math.hypot(width, height), width),
            height: `max(1px, ${pixel / 100}cqw)`,
            transformOrigin: 'left top',
            transform: `rotate(${Math.atan2(height, width)}rad)`,
            backgroundColor: stroke ?? '#64748b',
          },
        },
      ],
    }
  }
  const image = element.localName === 'pic' ? await shapeImage(element, context) : undefined
  const label =
    element.localName === 'pic' && !image
      ? '此图片格式暂无预览'
      : element.localName === 'graphicFrame' && !text
        ? '此图表暂无预览'
        : undefined
  return { style, text, image, label }
}

async function relationXml(zip: JSZip, rels: Map<string, string>, directory: string) {
  const path = Array.from(rels.values()).find((target) => target.startsWith(directory))
  const file = path && zip.file(path)
  if (!path || !file) return
  return { path, xml: packageXml(await file.async('string')), rels: await packageRelationships(zip, path) }
}

async function renderSlide(deck: Deck, path: string, urls: Set<string>, signal: AbortSignal): Promise<Slide> {
  const source = deck.zip.file(path)
  if (!source) throw new Error('未找到幻灯片内容')
  const xml = packageXml(await source.async('string'))
  const relationships = await packageRelationships(deck.zip, path)
  const layout = await relationXml(deck.zip, relationships, 'ppt/slideLayouts/')
  const master = layout && (await relationXml(deck.zip, layout.rels, 'ppt/slideMasters/'))
  const theme = master && (await relationXml(deck.zip, master.rels, 'ppt/theme/'))
  const colors = new Map<string, string>()
  const colorScheme = theme && descendants(theme.xml, 'clrScheme')[0]
  for (const entry of Array.from(colorScheme?.children ?? [])) {
    const value = color(entry, colors)
    if (value) colors.set(entry.localName, value)
  }
  const mapping = master && descendants(master.xml, 'clrMap')[0]
  for (const attribute of Array.from(mapping?.attributes ?? [])) {
    const value = colors.get(attribute.value)
    if (value) colors.set(attribute.localName, value)
  }
  const placeholders = new Map<string, Element>()
  const shapes: SlideShape[] = []
  const context: RenderContext = {
    deck,
    width: deck.width,
    height: deck.height,
    relationships,
    colors,
    placeholders,
    textIds: new Map(),
    urls,
    signal,
  }
  let background = '#ffffff'
  for (const layer of [master, layout, { xml, rels: relationships }]) {
    if (!layer || signal.aborted) continue
    const current = layer.xml === xml
    const bg = child(child(layer.xml.documentElement, 'cSld'), 'bg')
    background = fill(child(bg, 'bgPr'), colors) ?? color(child(bg, 'bgRef'), colors) ?? background
    const nodes = Array.from(shapeTree(layer.xml)?.children ?? [])
    if (current) pptTextNodes(xml).forEach((node, index) => context.textIds.set(node, index))
    const visible = nodes.filter((node) => current || !placeholder(node))
    const rendered = await Promise.all(
      visible.map((node) => renderShape(node, { ...context, relationships: layer.rels })),
    )
    if (current || xml.documentElement.getAttribute('showMasterSp') !== '0') {
      shapes.push(...rendered.filter((shape): shape is SlideShape => Boolean(shape)))
    }
    if (!current) {
      for (const node of nodes) {
        for (const key of placeholderKeys(node)) {
          if (!placeholders.has(key) || transform(node)) placeholders.set(key, node)
        }
      }
    }
  }
  return {
    path,
    background,
    shapes,
    text: new Map(Array.from(context.textIds, ([node, index]) => [index, node.textContent ?? ''])),
  }
}

function drawShapes(shapes: SlideShape[], edits: Record<number, string> | undefined) {
  return shapes.map((shape, index) => (
    <div key={index} className="office-slide-shape" style={shape.style}>
      {shape.image && (
        <div className="office-slide-photo">
          <img src={shape.image.url} style={shape.image.style} alt="" draggable={false} />
        </div>
      )}
      {shape.label && <div className="office-slide-placeholder">{shape.label}</div>}
      {shape.text?.map((paragraph, index) => (
        <div className="office-slide-paragraph" key={index} style={paragraph.style}>
          {paragraph.runs.map((run, index) => (
            <span key={index} style={run.style}>
              {run.key === undefined ? run.text : (edits?.[run.key] ?? run.text)}
            </span>
          ))}
        </div>
      ))}
      {shape.children && drawShapes(shape.children, edits)}
    </div>
  ))
}

async function exportDeck(deck: Deck, edits: SlideEdits) {
  if (!Object.keys(edits).length) return new Uint8Array(deck.source)
  const zip = await readPackage(deck.source)
  for (const [path, changes] of Object.entries(edits)) {
    const file = zip.file(path)
    if (!file) continue
    const xml = packageXml(await file.async('string'))
    const nodes = pptTextNodes(xml)
    for (const [key, value] of Object.entries(changes)) {
      const node = nodes[Number(key)]
      if (!node) continue
      node.textContent = value
      if (/^\s|\s$/.test(value))
        node.setAttributeNS('http://www.w3.org/XML/1998/namespace', 'xml:space', 'preserve')
    }
    zip.file(path, new XMLSerializer().serializeToString(xml))
  }
  return await zip.generateAsync({ type: 'uint8array', compression: 'DEFLATE' })
}

export default function Slides({ url, name, preview }: OfficeProps) {
  const [deck, setDeck] = useState<Deck>()
  const [slide, setSlide] = useState<Slide>()
  const [index, setIndex] = useState(0)
  const [error, setError] = useState('')
  const [slideError, setSlideError] = useState('')
  const [editing, setEditing] = useState(false)
  const [edits, setEdits] = useState<SlideEdits>({})
  const [saved, setSaved] = useState<SlideEdits>({})
  const [selectedRun, setSelectedRun] = useState<number | undefined>()
  const [width, setWidth] = useState(900)
  const stage = useRef<HTMLDivElement>(null)
  const action = useOfficeAction()

  useEffect(() => {
    const controller = new AbortController()
    void officeBytes(url, controller.signal)
      .then(openDeck)
      .then((deck) => {
        if (!controller.signal.aborted) setDeck(deck)
      })
      .catch((error) => {
        if (!controller.signal.aborted) setError(officeError(error))
      })
    return () => controller.abort()
  }, [url])
  useEffect(() => {
    const keys = new Set([...Object.keys(edits), ...Object.keys(saved)])
    if (!preview && deck)
      markDirty(
        url,
        Array.from(keys).some((path) => {
          const runs = new Set(
            [...Object.keys(edits[path] ?? {}), ...Object.keys(saved[path] ?? {})].map(Number),
          )
          return Array.from(runs).some((index) => edits[path]?.[index] !== saved[path]?.[index])
        }),
      )
  }, [url, preview, deck, edits, saved])

  useEffect(() => {
    if (!deck) return
    const controller = new AbortController()
    const urls = new Set<string>()
    setSlide(undefined)
    setSlideError('')
    setSelectedRun(undefined)
    void renderSlide(deck, deck.slides[index], urls, controller.signal)
      .then((slide) => {
        if (!controller.signal.aborted) setSlide(slide)
      })
      .catch((error) => {
        if (!controller.signal.aborted) setSlideError(officeError(error))
      })
    return () => {
      controller.abort()
      for (const url of urls) URL.revokeObjectURL(url)
    }
  }, [deck, index])

  useEffect(() => {
    const target = stage.current
    if (!target) return
    const resize = new ResizeObserver(([entry]) => {
      if (entry.contentRect.width > 0) setWidth(Math.max(120, entry.contentRect.width))
    })
    resize.observe(target)
    return () => resize.disconnect()
  }, [])

  function selectEdit(key: number, text: string) {
    if (!slide) return
    setEdits((previous) => {
      const current = { ...previous[slide.path], [key]: text }
      if (text === slide.text.get(key)) delete current[key]
      const next = { ...previous }
      if (Object.keys(current).length) next[slide.path] = current
      else delete next[slide.path]
      return next
    })
  }

  const activeEdit = slide && edits[slide.path]
  const textRuns = slide && Array.from(slide.text).filter(([, text]) => text.trim())
  const editId = selectedRun ?? textRuns?.[0]?.[0]

  return (
    <>
      {deck && (
        <div className="tools office-tools" aria-label="PowerPoint 工具">
          <Pager
            index={index}
            count={deck.slides.length}
            setIndex={setIndex}
            label="张"
            locked={action.busy}
          />
          {!preview && (
            <div className="office-tool-group">
              <button
                disabled={!slide || action.busy}
                aria-expanded={editing}
                onClick={() => setEditing(!editing)}
              >
                编辑文字
              </button>
              <button
                disabled={action.busy}
                onClick={() =>
                  void action.exportFile(
                    outputName(name, ' - 副本.pptx'),
                    () => exportDeck(deck, edits),
                    () => setSaved(edits),
                  )
                }
              >
                导出 PPTX
              </button>
              <button
                disabled={!slide || action.busy}
                onClick={() => {
                  if (!slide) return
                  void action.exportFile(outputName(name, ` - 第 ${index + 1} 张.txt`), async () =>
                    Array.from(slide.text, ([key, text]) => activeEdit?.[key] ?? text).join('\n'),
                  )
                }}
              >
                导出本张文字
              </button>
            </div>
          )}
        </div>
      )}
      {editing && slide && (
        <div className="office-editor">
          {editId === undefined ? (
            <span>这张幻灯片没有可编辑的文字。</span>
          ) : (
            <>
              <select
                aria-label="选择幻灯片文字片段"
                value={editId}
                onChange={(event) => setSelectedRun(Number(event.target.value))}
              >
                {textRuns?.map(([key, text]) => (
                  <option key={key} value={key}>
                    {text.trim().slice(0, 65)}
                  </option>
                ))}
              </select>
              <input
                aria-label="编辑所选幻灯片文字"
                value={activeEdit?.[editId] ?? slide.text.get(editId) ?? ''}
                disabled={action.busy}
                onChange={(event) => selectEdit(editId, event.target.value)}
              />
              <button
                disabled={activeEdit?.[editId] === undefined || action.busy}
                onClick={() => selectEdit(editId, slide.text.get(editId) ?? '')}
              >
                恢复
              </button>
            </>
          )}
        </div>
      )}
      {(action.status || action.busy) && (
        <div className="office-status" role="status">
          {action.busy ? '正在处理…' : action.status}
        </div>
      )}
      <div className="office-scroll office-paper-bg" ref={stage}>
        {error || slideError ? (
          <OfficeNotice error>无法打开幻灯片。{error || slideError}</OfficeNotice>
        ) : !slide || !deck ? (
          <OfficeNotice>正在读取幻灯片…</OfficeNotice>
        ) : (
          <div
            className="office-slide"
            aria-label={`第 ${index + 1} 张幻灯片`}
            style={{
              width: Math.min(width, 1360),
              aspectRatio: `${deck.width} / ${deck.height}`,
              background: slide.background,
            }}
          >
            {drawShapes(slide.shapes, activeEdit)}
          </div>
        )}
      </div>
    </>
  )
}
