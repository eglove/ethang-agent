import tailwindcss from "@tailwindcss/vite"
import { plugin as htmlServer } from "@effect/ui/html/HtmlServerVite"
import { markdown } from "@effect/ui/html/MarkdownVite"
import { resolve } from "node:path"
import { defineConfig } from "vite"
import { highlight } from "./src/highlight-plugin.ts"
import { include } from "./src/include-plugin.ts"
import { linkCheck } from "./src/link-check-plugin.ts"
import { DocFrontmatter, DocIslands } from "./src/markdown.ts"

export default defineConfig({
  plugins: [
    tailwindcss(),
    include(resolve(import.meta.dirname, "..")),
    markdown({ islands: DocIslands, frontmatter: DocFrontmatter }),
    highlight(),
    htmlServer({ entry: "/src/entry.server.ts" }),
    linkCheck()
  ]
})
