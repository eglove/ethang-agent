import { Router } from "@effect/ui"
import { BrowserRouter, HtmlHydrate } from "@effect/ui/html"
import { Effect } from "effect"
import { App } from "./App.ts"
import { AppRoute } from "./routes.ts"

const state = JSON.parse(document.getElementById("state")?.textContent ?? "null")
const root = document.getElementById("app")!

const Main = Effect.gen(function* () {
  const hydrated = yield* HtmlHydrate.hydrateEffect(
    App,
    Router.props(AppRoute),
    root,
    state
  )
  yield* hydrated.adopted
  return yield* Effect.never
}).pipe(
  Effect.scoped,
  Effect.provide(BrowserRouter.layer({ routes: AppRoute }))
)

Effect.runFork(Main)
