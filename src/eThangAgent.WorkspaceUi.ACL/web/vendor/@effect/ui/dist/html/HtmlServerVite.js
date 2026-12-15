var __rewriteRelativeImportExtension = this && this.__rewriteRelativeImportExtension || function (path, preserveJsx) {
  if (typeof path === "string" && /^\.\.?\//.test(path)) {
    return path.replace(/\.(tsx)$|((?:\.d)?)((?:\.[^./]+?)?)\.([cm]?)ts$/i, function (m, tsx, d, ext, cm) {
      return tsx ? preserveJsx ? ".jsx" : ".js" : d && (!ext || !cm) ? m : d + ext + "." + cm.toLowerCase() + "js";
    });
  }
  return path;
};
/**
 * A Vite plugin that renders an `@effect/ui` app on the server in
 * `vite dev` and prerenders its pages in `vite build`.
 *
 * `@effect/ui/html` doesn't re-export it.
 *
 * The app's server entry exports a `default` Layer that adds its routes to
 * `HttpRouter`, such as `HtmlServerHttp.layerHttp`, and `prerender`, the
 * paths to prerender, as an array or an Effect of one. It renders its pages
 * with `document` from `virtual:@effect/ui/document`, which fills
 * `index.html` with `HtmlServer.document`. Add
 * `@effect/ui/html/HtmlServerViteDocument` to `compilerOptions.types` for
 * that module's types. `index.html` holds the static markup and the
 * `<!--app-html-->` marker where the page goes.
 *
 * In dev, Vite answers module, asset and `/@vite` requests first, and every
 * other request goes to the server entry. The template is `index.html`
 * after Vite's HTML transforms. Editing a module or `index.html` reloads
 * the server entry on the next request.
 *
 * In a build, it builds the client, then the server entry, using the
 * client's `index.html` as the template. It requests each `prerender`
 * path at `origin` with `HtmlServer.Static` set to `true` and writes a
 * 200 to `<path>.html`, or `index.html` for a path ending in `/`, and a
 * 404 to `404.html`. Any other status fails the build. When
 * `serverOutDir` is omitted, the server build isn't kept.
 *
 * With `serverOutDir`, the build emits a server entry and declaration file.
 * By default, the entry is
 * `<serverOutDir>/index.js` (or `index.mjs` when the app's package isn't
 * `"type": "module"`). It exports `handler` and `dispose` from
 * `HttpRouter.toWebHandler`. A host serves files from the client `outDir`
 * first and passes remaining requests to `handler`. `serverOutDir` must
 * not overlap the client `outDir`.
 *
 * For server rendering, the plugin adds `@effect/ui` and installed packages
 * that depend on it to `ssr.noExternal` so component libraries share the
 * app's copy; list a package in `ssr.external` to opt it out.
 *
 * When another renderer builds the page shell, reduce `index.html` to its
 * asset tags and a `<!--app-html-->` marker directly in `<body>`, so the
 * shell renders the container the client hydrates. `document` inserts
 * `html` and `head` as given, so pass the shell's markup there and spread
 * the rest of `rendered`. Append the shell's own `<html>` or `<body>`
 * attributes to `htmlAttributes` or `bodyAttributes`, after a space. Give
 * `<title>` and each `<html>` or `<body>` attribute a single owner, since
 * neither is merged.
 *
 * For a non-root Vite `base`, pass `import.meta.env.BASE_URL` as `base`
 * to `layerHttp` and `BrowserRouter.layer`. The dev server and the
 * `serverOutDir` handler receive URLs with the base prefix. Prerender
 * paths are app-relative: with `base: "/docs/"`, `"/about"` is requested
 * as `"/docs/about"` but written to `about.html`.
 * Prerender paths are read before the entry's Layer sets the routes' base.
 *
 * Relative bases keep routes at the root. Full-URL bases do too in builds,
 * but in dev Vite sets `BASE_URL` to the URL's path, such as `"/static/"`,
 * and routes use that path as their base.
 *
 * **Gotchas**
 *
 * Every prerendered page is filled from the root `index.html`. With a
 * relative `base` such as `"./"`, its `./assets/…` URLs only resolve from
 * pages at the root, so `people/1.html` loses its assets. Use an absolute
 * `base` for nested pages.
 *
 * `vite build --watch` isn't supported and fails before building. Use
 * `vite dev` to rebuild on changes.
 *
 * `vite build` imports the server entry in Node to read `prerender`, even
 * when no paths are listed. Entries targeting other runtimes, such as
 * Cloudflare Workers, must also be importable in Node at build time.
 *
 * **Example** (Configuring the plugin)
 *
 * ```ts
 * import { plugin } from "@effect/ui/html/HtmlServerVite"
 *
 * // vite.config.ts: export default { plugins: [ssr] }
 * const ssr = plugin({ entry: "/src/entry.server.ts" })
 *
 * // src/entry.server.ts:
 * //
 * // import { document } from "virtual:@effect/ui/document"
 * // export default layerHttp(App, { routes: AppRoute, document, base: import.meta.env.BASE_URL })
 * // export const prerender = [AppRoute.Home.href()]
 * ```
 *
 * **Example** (Shell from another renderer)
 *
 * ```ts
 * import type { HtmlServer } from "@effect/ui/html"
 * import { document } from "virtual:@effect/ui/document"
 *
 * // src/entry.server.ts: pass `page` to `layerHttp` as `document`.
 * const page = (rendered: HtmlServer.Rendered<unknown>): string => {
 *   const shell = renderShell(rendered.html) // the other renderer
 *   return document({
 *     ...rendered,
 *     html: shell.body,
 *     head: shell.head + rendered.head
 *   })
 * }
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as fs from "node:fs/promises";
import * as path from "node:path";
import { Readable } from "node:stream";
import { pipeline } from "node:stream/promises";
import { pathToFileURL } from "node:url";
/** The URL with Vite's `base`, which Vite strips from `url`. */
const originalUrl = request => request.originalUrl ?? request.url ?? "/";
const documentId = "virtual:@effect/ui/document";
const serverId = "virtual:@effect/ui/server";
const effectUi = /^@effect\/ui/;
const declaration = /*#__PURE__*/["import type { Context } from \"effect/Context\"", "", "export declare const handler: (", "  request: Request,", "  context?: Context<never> | undefined", ") => Promise<Response>", "export declare const dispose: () => Promise<void>", ""].join("\n");
/**
 * Creates the Vite plugin.
 *
 * @stability experimental
 * @category constructors
 * @since 0.1.0
 */
