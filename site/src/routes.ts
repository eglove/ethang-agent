import { Route } from "@effect/ui"
import { Schema } from "effect"

export const AppRoute = Route.union({
  Home: Route.make("/"),
  Doc: Route.make("/docs/:slug", { params: { slug: Schema.String } }),
  NotFound: Route.make("/*")
})
