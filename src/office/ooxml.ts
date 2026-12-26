import JSZip from 'jszip'

export function packageXml(source: string) {
  if (/<!DOCTYPE/i.test(source)) throw new Error('文档包含不支持的 XML 声明')
  const xml = new DOMParser().parseFromString(source, 'application/xml')
  if (xml.getElementsByTagName('parsererror').length) throw new Error('文档 XML 无法解析')
  return xml
}

export function childrenByName(element: Element | null | undefined, name: string) {
  return Array.from(element?.children ?? []).filter((child) => child.localName === name)
}

export function child(element: Element | null | undefined, name: string) {
  return childrenByName(element, name)[0]
}

export function descendants(element: Document | Element, name: string) {
  return Array.from(element.getElementsByTagNameNS('*', name))
}

export async function readPackage(bytes: ArrayBuffer) {
  const zip = await JSZip.loadAsync(bytes)
  if (Object.keys(zip.files).length > 15_000) throw new Error('文档包含过多文件')
  return zip
}

export function packagePath(source: string, target: string) {
  if (!target || /^[a-z]+:|^\/\//i.test(target) || target.includes('\\')) return ''
  const parts = target.startsWith('/') ? [] : source.split('/').slice(0, -1)
  for (const part of target.split('/')) {
    if (!part || part === '.') continue
    if (part === '..') {
      if (!parts.length) return ''
      parts.pop()
    } else {
      parts.push(part)
    }
  }
  return parts.join('/')
}

export async function packageRelationships(zip: JSZip, source: string) {
  const parts = source.split('/')
  const name = parts.pop()
  const file = zip.file([...parts, '_rels', `${name}.rels`].join('/'))
  const relationships = new Map<string, string>()
  if (!file) return relationships
  const xml = packageXml(await file.async('string'))
  for (const element of descendants(xml, 'Relationship')) {
    if (element.getAttribute('TargetMode')?.toLowerCase() === 'external') continue
    const id = element.getAttribute('Id')
    const target = packagePath(source, element.getAttribute('Target') ?? '')
    if (id && target) relationships.set(id, target)
  }
  return relationships
}

export function relationshipId(element: Element | undefined, name: string) {
  return (
    element &&
    Array.from(element.attributes).find(
      (attribute) => attribute.localName === name && attribute.namespaceURI?.endsWith('/relationships'),
    )?.value
  )
}
