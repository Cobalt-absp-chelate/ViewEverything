import { useEffect, useMemo, useRef, useState } from 'react'
import { ChevronLeft, ChevronRight, Download, File, Folder, Search } from 'lucide-react'
import { formatSize, host, preview, send, type Item } from './bridge'
import './archive.css'

type Entry = { id: number; path: string; size: number | null; directory: boolean; extractable: boolean }
type Listing = { entries: Entry[]; truncated: boolean; revision: string }

const pageSize = 150

export default function Archive({ file }: { file: Item }) {
  const [listing, setListing] = useState<Listing | null>(null)
  const [error, setError] = useState('')
  const [status, setStatus] = useState('')
  const [query, setQuery] = useState('')
  const [page, setPage] = useState(0)
  const [saving, setSaving] = useState(false)
  const extraction = useRef<string | null>(null)
  const canExtract = !!host && !preview

  useEffect(() => {
    const request = crypto.randomUUID()
    let mounted = true
    extraction.current = null
    setSaving(false)
    setListing(null)
    setError('')
    setStatus('')
    setQuery('')
    setPage(0)

    const receive = ({ data }: MessageEvent) => {
      if (data.kind === 'archiveListResult' && data.request === request) {
        if (data.error) setError(data.error)
        else setListing(data)
      }
      if (data.kind === 'archiveExtractResult' && data.request === extraction.current) {
        extraction.current = null
        setSaving(false)
        setStatus(data.error ?? (data.status === 'saved' ? '已提取文件。' : ''))
      }
    }

    if (host) {
      host.addEventListener('message', receive)
      send('archiveList', { id: file.id, request })
    } else if (file.ext === 'zip') {
      Promise.all([import('jszip'), fetch(file.url).then((response) => response.arrayBuffer())])
        .then(([{ default: JSZip }, bytes]) => JSZip.loadAsync(bytes))
        .then((zip) => {
          if (!mounted) return
          const all = Object.values(zip.files)
          const entries = all.slice(0, 10_000).map((entry, id) => ({
            id,
            path: entry.name,
            size: null,
            directory: entry.dir,
            extractable: false,
          }))
          setListing({ entries, truncated: all.length > entries.length, revision: '' })
        })
        .catch(() => {
          if (mounted) setError('无法读取压缩包。')
        })
    } else {
      setError('请在 Windows 应用中查看此压缩包。')
    }

    return () => {
      mounted = false
      host?.removeEventListener('message', receive)
    }
  }, [file.ext, file.id, file.url])

  const entries = useMemo(() => {
    const filter = query.trim().toLocaleLowerCase()
    return (
      listing?.entries.filter((entry) => !filter || entry.path.toLocaleLowerCase().includes(filter)) ?? []
    )
  }, [listing, query])
  const pageCount = Math.ceil(entries.length / pageSize)

  function extract(entry: Entry) {
    if (!listing || !entry.extractable || extraction.current) return
    const request = crypto.randomUUID()
    extraction.current = request
    setSaving(true)
    setStatus('正在提取…')
    send('archiveExtract', { id: file.id, request, entry: entry.id, revision: listing.revision })
  }

  if (error)
    return (
      <div className="notice" role="alert">
        {error}
      </div>
    )
  if (!listing)
    return (
      <div className="notice" role="status">
        正在读取压缩包…
      </div>
    )

  return (
    <section className="archive-view" aria-label="压缩包内容">
      <div className="archive-bar">
        <label className="archive-search">
          <Search size={17} aria-hidden="true" />
          <input
            value={query}
            onChange={(event) => {
              setQuery(event.target.value)
              setPage(0)
            }}
            placeholder="搜索文件路径"
            aria-label="搜索文件路径"
          />
        </label>
        <span>
          {entries.length.toLocaleString()} 项{listing.truncated && ' · 仅列出前 10,000 项'}
        </span>
      </div>
      <div className="archive-scroll">
        {entries.length ? (
          <table>
            <thead>
              <tr>
                <th scope="col">路径</th>
                <th scope="col">大小</th>
                {canExtract && <th scope="col">提取</th>}
              </tr>
            </thead>
            <tbody>
              {entries.slice(page * pageSize, (page + 1) * pageSize).map((entry) => (
                <tr key={entry.id}>
                  <td>
                    <span className="archive-name" title={entry.path}>
                      {entry.directory ? (
                        <Folder size={17} aria-hidden="true" />
                      ) : (
                        <File size={17} aria-hidden="true" />
                      )}
                      <span>{entry.path}</span>
                    </span>
                  </td>
                  <td>{entry.directory || entry.size === null ? '—' : formatSize(entry.size)}</td>
                  {canExtract && (
                    <td>
                      {!entry.directory && (
                        <button
                          aria-label={'提取 ' + entry.path}
                          title={entry.extractable ? '提取文件' : '此文件无法提取'}
                          disabled={saving || !entry.extractable}
                          onClick={() => extract(entry)}
                        >
                          <Download size={16} aria-hidden="true" />
                        </button>
                      )}
                    </td>
                  )}
                </tr>
              ))}
            </tbody>
          </table>
        ) : (
          <div className="notice">{query ? '没有匹配的文件。' : '压缩包中没有文件。'}</div>
        )}
      </div>
      {(pageCount > 1 || status) && (
        <div className="archive-bottom">
          <span role="status" aria-live="polite">
            {status}
          </span>
          {pageCount > 1 && (
            <div className="archive-pages">
              <button aria-label="上一页" disabled={page === 0} onClick={() => setPage(page - 1)}>
                <ChevronLeft size={17} />
              </button>
              <span>
                {page + 1} / {pageCount}
              </span>
              <button aria-label="下一页" disabled={page + 1 >= pageCount} onClick={() => setPage(page + 1)}>
                <ChevronRight size={17} />
              </button>
            </div>
          )}
        </div>
      )}
    </section>
  )
}
