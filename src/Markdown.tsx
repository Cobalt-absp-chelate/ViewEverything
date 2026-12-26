import { useMemo } from 'react'
import { marked } from 'marked'
import DOMPurify from 'dompurify'
export default function Markdown({ text }: { text: string }) {
  const html = useMemo(
    () =>
      DOMPurify.sanitize(marked.parse(text, { async: false }), {
        USE_PROFILES: { html: true },
        FORBID_TAGS: ['form', 'style', 'video', 'audio', 'input', 'button', 'iframe', 'object'],
        FORBID_ATTR: ['style', 'href', 'srcset', 'id', 'name'],
        ALLOWED_URI_REGEXP: /^data:image\/(?:png|jpeg|gif|webp);base64,/i,
      }),
    [text],
  )
  return (
    <div className="scroll">
      <article className="markdown" dangerouslySetInnerHTML={{ __html: html }} />
    </div>
  )
}
