import { codeToTokens } from "shiki"
import type { Plugin } from "vite"
import type { HighlightedCode } from "./content.ts"

interface EncodedBlock {
  readonly _tag: string
  readonly language?: string | null | undefined
  readonly value?: string | undefined
  readonly items?: ReadonlyArray<{ readonly blocks: ReadonlyArray<EncodedBlock> }> | undefined
  readonly blocks?: ReadonlyArray<EncodedBlock> | undefined
}

interface Found {
  readonly index: number
  readonly lang: string
  readonly value: string
}

// Walks the encoded document in the order the Markdown renderer visits its blocks,
// so each code block's index matches the occurrence index its view receives.
const collect = (blocks: ReadonlyArray<EncodedBlock>, found: Array<Found>): void => {
  for (const block of blocks) {
    switch (block._tag) {
      case "CodeBlock":
        found.push({
          index: found.length,
          lang: block.language ?? "text",
          value: block.value ?? ""
        })
        break
      case "List":
        for (const item of block.items ?? []) collect(item.blocks, found)
        break
      case "Blockquote":
      case "Island":
        collect(block.blocks ?? [], found)
        break
      default:
        break
    }
  }
}

const tokenize = async (value: string, lang: string): Promise<HighlightedCode> => {
  const run = (language: string) =>
    codeToTokens(value, {
      lang: language as "text",
      themes: { light: "github-light", dark: "github-dark" },
      defaultColor: "light-dark()"
    })
  const result = await run(lang).catch(() => run("text"))
  return {
    lang,
    lines: result.tokens.map((line) => ({
      spans: line.map((token) => ({
        text: token.content,
        color: token.htmlStyle?.color ?? ""
      }))
    }))
  }
}

// Tokenizes every fenced code block in a compiled Markdown module at build time,
// and exports the result as `code`, keyed by the block's occurrence index.
export const highlight = (): Plugin => ({
  name: "site:highlight",
  async transform(code, id) {
    if (!id.endsWith(".md")) return undefined
    const marker = "\nexport const frontmatter = "
    const end = code.indexOf(marker)
    if (!code.startsWith("export default ") || end < 0) return undefined
    const encoded = JSON.parse(code.slice("export default ".length, end)) as {
      readonly blocks: ReadonlyArray<EncodedBlock>
    }
    const found: Array<Found> = []
    collect(encoded.blocks, found)
    const highlighted: Record<string, HighlightedCode> = {}
    for (const block of found) {
      highlighted[String(block.index)] = await tokenize(block.value, block.lang)
    }
    return {
      code: `${code}export const code = ${JSON.stringify(highlighted)}\n`,
      map: null
    }
  }
})
