export type CellCoordinate = { r: number; c: number }
export type SheetCell = { display: string; input: string; formula: boolean }
export type SheetPage = {
  first: CellCoordinate
  last: CellCoordinate
  cells: (SheetCell | undefined)[][]
}

export const sheetRows = 45
export const sheetColumns = 12

export type SheetRequest =
  | { kind: 'load'; bytes: ArrayBuffer; ext: string }
  | { kind: 'view'; sheet: string; start: CellCoordinate }
  | { kind: 'edit'; sheet: string; address: CellCoordinate; value: string }
  | { kind: 'save'; sheet: string; format: 'csv' | 'xlsx' }

export function columnName(column: number) {
  let name = ''
  while (column >= 0) {
    name = String.fromCharCode(65 + (column % 26)) + name
    column = Math.floor(column / 26) - 1
  }
  return name
}

export function cellName(cell: CellCoordinate) {
  return columnName(cell.c) + String(cell.r + 1)
}

export function readAddress(address: string) {
  const match = /^\$?([a-z]{1,3})\$?([1-9]\d{0,6})$/i.exec(address.trim())
  if (!match) return undefined
  const r = Number(match[2]) - 1
  let c = 0
  for (const letter of match[1].toUpperCase()) c = 26 * c + letter.charCodeAt(0) - 64
  c--
  return r < 1048576 && c < 16384 ? { r, c } : undefined
}
