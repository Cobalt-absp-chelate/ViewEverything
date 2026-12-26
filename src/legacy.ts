import { find, read } from 'cfb'
// [MS-DOC] §2.4.1. Limit the piece table to the main document story.
export function extract(bytes: Uint8Array) {
  if (bytes[0] !== 0xd0 || bytes[1] !== 0xcf) throw Error('此文件不是 Word 97–2003 二进制文档')
  const ole = read(bytes, { type: 'array' })
  function stream(name: string) {
    const data = find(ole, name)?.content
    if (!data) throw Error('缺少 Word 文档数据')
    const b = new Uint8Array(data)
    return new DataView(b.buffer)
  }
  const word = stream('WordDocument'),
    flags = word.getUint16(10, true)
  if (flags & 0x100) throw Error('无法读取加密的 Word 文档')
  const table = stream(flags & 512 ? '1Table' : '0Table')
  const count = word.getUint32(76, true)
  let pos = word.getUint32(418, true)
  while (table.getUint8(pos) === 1) pos += 3 + table.getUint16(pos + 1, true)
  if (table.getUint8(pos) !== 2) throw Error('不支持此版本的 DOC')
  const n = (table.getUint32(pos + 1, true) - 4) / 12
  pos += 5
  if (!Number.isInteger(n) || n < 0 || pos + 12 * n + 4 > table.byteLength) throw Error('文档索引损坏')
  const out: string[] = []
  for (let i = 0; i < n; i++) {
    const cp = table.getUint32(pos + i * 4, true)
    if (cp >= count) break
    const len = Math.min(count, table.getUint32(pos + i * 4 + 4, true)) - cp
    const fc = table.getUint32(pos + (n + 1) * 4 + i * 8 + 2, true),
      compressed = !!(fc & 0x40000000)
    const start = (fc & 0x3fffffff) / (compressed ? 2 : 1)
    out.push(
      new TextDecoder(compressed ? 'windows-1252' : 'utf-16le').decode(
        new Uint8Array(word.buffer, start, len * (compressed ? 1 : 2)),
      ),
    )
  }
  return out
    .join('')
    .replace(/\x13[^\x14\x15]*[\x14\x15]/g, '')
    .replace(/[\r\v\f]/g, '\n')
    .replace(/\x07/g, '\t')
    .replace(/[\x00-\x06\x08\x0e-\x1f]/g, '')
}
