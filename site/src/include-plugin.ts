import { readFileSync } from "node:fs"
import { resolve } from "node:path"
import type { Plugin } from "vite"

// A fenced block whose only line names a repository file is replaced by that file's
// contents at build time, so a page shows the code that actually runs rather than a copy
// of it that can drift. The marker is exact:
//
//   ```csharp
//   // include: demos/cut-release/workflows/cut-release.cs
//   ```
const marker = /^```(\w+)\n\/\/ include: (\S+)\n```$/gm

export const include = (root: string): Plugin => ({
  name: "site:include",
  enforce: "pre",
  transform(code, id) {
    if (!id.endsWith(".md")) return undefined
    let changed = false
    const replaced = code.replace(marker, (_match, language: string, path: string) => {
      changed = true
      const body = readFileSync(resolve(root, path), "utf8").replace(/\n$/, "")
      return "```" + language + "\n" + body + "\n```"
    })
    return changed ? { code: replaced, map: null } : undefined
  }
})
