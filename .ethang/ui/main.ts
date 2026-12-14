import "./style.css"
import { Component, Query, UiSchema } from "@effect/ui"
import { BrowserHost, Html } from "@effect/ui/html"
import { Effect, Layer, Schema } from "effect"
import { FetchHttpClient, HttpClient, HttpClientResponse } from "effect/http"
import { AsyncResult } from "effect/reactivity"

// This workspace's own interface: a browser over the files the harness is working in.
//
// The harness serves this page from its own loopback origin and hands it the credential it
// needs, so every read here is an ordinary HTTP call against the same surface any other
// client calls. Nothing in this file knows a port, a path or a process.

const context = (globalThis as unknown as { ethang?: { token?: string | null } }).ethang
const token = context?.token ?? null
const credential = token === null ? "" : `token=${encodeURIComponent(token)}`

const Entry = Schema.Struct({
  path: Schema.String,
  name: Schema.String,
  isDirectory: Schema.Boolean
})

const Listing = Schema.Struct({ entries: Schema.Array(Entry) })
const Contents = Schema.Struct({ text: Schema.String })

// The workspace root's entries. No arguments, so one entry serves every instance.
class ListRoot extends Query.Service<ListRoot>()("workspace/ListRoot", {
  success: Listing,
  staleTime: "2 seconds"
}) {
  static readonly layer = this.toLayer(
    Effect.gen(function*() {
      const client = (yield* HttpClient.HttpClient).pipe(HttpClient.filterStatusOk)
      return () =>
        client.get(`/ui/tree?${credential}`).pipe(
          Effect.flatMap(HttpClientResponse.schemaBodyJson(Listing)),
          Effect.orDie
        )
    })
  )
}

// One file's text. Cached per path, so clicking back to a file shows it without a read.
class ReadFile extends Query.Service<ReadFile>()("workspace/ReadFile", {
  args: { path: Schema.String },
  success: Contents,
  staleTime: "2 seconds"
}) {
  static readonly layer = this.toLayer(
    Effect.gen(function*() {
      const client = (yield* HttpClient.HttpClient).pipe(HttpClient.filterStatusOk)
      return ({ path }) =>
        client
          .get(`/ui/file?${credential}&path=${encodeURIComponent(path)}`)
          .pipe(
            Effect.flatMap(HttpClientResponse.schemaBodyJson(Contents)),
            Effect.orDie
          )
    })
  )
}

export const WorkspaceMessage = UiSchema.TaggedEnum({
  OpenedFile: { path: Schema.String }
})

const WorkspaceNoDeps = Html.component({
  name: "Workspace",
  model: Schema.Struct({ path: Schema.String }),
  message: WorkspaceMessage,
  queries: {
    root: { query: ListRoot, args: () => ({}) },
    // No file picked means no read at all: an empty path would be a request for the
    // workspace root, which is a directory and not something this page can show.
    file: {
      query: ReadFile,
      args: ({ model }) => (model.path === "" ? undefined : { path: model.path })
    }
  }
}).make({
  init: () => ({ path: "" }),
  update: ($, message) =>
    WorkspaceMessage.match(message, {
      OpenedFile: ({ path }) => $.evolve({ path })
    }),
  view: (h, model) =>
    h.div.class("shell").children(
      h.header.class("bar").children(
        h.h1("Workspace"),
        h.span.class("hint").children(
          model.path === "" ? "Pick a file to read it." : model.path
        )
      ),
      h.div.class("body").children(
        h.nav.class("tree").children(
          AsyncResult.match(h.queries.root, {
            onInitial: () => h.p.class("note").children("Reading the workspace..."),
            onFailure: () => h.p.class("note").children("The workspace could not be read."),
            onSuccess: ({ value: listing }) =>
              h.ul(
                listing.entries.map((entry) =>
                  h.li.key(entry.path).class(entry.isDirectory ? "dir" : "file").children(
                    h.a
                      .attr("href", "#")
                      .on("click", WorkspaceMessage.OpenedFile({ path: entry.path }))
                      .children(entry.isDirectory ? entry.name + "/" : entry.name)
                  )
                )
              )
          })
        ),
        h.main.class("view").children(
          AsyncResult.match(h.queries.file, {
            onInitial: () => h.p.class("note").children("Nothing open."),
            onFailure: () =>
              h.p.class("note").children("That file is not something this page can show."),
            onSuccess: ({ value: contents }) => h.pre(contents.text)
          })
        )
      )
    )
})

// The queries reach the harness over the browser's own fetch; the page provides that Layer,
// so the component names no transport.
export const App = WorkspaceNoDeps.pipe(
  Component.provide(Layer.mergeAll(ListRoot.layer, ReadFile.layer))
)

const Main = BrowserHost.mount(App, {}, document.getElementById("app")!).pipe(
  Layer.provide(FetchHttpClient.layer)
)

Effect.runFork(Layer.launch(Main))
