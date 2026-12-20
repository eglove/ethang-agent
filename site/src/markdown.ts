import { Schema } from "effect"

// The islands a documentation page may place in its prose: `::Callout{tone="tip"}`.
// The Vite config checks every directive against these schemas at build time, and
// the page decodes each directive's attributes through them when it renders.
export const DocIslands = {
  Callout: Schema.Struct({ tone: Schema.Literals(["note", "tip", "warning"]) })
}

// Frontmatter is flat `key: value` strings between `---` fences.
export const DocFrontmatter = Schema.Struct({
  title: Schema.String,
  summary: Schema.String,
  group: Schema.String,
  order: Schema.String
})
