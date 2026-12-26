import { useEffect, useId, useRef, useState, type FormEvent } from 'react'
import { markDirty } from '../bridge'
import {
  cellName,
  columnName,
  readAddress,
  sheetColumns,
  sheetRows,
  type CellCoordinate,
  type SheetPage,
  type SheetRequest,
} from './sheetTypes'
import {
  OfficeNotice,
  officeBytes,
  officeError,
  outputName,
  useOfficeAction,
  type OfficeProps,
} from './shared'

function sheetConnection() {
  const worker = new Worker(new URL('./sheet.worker.ts', import.meta.url), { type: 'module' })
  const pending = new Map<number, { resolve: (result: unknown) => void; reject: (error: Error) => void }>()
  let next = 0
  worker.onmessage = ({ data }) => {
    const request = pending.get(data.id)
    pending.delete(data.id)
    if (data.error) request?.reject(new Error(data.error))
    else request?.resolve(data.result)
  }
  function rejectAll(error: Error) {
    for (const request of pending.values()) request.reject(error)
    pending.clear()
  }
  worker.onerror = () => rejectAll(new Error('工作表解析进程已退出'))

  function ask<T>(request: SheetRequest): Promise<T> {
    return new Promise((resolve, reject) => {
      const id = next++
      pending.set(id, { resolve: (result) => resolve(result as T), reject })
      try {
        worker.postMessage({ id, request }, request.kind === 'load' ? [request.bytes] : [])
      } catch (error) {
        pending.delete(id)
        reject(error)
      }
    })
  }
  return {
    ask,
    close() {
      worker.terminate()
      rejectAll(new Error('工作表已关闭'))
    },
  }
}

const firstCell = { r: 0, c: 0 }

