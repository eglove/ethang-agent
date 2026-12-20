import type { DocumentEncoded } from "@effect/ui/html/Markdown"

export interface CodeSpan {
  readonly text: string
  readonly color: string
}

export interface CodeLine {
  readonly spans: ReadonlyArray<CodeSpan>
}

// One code block, tokenized at build time by src/highlight-plugin.ts.
export interface HighlightedCode {
  readonly lang: string
  readonly lines: ReadonlyArray<CodeLine>
}

export interface DocFields {
  readonly title: string
  readonly summary: string
  readonly group: string
  readonly order: string
}

export interface DocEntry {
  readonly slug: string
  readonly title: string
  readonly summary: string
  readonly group: string
  readonly order: string
  readonly document: DocumentEncoded
  readonly code: Readonly<Record<string, HighlightedCode>>
}

export interface DocGroup {
  readonly name: string
  readonly docs: ReadonlyArray<DocEntry>
}

interface MarkdownModule {
  readonly default: DocumentEncoded
  readonly frontmatter: DocFields | undefined
  readonly code?: Readonly<Record<string, HighlightedCode>> | undefined
}

const modules = import.meta.glob<MarkdownModule>("../content/*.md", { eager: true })

const entries: ReadonlyArray<DocEntry> = Object.entries(modules)
  .map(([path, module]): DocEntry => {
    const slug = path.slice(path.lastIndexOf("/") + 1, -".md".length)
    const fields = module.frontmatter
    if (fields === undefined) {
      throw new Error(`content/${slug}.md has no frontmatter`)
    }
    return {
      slug,
      title: fields.title,
      summary: fields.summary,
      group: fields.group,
      order: fields.order,
      document: module.default,
      code: module.code ?? {}
    }
  })
  .sort((a, b) =>
    a.group.localeCompare(b.group) ||
    a.order.localeCompare(b.order) ||
    a.slug.localeCompare(b.slug)
  )

export const docs: ReadonlyArray<DocEntry> = entries

export const docFor = (slug: string): DocEntry | undefined =>
  docs.find((doc) => doc.slug === slug)

export const docGroups: ReadonlyArray<DocGroup> = docs.reduce<Array<DocGroup>>(
  (groups, doc) => {
    const last = groups.at(-1)
    if (last !== undefined && last.name === doc.group) {
      groups[groups.length - 1] = { name: last.name, docs: [...last.docs, doc] }
    } else {
      groups.push({ name: doc.group, docs: [doc] })
    }
    return groups
  },
  []
)

export const docPaths: ReadonlyArray<string> = ["/", ...docs.map((doc) => `/docs/${doc.slug}`)]
