/// <reference types="@effect/ui/html/HtmlServerViteDocument" />
import { layerHttp } from "@effect/ui/html/HtmlServerHttp"
import { document } from "virtual:@effect/ui/document"
import { App } from "./App.ts"
import { docPaths } from "./content.ts"
import { AppRoute } from "./routes.ts"

export default layerHttp(App, {
  routes: AppRoute,
  document,
  base: import.meta.env.BASE_URL
})

// Every page, plus one unknown path whose 404 response becomes 404.html.
export const prerender = [...docPaths, "/not-found"]
