import { lazy, Suspense } from 'react'
import { OfficeNotice, type OfficeProps } from './office/shared'
import './office.css'

const Pdf = lazy(() => import('./office/Pdf'))
const Word = lazy(() => import('./office/Word'))
const Sheet = lazy(() => import('./office/Sheet'))
const Slides = lazy(() => import('./office/Slides'))

export default function Office(props: OfficeProps) {
  const { ext, url } = props
  const Viewer =
    ext === 'pdf'
      ? Pdf
      : ext === 'docx'
        ? Word
        : ['xlsx', 'xls', 'csv', 'tsv'].includes(ext)
          ? Sheet
          : ext === 'pptx'
            ? Slides
            : null

  return (
    <div className={`office-shell${props.preview ? ' office-quick' : ''}`}>
      <Suspense fallback={<OfficeNotice>正在加载查看器…</OfficeNotice>}>
        {Viewer ? <Viewer key={url} {...props} /> : <OfficeNotice>此格式暂无内置预览。</OfficeNotice>}
      </Suspense>
    </div>
  )
}
