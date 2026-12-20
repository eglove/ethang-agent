import { readdir, readFile } from "node:fs/promises"
import { join, resolve } from "node:path"
import type { Plugin } from "vite"

const collect = async (dir: string): Promise<Array<string>> => {
  const files: Array<string> = []
  for (const entry of await readdir(dir, { withFileTypes: true })) {
    const full = join(dir, entry.name)
    if (entry.isDirectory()) files.push(...(await collect(full)))
    else if (entry.name.endsWith(".html")) files.push(full)
  }
  return files
}

const routeOf = (outDir: string, file: string): string => {
  const rel = file.slice(outDir.length + 1).split("\\").join("/")
  if (rel === "index.html") return "/"
  if (rel.endsWith("/index.html")) return `/${rel.slice(0, -"index.html".length)}`
  return `/${rel.slice(0, -".html".length)}`
}

// Fails the build when a prerendered page links to a route that was not prerendered.
export const linkCheck = (): Plugin => {
  let outDir = ""
  return {
    name: "site:link-check",
    apply: "build",
    configResolved(config) {
      outDir = resolve(config.root, config.build.outDir)
    },
    // Runs after the prerender plugin's buildApp, which writes the pages.
    async buildApp() {
      const files = await collect(outDir)
      const routes = new Set(files.map((file) => routeOf(outDir, file)))
      const missing: Array<string> = []
      for (const file of files) {
        const route = routeOf(outDir, file)
        if (route === "/404") continue
        const html = await readFile(file, "utf8")
        for (const match of html.matchAll(/<a [^>]*href="([^"]+)"/g)) {
          const href = match[1] ?? ""
          if (/^(https?:|mailto:|tel:|#)/.test(href)) continue
          const path = href.split("#")[0]!.split("?")[0]!
          if (path === "") continue
          const normalised = path.length > 1 && path.endsWith("/") ? path.slice(0, -1) : path
          if (!routes.has(normalised)) missing.push(`${route} -> ${href}`)
        }
      }
      if (missing.length > 0) {
        throw new Error(`Broken internal links:\n${missing.join("\n")}`)
      }
    }
  }
}
