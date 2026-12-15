/**
 * The HTML vocabulary, browser host, browser router, server renderer, and
 * the Commands, Subscriptions and services of the live document for
 * `@effect/ui`.
 *
 * `HtmlCommand` holds the Commands that take a ref, and `HtmlSubscription`
 * the Subscriptions to the page (document, window, animation frames), as
 * opposed to one element's events. Anything that is neither, or that groups
 * several kinds around one browser feature, is its own module, such as
 * `HtmlFiles`, `HtmlImages`, `HtmlKeyboard` or `Canvas`.
 *
 * @stability experimental
 * @since 0.1.0
 */
// @barrel(!(HtmlServerHttp|HtmlServerVite|MarkdownVite|*.d).ts): Auto-generated exports. Do not edit manually.
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as BrowserHost from "./BrowserHost.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as BrowserRouter from "./BrowserRouter.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as Canvas from "./Canvas.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as Html from "./Html.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlCommand from "./HtmlCommand.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlFiles from "./HtmlFiles.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlHead from "./HtmlHead.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlHydrate from "./HtmlHydrate.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlImages from "./HtmlImages.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlKeyboard from "./HtmlKeyboard.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlScheduler from "./HtmlScheduler.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlServer from "./HtmlServer.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as HtmlSubscription from "./HtmlSubscription.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as Markdown from "./Markdown.js";
/**
 * @stability experimental
 * @since 0.1.0
 */
export * as MarkdownParser from "./MarkdownParser.js";
//# sourceMappingURL=index.js.map