export const plugin = options => {
  const origin = options.origin ?? "http://localhost";
  let devServer;
  // The app's `index.html` in dev, and the client build's in a build.
  let templateFile = "";
  // Closes each dev server, by its client environment. A restart
  // configures the new server before it closes the old one.
  const closers = new WeakMap();
  const template = async context => {
    const html = await fs.readFile(templateFile, "utf8");
    if (devServer === undefined) return html;
    context.addWatchFile(templateFile);
    return devServer.transformIndexHtml("/", html);
  };
  return {
    name: "effect-ui-html-server",
    // Shared, so the server build sees the `templateFile` that `buildApp` sets.
    sharedDuringBuild: true,
    config: async ({
      root
    }, {
      isPreview
    }) => ({
      // In dev, page requests that Vite doesn't answer reach the server
      // entry. A preview serves `/about` from `about.html`.
      appType: isPreview ? "mpa" : "custom",
      builder: {},
      ssr: {
        noExternal: [effectUi, ...(await uiPackages(path.resolve(root ?? "")))]
      },
      environments: {
        ssr: {
          build: {
            copyPublicDir: false,
            rolldownOptions: {
              input: {
                index: serverId
              }
            },
            ...(options.serverOutDir === undefined ? {
              write: false
            } : {
              outDir: options.serverOutDir
            })
          }
        }
      }
    }),
    resolveId: source => source === documentId || source === serverId ? `\0${source}` : undefined,
    async load(id) {
      if (id === `\0${documentId}`) {
        return [`import { document as fill } from "@effect/ui/html/HtmlServer"`, `const template = ${JSON.stringify(await template(this))}`, `export const document = (rendered) => fill(template, rendered)`].join("\n");
      }
      if (id === `\0${serverId}`) {
        return [`import * as entry from ${JSON.stringify(options.entry)}`, `import { Static } from "@effect/ui/html/HtmlServer"`, `import * as Context from "effect/Context"`, `import { flatMap, isEffect, runPromise } from "effect/Effect"`, `import { withLoggerDisabled } from "effect/http/HttpMiddleware"`, `import { toWebHandler } from "effect/http/HttpRouter"`, `const Prerender = Context.Reference("@effect/ui/html/HtmlServerVite/Prerender", { defaultValue: () => false })`,
        // Built on the first request, so `prerender` is evaluated before the entry's Layer sets a base.
        `let web`, `export const handler = (request, context) => (web ??= toWebHandler(entry.default, {`, `  disableLogger: ${devServer !== undefined},`, `  middleware: (app) => flatMap(Prerender, (prerendering) => prerendering ? withLoggerDisabled(app) : app)`, `})).handler(request, context)`, `export const dispose = async () => web?.dispose()`, `export const prerender = async () => isEffect(entry.prerender) ? runPromise(entry.prerender) : entry.prerender ?? []`, `export const prerenderContext = Context.add(Static.context(true), Prerender, true)`].join("\n");
      }
      return undefined;
    },
    configureServer(server) {
      devServer = server;
      templateFile = path.join(server.config.root, "index.html");
      // Read now: on restart, Vite copies the new server's fields onto this one.
      const {
        client,
        ssr
      } = server.environments;
      const {
        logger
      } = server.config;
      let current;
      let closing = false;
      const seen = new WeakSet();
      const active = new Map();
      const inflight = new Set();
      const disposing = new Set();
      const track = (set, promise) => {
        set.add(promise);
        promise.then(() => set.delete(promise));
      };
      const dispose = module => {
        track(disposing, module.dispose().catch(error => logger.error(`HtmlServerVite failed to dispose the server entry: ${error}`)));
      };
      /** Disposes a module once it is replaced and answers no request. */
      const disposeIdle = module => {
        if (module !== current && !active.has(module)) dispose(module);
      };
      /** Holds `module` while `serve` runs, so a reload can't dispose it. */
      const hold = async (module, serve) => {
        active.set(module, (active.get(module) ?? 0) + 1);
        try {
          await serve();
        } finally {
          const count = active.get(module) - 1;
          if (count > 0) {
            active.set(module, count);
          } else {
            active.delete(module);
            disposeIdle(module);
          }
        }
      };
      const load = async () => {
        const {
          runner
        } = ssr;
        if (runner === undefined) {
          throw new Error("HtmlServerVite needs a runnable ssr environment");
        }
        const module = await runner.import(serverId);
        // A new module means an edit re-evaluated the entry. A module that
        // was already replaced never becomes current again.
        if (!seen.has(module)) {
          seen.add(module);
          const previous = current;
          current = module;
          if (previous !== undefined) disposeIdle(previous);
        }
        return current;
      };
      const serve = (request, response, next) => load().then(module => {
        // The client left while the entry was loading.
        if (response.destroyed) return;
        // A client that leaves aborts the request, but the module stays
        // held until the handler and the body have settled.
        const abort = new AbortController();
        const leave = () => {
          if (!response.writableFinished) abort.abort();
        };
        response.once("close", leave);
        return hold(module, async () => {
          try {
            const answer = await module.handler(toRequest(request, abort.signal));
            await send(response, answer);
          } finally {
            response.off("close", leave);
          }
        });
      }).catch(error => {
        if (!response.destroyed) next(error);
      });
      // Refuses new requests, lets in-flight ones settle (which disposes
      // replaced modules), then disposes the current one.
      closers.set(client, async () => {
        closing = true;
        await Promise.all(inflight);
        const last = current;
        current = undefined;
        if (last !== undefined) dispose(last);
        await Promise.all(disposing);
      });
      const {
        base
      } = server.config;
      // Returned, so it runs after Vite's own middlewares.
      return () => {
        server.middlewares.use((request, response, next) => {
          // In middleware mode, Vite passes on requests outside its base.
          if (!`${originalUrl(request).split("?")[0]}/`.startsWith(base)) {
            return next();
          }
          if (closing) {
            response.statusCode = 503;
            response.end();
            return;
          }
          track(inflight, serve(request, response, next));
        });
      };
    },
    async buildApp(builder) {
      const {
        client,
        ssr
      } = builder.environments;
      if (client.config.build.watch || ssr.config.build.watch) {
        throw new Error("HtmlServerVite doesn't support `vite build --watch`. Use `vite dev` to rebuild on changes.");
      }
      const {
        cacheDir,
        env
      } = ssr.config;
      const clientDirs = resolvedOutDirs(client);
      const outDir = clientDirs[0];
      const serverDirs = options.serverOutDir === undefined ? undefined : resolvedOutDirs(ssr);
      if (serverDirs !== undefined) {
        const canonicalClient = await Promise.all(clientDirs.map(canonicalDir));
        const canonicalServer = await Promise.all(serverDirs.map(canonicalDir));
        for (const serverDir of canonicalServer) {
          for (const clientDir of canonicalClient) {
            if (overlaps(clientDir, serverDir)) {
              throw new Error(`HtmlServerVite: \`serverOutDir\` (${serverDir}) must not overlap the client \`outDir\` (${clientDir}). Set \`build.outDir\` (for example \`"dist/client"\`) to a sibling directory.`);
            }
          }
        }
      }
      await builder.build(client);
      templateFile = path.join(outDir, "index.html");
      const rawOutput = await builder.build(ssr);
      const bundles = Array.isArray(rawOutput) ? rawOutput : [rawOutput];
      if (serverDirs !== undefined) {
        await Promise.all(bundles.map((bundle, index) => {
          const bundleEntry = bundle.output.find(file => file.isEntry);
          return write(serverDirs[index] ?? serverDirs[0], bundleEntry.fileName.replace(/\.([cm]?)js$/, ".d.$1ts"), declaration);
        }));
      }
      const output = bundles[0];
      const entry = output.output.find(file => file.isEntry);
      await fs.mkdir(cacheDir, {
        recursive: true
      });
      // Keep the prerender copy inside the project so external imports resolve.
      const dir = await fs.mkdtemp(path.join(cacheDir, "effect-ui-server-"));
      try {
        await Promise.all(output.output.map(file => write(dir, file.fileName, file.code ?? file.source ?? "")));
        const module = await import(__rewriteRelativeImportExtension(pathToFileURL(path.join(dir, entry.fileName)).href));
        // Match Route's base normalization, including Home's trailing slash.
        const {
          BASE_URL
        } = env;
        const base = typeof BASE_URL === "string" && /^\/(?!\/)/.test(BASE_URL) ? BASE_URL : "/";
        const prefix = base.replace(/\/$/, "");
        try {
          // Settled, so no render outlives the handler when one fails.
          const results = await Promise.allSettled((await module.prerender()).map(async url => {
            const target = new URL(url, origin);
            const {
              pathname
            } = target;
            target.pathname = pathname === "/" ? base : prefix + pathname;
            const response = await module.handler(new Request(target), module.prerenderContext);
            await write(outDir, fileName(pathname, response.status), await response.text());
          }));
          const failed = results.find(result => result.status === "rejected");
          if (failed !== undefined) throw failed.reason;
        } finally {
          await module.dispose();
        }
      } finally {
        await fs.rm(dir, {
          recursive: true,
          force: true
        });
      }
    },
    // Closes the dev server that owns this environment. Builds register none.
    async buildEnd() {
      await closers.get(this.environment)?.();
    }
  };
};
const resolvedOutDirs = environment => {
  const {
    build,
    root
  } = environment.config;
  const fallback = path.resolve(root, build.outDir);
  const output = build.rolldownOptions?.output;
  if (output === undefined) return [fallback];
  const outputs = Array.isArray(output) ? output : [output];
  if (outputs.length === 0) return [fallback];
  return outputs.map(item => item.dir === undefined ? fallback : path.resolve(root, item.dir));
};
/** Resolves symlinks along the deepest existing ancestor of `dir`. */
const canonicalDir = async dir => {
  let current = path.resolve(dir);
  const tail = [];
  while (true) {
    try {
      return path.join(await fs.realpath(current), ...tail);
    } catch {
      const parent = path.dirname(current);
      if (parent === current) return path.join(current, ...tail);
      tail.unshift(path.basename(current));
      current = parent;
    }
  }
};
const withSep = dir => dir.endsWith(path.sep) ? dir : `${dir}${path.sep}`;
/** Whether one resolved directory is the other, or inside it. */
const overlaps = (a, b) => withSep(a).startsWith(withSep(b)) || withSep(b).startsWith(withSep(a));
const fileName = (pathname, status) => {
  if (status === 404) {
    return "404.html";
  }
  if (status !== 200) {
    throw new Error(`Prerendering ${pathname} answered ${status}`);
  }
  const segments = pathname.split("/").map(segment => {
    const name = decodeURIComponent(segment);
    if (/[/\\\0]/.test(name) || name === "." || name === "..") {
      throw new Error(`Prerendering ${pathname} has no file name`);
    }
    return name;
  });
  const file = segments.join("/");
  return file.endsWith("/") ? `${file}index.html` : `${file}.html`;
};
const write = async (dir, file, content) => {
  const target = path.join(dir, file);
  if (!target.startsWith(dir + path.sep)) {
    throw new Error(`${file} is outside ${dir}`);
  }
  await fs.mkdir(path.dirname(target), {
    recursive: true
  });
  await fs.writeFile(target, content);
};
const toRequest = (request, signal) => {
  const headers = new Headers();
  for (const [name, value] of Object.entries(request.headers)) {
    if (value === undefined || name.startsWith(":")) continue;
    for (const item of Array.isArray(value) ? value : [value]) {
      headers.append(name, item);
    }
  }
  const method = request.method ?? "GET";
  const protocol = "encrypted" in request.socket ? "https" : "http";
  return new Request(new URL(originalUrl(request), `${protocol}://${request.headers.host}`), {
    method,
    headers,
    signal,
    ...(method === "GET" || method === "HEAD" ? {} : {
      body: Readable.toWeb(request),
      duplex: "half"
    })
  });
};
const send = async (response, answer) => {
  response.statusCode = answer.status;
  response.setHeaders(answer.headers);
  if (answer.body === null) {
    response.end();
  } else {
    await pipeline(Readable.fromWeb(answer.body), response);
  }
};
const findPackage = async (from, sub = "") => {
  let current = from;
  while (true) {
    const dir = path.join(current, sub);
    const json = await fs.readFile(path.join(dir, "package.json"), "utf8").then(text => JSON.parse(text.replace(/^\uFEFF/, ""))).catch(() => undefined);
    if (json) return {
      dir,
      json
    };
    const parent = path.dirname(current);
    if (parent === current) return undefined;
    current = parent;
  }
};
const uiPackages = async root => {
  const names = new Set();
  const crawled = new Set();
  const crawl = (from, dependencies) => Promise.all(dependencies.map(async name => {
    const found = await findPackage(from, path.join("node_modules", name));
    if (found === undefined) return;
    const own = Object.keys({
      ...found.json.dependencies,
      ...found.json.peerDependencies
    });
    if (!own.some(dependency => effectUi.test(dependency))) return;
    names.add(name);
    // The real path, so a symlinked package finds its own dependencies.
    const dir = await fs.realpath(found.dir);
    if (crawled.has(dir)) return;
    crawled.add(dir);
    await crawl(dir, own);
  }));
  const app = await findPackage(root);
  if (app !== undefined) {
    await crawl(app.dir, Object.keys({
      ...app.json.dependencies,
      ...app.json.devDependencies
    }));
  }
  // Sorted, since the crawl's order varies and Vite hashes this list.
  return [...names].filter(name => !effectUi.test(name)).sort();
};
//# sourceMappingURL=HtmlServerVite.js.map