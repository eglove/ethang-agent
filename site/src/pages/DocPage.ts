import { Head } from "@effect/ui"
import { Html, Markdown } from "@effect/ui/html"
import { Option, Schema } from "effect"
import { docFor, type HighlightedCode } from "../content.ts"
import { DocIslands } from "../markdown.ts"

const codeViews = (
  code: Readonly<Record<string, HighlightedCode>>
): Partial<Markdown.Views<never>> => ({
  // External links leave the site: open them in a new tab, with no referrer and no opener.
  Link: (h, link, content) => {
    const external = /^https?:\/\//.test(link.url)
    return h.a
      .attr("href", link.url)
      .attr("title", Option.getOrUndefined(link.title))
      .attr("target", external ? "_blank" : undefined)
      .attr("rel", external ? "noopener noreferrer" : undefined)
      .children(content)
  },
  CodeBlock: (h, block, occurrence) => {
    const highlighted = code[String(occurrence)]
    const language = block.language._tag === "Some" ? block.language.value : "text"
    if (highlighted === undefined) {
      return h.pre.attr("data-language", language).children(h.code.children(block.value))
    }
    return h.figure.class("codeblock").children(
      highlighted.lang === "text" ? undefined : h.figcaption(highlighted.lang),
      h.pre.attr("data-language", highlighted.lang).children(
        h.code.children(
          highlighted.lines.map((line, index) =>
            h.span.key(String(index)).class("block").children(
              line.spans.map((span) =>
                h.span.style({ color: span.color }).children(span.text)
              ),
              "\n"
            )
          )
        )
      )
    )
  }
})

export const DocPage = Html.component({
  name: "DocPage",
  props: Schema.Struct({ slug: Schema.String }),
  model: Schema.Struct({}),
  message: Schema.Never
}).make({
  init: () => ({}),
  update: ($) => $.model,
  head: ($) => [Head.title(docFor($.props.slug)?.title ?? "Not found")],
  view: (h) => {
    const doc = docFor(h.props.slug)
    if (doc === undefined) {
      return h.section.class("flex flex-col gap-3").children(
        h.h1.class("text-2xl font-bold").children("Page not found"),
        h.p.class("text-[var(--muted)]").children("This documentation page does not exist. Use the navigation to choose another page.")
      )
    }
    const blocks = Markdown.viewBlocks(h, Markdown.decodeDocument(doc.document), {
      views: codeViews(doc.code),
      islands: Markdown.islandsFor(DocIslands, {
        Callout: (h, { tone }, content) =>
          h.aside.class("callout").attr("data-tone", tone).children(content)
      })
    })
    return h.article.class("doc").children(
      h.h1.children(doc.title),
      h.p.class("mb-8 text-lg text-[var(--muted)]").children(doc.summary),
      blocks
    )
  }
})
