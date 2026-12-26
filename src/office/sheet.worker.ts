import { read, write, utils, set_cptable, type CellObject, type WorkBook } from 'xlsx'
import * as codepage from 'xlsx/dist/cpexcel.full.mjs'
import {
  cellName,
  sheetColumns,
  sheetRows,
  type CellCoordinate,
  type SheetCell,
  type SheetPage,
  type SheetRequest,
} from './sheetTypes'

set_cptable(codepage)

const port = globalThis as unknown as {
  onmessage: (event: MessageEvent<{ id: number; request: SheetRequest }>) => void
  postMessage: (message: unknown, transfer?: Transferable[]) => void
}

let workbook: WorkBook | undefined
let delimited = false

function decodeDelimited(source: ArrayBuffer) {
  const bytes = new Uint8Array(source)
  if (bytes[0] === 0xff && bytes[1] === 0xfe) return new TextDecoder('utf-16le').decode(bytes)
  if (bytes[0] === 0xfe && bytes[1] === 0xff) return new TextDecoder('utf-16be').decode(bytes)
  try {
    return new TextDecoder('utf-8', { fatal: true }).decode(bytes)
  } catch {
    return new TextDecoder('gb18030').decode(bytes)
  }
}

function worksheet(name: string) {
  const sheet = workbook?.Sheets[name]
  if (!sheet || !workbook?.SheetNames.includes(name)) throw new Error('工作表不存在')
  return sheet
}

function view(sheet: string, start: CellCoordinate): SheetPage {
  const page = worksheet(sheet)
  const used = utils.decode_range(page['!ref'] || 'A1')
  const last = {
    r: Math.min(1048575, Math.max(used.e.r, start.r, 19)),
    c: Math.min(16383, Math.max(used.e.c, start.c, 7)),
  }
  const cells: SheetPage['cells'] = []
  for (let r = start.r; r <= Math.min(start.r + sheetRows - 1, last.r); r++) {
    const row: (SheetCell | undefined)[] = []
    for (let c = start.c; c <= Math.min(start.c + sheetColumns - 1, last.c); c++) {
      const cell = page[cellName({ r, c })] as CellObject | undefined
      row.push(
        cell && {
          display: cell.w ?? utils.format_cell(cell) ?? '',
          input: cell.f ? '=' + cell.f : cell.v == null ? '' : String(cell.v),
          formula: Boolean(cell.f),
        },
      )
    }
    cells.push(row)
  }
  return { first: start, last, cells }
}

function edit(sheet: string, address: CellCoordinate, value: string) {
  const page = worksheet(sheet)
  const key = cellName(address)
  const previous = page[key] as CellObject | undefined
  if (previous?.F) throw new Error('此单元格属于数组公式')
  if (!value) {
    delete page[key]
    return
  }
  let cell: CellObject = { t: 's', v: value }
  if (!delimited && value.startsWith('=') && value.length > 1) {
    cell = { t: 'n', f: value.slice(1) }
  } else if (
    !delimited &&
    /^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:e[+-]?\d+)?$/i.test(value) &&
    Number.isFinite(Number(value))
  ) {
    cell = { t: 'n', v: Number(value) }
  } else if (!delimited && /^(TRUE|FALSE)$/i.test(value)) {
    cell = { t: 'b', v: value.toUpperCase() === 'TRUE' }
  }
  page[key] = { ...cell, z: previous?.z, s: previous?.s, c: previous?.c, l: previous?.l }

  const used = page['!ref'] ? utils.decode_range(page['!ref']) : { s: address, e: address }
  page['!ref'] = utils.encode_range({
    s: { r: Math.min(used.s.r, address.r), c: Math.min(used.s.c, address.c) },
    e: { r: Math.max(used.e.r, address.r), c: Math.max(used.e.c, address.c) },
  })
}

function save(sheet: string, format: 'xlsx' | 'csv') {
  if (!workbook) throw new Error('工作簿尚未载入')
  if (format === 'xlsx')
    return write(workbook, { bookType: 'xlsx', type: 'array', compression: true }) as ArrayBuffer
  const page = worksheet(sheet)
  const used = utils.decode_range(page['!ref'] || 'A1')
  if ((used.e.r - used.s.r + 1) * (used.e.c - used.s.c + 1) > 5_000_000) {
    throw new Error('此工作表使用区域过大，请导出 XLSX')
  }
  const portable = { ...page }
  for (const key of Object.keys(portable)) {
    if (key.startsWith('!')) continue
    const cell = portable[key] as CellObject
    const value = String(cell.v ?? '')
    const signedNumber = /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:e[+-]?\d+)?$/i.test(value)
    if (cell.t === 's' && !signedNumber && /^\s*[=+@-]|^[\t\r\n]/.test(value)) {
      portable[key] = { ...cell, v: "'" + value, w: undefined }
    }
  }
  return '\ufeff' + utils.sheet_to_csv(portable)
}

port.onmessage = ({ data: { id, request } }) => {
  try {
    let result: unknown
    switch (request.kind) {
      case 'load':
        delimited = ['csv', 'tsv'].includes(request.ext)
        workbook = read(delimited ? decodeDelimited(request.bytes) : request.bytes, {
          type: delimited ? 'string' : 'array',
          raw: delimited,
          FS: request.ext === 'tsv' ? '\t' : undefined,
          cellHTML: false,
          cellStyles: true,
          cellFormula: true,
          bookVBA: false,
        })
        if (!workbook.SheetNames.length) throw new Error('工作簿中没有可显示的工作表')
        result = workbook.SheetNames
        break
      case 'view':
        result = view(request.sheet, request.start)
        break
      case 'edit':
        edit(request.sheet, request.address, request.value)
        break
      case 'save':
        result = save(request.sheet, request.format)
        break
    }
    port.postMessage({ id, result }, result instanceof ArrayBuffer ? [result] : [])
  } catch (error) {
    port.postMessage({ id, error: error instanceof Error ? error.message : String(error) })
  }
}
