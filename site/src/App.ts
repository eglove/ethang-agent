import { Head, Router, UiSchema } from "@effect/ui"
import { Html, HtmlHead } from "@effect/ui/html"
import { Schema } from "effect"
import { docGroups } from "./content.ts"
import { DocPage } from "./pages/DocPage.ts"
import { HomePage } from "./pages/HomePage.ts"
import { NotFoundPage } from "./pages/NotFoundPage.ts"
import { AppRoute } from "./routes.ts"

export const AppMessage = UiSchema.TaggedEnum({
  ChangedRoute: { route: AppRoute }
})

type AppMsg = typeof AppMessage.Type

const sidebar = (h: Html.H<AppMsg>, active: string) =>
  h.aside.class("hidden w-56 shrink-0 md:block").children(
    h.nav.class("sticky top-24 flex flex-col gap-7 text-sm").children(
      docGroups.map((group) =>
        h.div.key(group.name).class("flex flex-col").children(
          h.p.class(
            "mb-2 text-[11px] font-semibold uppercase tracking-[0.14em] text-[var(--muted)]"
          ).children(group.name),
          group.docs.map((doc) =>
            h.a.key(doc.slug)
              .class(
                "-mx-2 rounded-md px-2 py-1 no-underline",
                doc.slug === active
                  ? "bg-[var(--surface)] font-medium text-[var(--fg)]"
                  : "text-[var(--muted)] hover:text-[var(--fg)]"
              )
              .attr("href", AppRoute.Doc.href({ params: { slug: doc.slug } }))
              .children(doc.title)
          )
        )
      )
    )
  )

const navLink = (h: Html.H<AppMsg>, href: string, label: string) => {
  const external = /^https?:\/\//.test(href)
  return h.a.class("text-[var(--muted)] no-underline hover:text-[var(--fg)]")
    .attr("href", href)
    .attr("target", external ? "_blank" : undefined)
    .attr("rel", external ? "noopener noreferrer" : undefined)
    .children(label)
}

export const App = Html.component({
  name: "App",
  props: Schema.Struct({ route: AppRoute }),
  model: Schema.Struct({ route: AppRoute }),
  message: AppMessage
}).make({
  init: ($) => ({ route: $.props.route }),
  update: (_$, message) =>
    AppMessage.match(message, {
      ChangedRoute: ({ route }) => ({ route })
    }),
  subscriptions: ({ model }) => [
    Router.subscription(AppRoute, model.route, (route) =>
      AppMessage.ChangedRoute({ route })
    )
  ],
  head: () => [
    Head.titleTemplate((title) => `${title} · eThang Agent`),
    HtmlHead.lang("en")
  ],
  view: (h, { route }) => {
    const page = AppRoute.match(route, {
      Home: (current) => HomePage(h, { key: AppRoute.printPath(current) }),
      Doc: (current) =>
        DocPage(h, {
          key: AppRoute.printPath(current),
          props: { slug: current.params.slug }
        }),
      NotFound: (current) => NotFoundPage(h, { key: AppRoute.printPath(current) })
    })
    return h.div.class("min-h-screen").children(
      h.header.class(
        "sticky top-0 z-20 border-b border-[var(--border)] bg-[var(--bg)]/85 backdrop-blur"
      ).children(
        h.div.class("mx-auto flex h-14 max-w-[1512px] items-center gap-6 px-6").children(
          h.a.class("text-[15px] font-semibold tracking-tight no-underline")
            .attr("href", AppRoute.Home.href())
            .children("eThang Agent"),
          h.nav.class("flex items-center gap-5 text-sm").children(
            navLink(h, AppRoute.Doc.href({ params: { slug: "getting-started" } }), "Guide"),
            navLink(h, AppRoute.Doc.href({ params: { slug: "cli" } }), "Reference"),
            navLink(h, "https://github.com/eglove/ethang-agent", "GitHub")
          )
        )
      ),
      h.div.class("mx-auto flex max-w-[1512px] gap-10 px-6 py-10").children(
        route._tag === "Doc" ? sidebar(h, route.params.slug) : undefined,
        h.main.class("min-w-0 flex-1").children(page)
      )
    )
  }
})
