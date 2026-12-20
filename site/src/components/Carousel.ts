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
    src: "/images/home/carousel-1.png",
    alt: "Harness screenshot 1",
    caption: "The harness interface, view 1 of 4"
  },
  {
    src: "/images/home/carousel-2.png",
    alt: "Harness screenshot 2",
    caption: "The harness interface, view 2 of 4"
  },
  {
    src: "/images/home/carousel-3.png",
    alt: "Harness screenshot 3",
    caption: "The harness interface, view 3 of 4"
  },
  {
    src: "/images/home/carousel-4.png",
    alt: "Harness screenshot 4",
    caption: "The harness interface, view 4 of 4"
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
      h.div.class("aspect-[16/9] overflow-hidden").children(
        h.img.class("block h-full w-full object-cover")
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
