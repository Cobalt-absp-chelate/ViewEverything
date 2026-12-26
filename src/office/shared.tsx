import { useState, type ReactNode } from 'react'
import { saveAs } from '../bridge'

export type OfficeProps = { url: string; name: string; ext: string; preview: boolean }

export function OfficeNotice({ children, error = false }: { children: ReactNode; error?: boolean }) {
  return (
    <div className="office-notice" role={error ? 'alert' : 'status'}>
      {children}
    </div>
  )
}

export function officeError(error: unknown) {
  return error instanceof Error ? error.message : String(error)
}

export async function officeBytes(url: string, signal?: AbortSignal) {
  const response = await fetch(url, { signal })
  if (!response.ok) throw new Error(`无法读取文件（${response.status}）`)
  return await response.arrayBuffer()
}

export function outputName(name: string, suffix: string) {
  return (name.replace(/\.[^.]+$/, '') || name) + suffix
}

export function useOfficeAction() {
  const [busy, setBusy] = useState(false)
  const [status, setStatus] = useState('')

  async function run(action: () => Promise<string | undefined>) {
    if (busy) return
    setBusy(true)
    setStatus('')
    try {
      setStatus((await action()) ?? '')
    } catch (error) {
      setStatus(officeError(error))
    } finally {
      setBusy(false)
    }
  }

  async function exportFile(name: string, produce: () => Promise<Uint8Array | string>, onSave?: () => void) {
    await run(async () => {
      if (!(await saveAs(name, await produce()))) return
      onSave?.()
      return '已保存副本'
    })
  }

  return { busy, status, setStatus, run, exportFile }
}

export function Pager({
  index,
  count,
  setIndex,
  label,
  locked,
}: {
  index: number
  count: number
  setIndex: (index: number) => void
  label: string
  locked?: boolean
}) {
  return (
    <div className="office-pager">
      <button
        type="button"
        disabled={locked || !index}
        onClick={() => setIndex(index - 1)}
        aria-label={`上一${label}`}
      >
        ‹
      </button>
      <input
        type="number"
        min={1}
        max={count}
        key={index}
        defaultValue={index + 1}
        disabled={locked}
        aria-label={`当前${label}`}
        onFocus={(event) => event.currentTarget.select()}
        onBlur={(event) => {
          const entered = Math.trunc(Number(event.currentTarget.value))
          const value = Math.min(count, Math.max(1, entered || index + 1))
          event.currentTarget.value = String(value)
          if (value !== index + 1) setIndex(value - 1)
        }}
        onKeyDown={(event) => {
          if (event.key === 'Enter') event.currentTarget.blur()
        }}
      />
      <span>/ {count}</span>
      <button
        type="button"
        disabled={locked || index >= count - 1}
        onClick={() => setIndex(index + 1)}
        aria-label={`下一${label}`}
      >
        ›
      </button>
    </div>
  )
}
