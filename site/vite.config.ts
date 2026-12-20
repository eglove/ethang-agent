import tailwindcss from "@tailwindcss/vite"
import { plugin as htmlServer } from "@effect/ui/html/HtmlServerVite"
import { markdown } from "@effect/ui/html/MarkdownVite"
import { defineConfig } from "vite"
import { highlight } from "./src/highlight-plugin.ts"
import { linkCheck } from "./src/link-check-plugin.ts"
import { DocFrontmatter, DocIslands } from "./src/markdown.ts"

export default defineConfig({
  plugins: [
    tailwindcss(),
    markdown({ islands: DocIslands, frontmatter: DocFrontmatter }),
    highlight(),
    htmlServer({ entry: "/src/entry.server.ts" }),
    linkCheck()
  ]
})
