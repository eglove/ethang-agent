import { Head } from "@effect/ui"
import { Html } from "@effect/ui/html"
import { Schema } from "effect"
import { AppRoute } from "../routes.ts"

export const NotFoundPage = Html.component({
  name: "NotFoundPage",
  model: Schema.Struct({}),
  message: Schema.Never
}).make({
  init: () => ({}),
  update: ($) => $.model,
  head: () => [Head.title("Not found")],
  view: (h) =>
    h.section.class("flex flex-col gap-3").children(
      h.h1.class("text-2xl font-bold").children("Page not found"),
      h.p.class("text-[var(--muted)]").children("That address does not match a documentation page."),
      h.a.attr("href", AppRoute.Home.href()).class("text-[var(--accent)]").children("Back to documentation")
    )
})
