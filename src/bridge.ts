export type Item = { id: string; name: string; path: string; size: number; ext: string; url: string }
export type Settings = {
  theme: 'minimal' | 'liquid' | 'windows'
  transparency: number
  enabled: boolean
  shortcut: string
}
export const host = (window as any).chrome?.webview
export const preview = location.search === '?preview'
export function send(kind: string, data: object = {}) {
  host?.postMessage({ kind, ...data })
}
export function markDirty(url: string, value: boolean) {
  window.dispatchEvent(new CustomEvent('edited', { detail: { url, value } }))
}
export async function saveAs(name: string, data: Uint8Array | string): Promise<boolean> {
  const bytes = typeof data === 'string' ? new TextEncoder().encode(data) : data
  if (!host) {
    const blob = new Blob([bytes as BlobPart])
    const a = document.createElement('a')
    a.download = name
    a.href = URL.createObjectURL(blob)
    a.click()
    setTimeout(() => URL.revokeObjectURL(a.href), 10000)
    return true
  }
  const request = crypto.randomUUID()
  let offset = 0
  return new Promise((resolve) => {
    const receive = ({ data }: MessageEvent) => {
      if (data.request !== request) return
      if (data.kind === 'saved') {
        host.removeEventListener('message', receive)
        resolve(data.saved)
      } else if (data.kind === 'next') {
        if (offset === bytes.length) {
          send('save', { request })
          return
        }
        const end = Math.min(bytes.length, offset + 384 * 1024)
        let binary = ''
        while (offset < end) {
          const next = Math.min(offset + 8192, end)
          binary += String.fromCharCode(...bytes.subarray(offset, next))
          offset = next
        }
        send('save', { request, data: btoa(binary) })
      }
    }
    host.addEventListener('message', receive)
    send('save', { request, name })
  })
}
export function formatSize(size: number) {
  const n = Math.min(4, Math.floor(Math.log(Math.max(1, size)) / Math.log(1024)))
  return (size / 1024 ** n).toFixed(n ? 1 : 0) + ' ' + ['B', 'KB', 'MB', 'GB', 'TB'][n]
}
