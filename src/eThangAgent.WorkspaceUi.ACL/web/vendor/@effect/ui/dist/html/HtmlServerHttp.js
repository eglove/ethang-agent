/**
 * Serves a routed `@effect/ui` app's pages through `HttpRouter`, with
 * `HtmlServer.renderToHtml` doing the rendering.
 *
 * It is a separate entry point, `@effect/ui/html/HtmlServerHttp`, and
 * `@effect/ui/html` doesn't re-export it. A browser bundle that imports
 * `@effect/ui/html` then takes in none of the `effect/http` modules this
 * module needs, even when it uses a namespace such as `Html` as a value.
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Context from "effect/Context";
import * as Effect from "effect/Effect";
import * as HttpRouter from "effect/http/HttpRouter";
import * as HttpServerResponse from "effect/http/HttpServerResponse";
import * as Option from "effect/Option";
import * as Scope from "effect/Scope";
import * as base from "../internal/base.js";
import { canonical } from "../internal/url.js";
import * as Router from "../Router.js";
import * as HtmlServer from "./HtmlServer.js";
/**
 * Serves a routed app's pages through `HttpRouter`: a `GET *` route that
 * renders the component at the request's URL and answers with a document.
 *
 * **When to use**
 *
 * Use when the app's root takes `{ route }` and mounts in the browser with
 * `Router.props(routes)`, and every service the render needs can be built
 * once with the server.
 *
 * **Details**
 *
 * When built, the Layer applies `base` to route matching and printed links.
 * Closing its Scope restores the previous base. Omitting `base` leaves the
 * routes' base unchanged.
 *
 * Per request it resolves the URL with `routes`. A URL that doesn't resolve
 * is a 404, and a redirected or normalised one is a 301 to
 * `routes.print(route)`, or a 302 when search params were also dropped as
 * invalid. A URL with search params dropped as invalid is a 302 to the same
 * URL without them, keeping the others as written. Otherwise it renders with `HtmlServer.renderToHtml` under
 * `Router.static` at the URL, with `Router.props(routes)` as the props,
 * the same props the client hydrates with. The response is
 * `document(rendered)` as `text/html`.
 *
 * The status is 404 for the catch-all `"/*"` route and 200 otherwise.
 * `status(route, rendered)` overrides it, for example to return 500 when
 * `rendered.failures` is nonempty. `budget` and `static` are `renderToHtml`'s options.
 *
 * The Layer captures the component's services when it is built, so provide
 * them with `Layer.provide`. It needs no request service.
 *
 * **Gotchas**
 *
 * A service provided to the Layer is shared by every request. Render with
 * `HtmlServer.renderToHtml` in your own handler when a service belongs to the
 * request, such as the current user.
 *
 * **Example** (Serving a routed app)
 *
 * ```ts import.meta.vitest
 * import { Layer, Schema } from "effect"
 * import { HttpRouter } from "effect/http"
 * import { Component, Route, Router } from "@effect/ui"
 * import { HtmlServer } from "@effect/ui/html"
 * import { layerHttp } from "@effect/ui/html/HtmlServerHttp"
 *
 * const AppRoute = Route.union({
 *   Home: Route.make("/"),
 *   NotFound: Route.make("/*")
 * })
 *
 * const App = Component.define({
 *   name: "App",
 *   props: Schema.Struct({ route: AppRoute }),
 *   model: Schema.Struct({ route: AppRoute }),
 *   message: Schema.Never
 * }).make({
 *   init: ($) => ({ route: $.props.route }),
 *   update: ($) => $.model,
 *   view: (h, { route }) => h.el("h1", route._tag === "Home" ? "Home" : "Page not found")
 * })
 *
 * const Pages = layerHttp(App, {
 *   routes: AppRoute,
 *   budget: "300 millis",
 *   document: (page) => `<!doctype html>
 * <html ${page.htmlAttributes}>
 *   <head><meta charset="utf-8">${page.head}</head>
 *   <body ${page.bodyAttributes}>
 *     <div id="app">${page.html}</div>
 *     <script type="application/json" id="state">${HtmlServer.serializeState(page.state)}</script>
 *     <script type="module" src="/client.js"></script>
 *   </body>
 * </html>`
 * })
 *
 * const { dispose, handler } = HttpRouter.toWebHandler(Pages, { disableLogger: true })
 * const response = await handler(new Request("http://localhost/nowhere"))
 * response.status // => 404
 * await dispose()
 * ```
 *
 * @see {@link HtmlServer.renderToHtml} for services that belong to the request
 *
 * @stability experimental
 * @category layers
 * @since 0.1.0
 */
export const layerHttp = (component, options) => HttpRouter.use(Effect.fnUntraced(function* (router) {
  if (options.base !== undefined) {
    yield* base.scoped(options.routes, options.base);
  }
  const services = Context.omit(Scope.Scope)(yield* Effect.context());
  const render = HtmlServer.renderToHtml(component, Router.props(options.routes), {
    budget: options.budget,
    static: options.static
  });
  yield* router.add("GET", "*", request => {
    const resolved = options.routes.resolve(request.url);
    if (Option.isNone(resolved)) {
      return Effect.succeed(HttpServerResponse.text("Not found", {
        status: 404
      }));
    }
    const {
      invalid,
      notFound,
      redirected,
      route
    } = resolved.value;
    if (redirected || invalid.length > 0) {
      // Temporary while params are dropped as invalid: the same params may decode later, if the routes change.
      return Effect.succeed(HttpServerResponse.redirect(canonical(options.routes, resolved.value, request.url), {
        status: invalid.length > 0 ? 302 : 301
      }));
    }
    return render.pipe(Effect.provide(Router.static({
      routes: options.routes,
      url: request.url
    })), Effect.provideContext(services), Effect.map(rendered => HttpServerResponse.text(options.document(rendered), {
      status: options.status ? options.status(route, rendered) : notFound ? 404 : 200,
      contentType: "text/html"
    })));
  });
}));
//# sourceMappingURL=HtmlServerHttp.js.map