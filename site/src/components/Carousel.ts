import { UiSchema } from "@effect/ui"
import { Html } from "@effect/ui/html"
import { Schema } from "effect"

export interface CarouselSlide {
  readonly src: string
  readonly alt: string
  readonly caption: string
}

export const carouselSlides: ReadonlyArray<CarouselSlide> = [
  {
    src: "/images/home/chat.jpg",
    alt: "The Agents tab showing a session transcript with a streaming exec tool card",
    caption: "The Agents tab: a session transcript with each tool call, its streamed output, and its result."
  },
  {
    src: "/images/home/files.jpg",
    alt: "The Files tab showing a file tree beside the rendered README",
    caption: "The Files tab: browse the workspace and read its files."
  },
  {
    src: "/images/home/git.jpg",
    alt: "The Git tab showing commit history, changed files, and a diff",
    caption: "The Git tab: working-tree changes and history for the workspace."
  },
  {
    src: "/images/home/ui.jpg",
    alt: "The UI tab showing a workspace's own panel, a graph of linked notes",
    caption: "The UI tab: a panel the workspace itself supplies."
  },
  {
    src: "/images/home/database.jpg",
    alt: "The Database tab listing the app's tables with a stored state value open",
    caption: "The Database tab: the app's own tables and the state it holds."
  },
  {
    src: "/images/home/ledger.jpg",
    alt: "The Ledger tab showing an experiment's hypotheses, predictions, and verdicts",
    caption: "The Ledger tab: what each experiment hypothesized, predicted, and found."
  },
  {
    src: "/images/home/workflow.jpg",
    alt: "The Workflows tab showing a run's step graph, log, and script",
    caption: "The Workflows tab: a run's steps, its log, and the script that drove it."
  }
]

export const CarouselMessage = UiSchema.TaggedEnum({
  Previous: {},
  Next: {},
  Select: { slide: Schema.Finite }
})

export type CarouselMessage = typeof CarouselMessage.Type

const CarouselModel = Schema.Struct({ slide: Schema.Finite })

const normalizeSlide = (slide: number) =>
  ((slide % carouselSlides.length) + carouselSlides.length) % carouselSlides.length

export const Carousel = Html.component({
  name: "Carousel",
  model: CarouselModel,
  message: CarouselMessage
}).make({
  init: () => ({ slide: 0 }),
  update: ($, message) =>
    CarouselMessage.match(message, {
      Previous: () => ({ slide: normalizeSlide($.model.slide - 1) }),
      Next: () => ({ slide: normalizeSlide($.model.slide + 1) }),
      Select: ({ slide }) => ({ slide: normalizeSlide(slide) })
    }),
  view: (h, model) => {
    const active = carouselSlides[model.slide]
    return h.figure.class(
      "overflow-hidden rounded-lg border border-[var(--border)] bg-[var(--surface)]"
    ).children(
      h.div.class("aspect-[16/9] overflow-hidden bg-[var(--code-bg)]").children(
        h.img.class("block h-full w-full object-contain")
          .attr("src", active.src)
          .attr("alt", active.alt)
      ),
      h.figcaption.class(
        "border-t border-[var(--border)] px-4 py-3 text-sm text-[var(--muted)]"
      ).children(active.caption),
      h.div.class(
        "flex items-center justify-between gap-3 border-t border-[var(--border)] px-4 py-3"
      ).children(
        h.button.attr("type", "button")
          .attr("aria-label", "Previous slide")
          .class(
            "rounded-md border border-[var(--border)] px-3 py-1.5 text-sm font-medium"
          )
          .on("click", CarouselMessage.Previous())
          .children("Previous"),
        h.div.class("flex items-center gap-2").children(
          carouselSlides.map((_, index) =>
            h.button.key(String(index))
              .attr("type", "button")
              .attr("aria-label", `Go to slide ${index + 1}`)
              .attr("aria-current", index === model.slide ? "true" : undefined)
              .class(
                index === model.slide
                  ? "h-2.5 w-2.5 rounded-full bg-[var(--fg)]"
                  : "h-2.5 w-2.5 rounded-full bg-[var(--border)]"
              )
              .on("click", CarouselMessage.Select({ slide: index }))
              .children(h.span.class("sr-only").children(String(index + 1)))
          )
        ),
        h.button.attr("type", "button")
          .attr("aria-label", "Next slide")
          .class(
            "rounded-md border border-[var(--border)] px-3 py-1.5 text-sm font-medium"
          )
          .on("click", CarouselMessage.Next())
          .children("Next")
      )
    )
  }
})