export default function Sheet({ url, name, ext, preview }: OfficeProps) {
  const connection = useRef<ReturnType<typeof sheetConnection>>(undefined)
  const [names, setNames] = useState<string[]>([])
  const [sheet, setSheet] = useState('')
  const [start, setStart] = useState<CellCoordinate>(firstCell)
  const [page, setPage] = useState<SheetPage>()
  const [selected, setSelected] = useState<CellCoordinate>(firstCell)
  const [address, setAddress] = useState('A1')
  const [value, setValue] = useState('')
  const [revision, refresh] = useState(0)
  const [savedRevision, setSavedRevision] = useState(0)
  const [error, setError] = useState('')
  const action = useOfficeAction()
  const inputId = useId()

  useEffect(() => {
    const controller = new AbortController()
    let worker: ReturnType<typeof sheetConnection> | undefined
    void (async () => {
      worker = sheetConnection()
      connection.current = worker
      const bytes = await officeBytes(url, controller.signal)
      if (controller.signal.aborted) return
      const sheets = await worker.ask<string[]>({ kind: 'load', bytes, ext })
      if (controller.signal.aborted) return
      setNames(sheets)
      setSheet(sheets[0])
    })().catch((error) => {
      if (!controller.signal.aborted) setError(officeError(error))
    })
    return () => {
      controller.abort()
      worker?.close()
      connection.current = undefined
    }
  }, [url, ext])
  useEffect(() => {
    if (!preview && names.length) markDirty(url, revision !== savedRevision)
  }, [url, preview, names, revision, savedRevision])

  useEffect(() => {
    if (!sheet || !connection.current) return
    let current = true
    setPage(undefined)
    connection.current
      .ask<SheetPage>({ kind: 'view', sheet, start })
      .then((result) => {
        if (current) setPage(result)
      })
      .catch((error) => {
        if (current) setError(officeError(error))
      })
    return () => {
      current = false
    }
  }, [sheet, start, revision])

  useEffect(() => {
    if (!page) return
    setValue(page.cells[selected.r - page.first.r]?.[selected.c - page.first.c]?.input ?? '')
  }, [page, selected])

  function select(cell: CellCoordinate) {
    setSelected(cell)
    setAddress(cellName(cell))
  }

  function go(event: FormEvent) {
    event.preventDefault()
    const cell = readAddress(address)
    if (!cell) {
      action.setStatus('请输入有效的单元格地址，如 A1')
      return
    }
    action.setStatus('')
    setStart({
      r: Math.floor(cell.r / sheetRows) * sheetRows,
      c: Math.floor(cell.c / sheetColumns) * sheetColumns,
    })
    select(cell)
    // A sparse sheet can be extended by jumping to an unused cell.
    if (page && (cell.r > page.last.r || cell.c > page.last.c)) setStart(cell)
  }

  async function update(event: FormEvent) {
    event.preventDefault()
    const worker = connection.current
    if (!worker || !page) return
    if (value === (page.cells[selected.r - page.first.r]?.[selected.c - page.first.c]?.input ?? '')) return
    await action.run(async () => {
      await worker.ask({ kind: 'edit', sheet, address: selected, value })
      refresh((revision) => revision + 1)
      return `已更新 ${cellName(selected)}`
    })
  }

  function step(row: number, column: number) {
    const cell = {
      r: Math.max(0, start.r + row * sheetRows),
      c: Math.max(0, start.c + column * sheetColumns),
    }
    setStart(cell)
    select(cell)
  }

  async function exportSheet(format: 'xlsx' | 'csv') {
    const worker = connection.current
    if (!worker) return
    const suffix = format === 'csv' ? ` - ${sheet.replace(/[<>:"/\\|?*]/g, '_')}.csv` : ' - 副本.xlsx'
    await action.exportFile(
      outputName(name, suffix),
      async () => {
        const result = await worker.ask<ArrayBuffer | string>({ kind: 'save', sheet, format })
        return typeof result === 'string' ? result : new Uint8Array(result)
      },
      () => {
        if (format === 'xlsx' || (names.length === 1 && ['csv', 'tsv'].includes(ext)))
          setSavedRevision(revision)
      },
    )
  }

  return (
    <>
      {names.length > 0 && (
        <div className="tools office-tools" aria-label="电子表格工具">
          <select
            value={sheet}
            aria-label="工作表"
            disabled={action.busy}
            onChange={(event) => {
              setSheet(event.target.value)
              setStart(firstCell)
              select(firstCell)
            }}
          >
            {names.map((item) => (
              <option key={item}>{item}</option>
            ))}
          </select>
          <div className="office-tool-group">
            <button disabled={!start.r || action.busy} onClick={() => step(-1, 0)} aria-label="上一组行">
              ↑
            </button>
            <button
              disabled={!page || start.r + sheetRows > page.last.r || action.busy}
              onClick={() => step(1, 0)}
              aria-label="下一组行"
            >
              ↓
            </button>
            <button disabled={!start.c || action.busy} onClick={() => step(0, -1)} aria-label="上一组列">
              ←
            </button>
            <button
              disabled={!page || start.c + sheetColumns > page.last.c || action.busy}
              onClick={() => step(0, 1)}
              aria-label="下一组列"
            >
              →
            </button>
          </div>
          <form className="office-tool-group" onSubmit={go}>
            <input
              className="office-address"
              value={address}
              onChange={(event) => setAddress(event.target.value)}
              aria-label="单元格地址"
            />
            <button disabled={action.busy}>定位</button>
          </form>
          {!preview && (
            <div className="office-tool-group">
              <button disabled={action.busy} onClick={() => void exportSheet('xlsx')}>
                导出 XLSX
              </button>
              <button disabled={action.busy} onClick={() => void exportSheet('csv')}>
                导出当前表 CSV
              </button>
            </div>
          )}
        </div>
      )}
      {!preview && sheet && (
        <form className="office-editor" onSubmit={(event) => void update(event)}>
          <label htmlFor={inputId}>{cellName(selected)}</label>
          <input
            id={inputId}
            value={value}
            onChange={(event) => setValue(event.target.value)}
            disabled={!page || action.busy}
          />
          <button disabled={!page || action.busy}>应用</button>
        </form>
      )}
      {(action.status || action.busy) && (
        <div className="office-status" role="status">
          {action.busy ? '正在处理…' : action.status}
        </div>
      )}
      <div className="office-scroll office-sheet-bg">
        {error ? (
          <OfficeNotice error>无法打开电子表格。{error}</OfficeNotice>
        ) : !page ? (
          <OfficeNotice>正在读取工作表…</OfficeNotice>
        ) : (
          <table className="office-grid" aria-label={sheet}>
            <thead>
              <tr>
                <th aria-label="行号" />
                {page.cells[0]?.map((_, column) => (
                  <th key={column} scope="col">
                    {columnName(page.first.c + column)}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {page.cells.map((row, rowIndex) => (
                <tr key={rowIndex}>
                  <th scope="row">{page.first.r + rowIndex + 1}</th>
                  {row.map((cell, columnIndex) => {
                    const position = { r: page.first.r + rowIndex, c: page.first.c + columnIndex }
                    const active = position.r === selected.r && position.c === selected.c
                    return (
                      <td key={columnIndex} className={active ? 'office-cell-active' : ''}>
                        <button
                          type="button"
                          onClick={() => select(position)}
                          disabled={action.busy}
                          aria-label={`${cellName(position)} ${cell?.display ?? ''}`}
                          aria-pressed={active}
                          title={cell?.formula ? cell.input : cell?.display}
                        >
                          {cell?.display || (cell?.formula ? cell.input : '')}
                        </button>
                      </td>
                    )
                  })}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>
    </>
  )
}
