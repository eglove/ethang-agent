// @vitest-environment happy-dom
import { HtmlLocator, HtmlScene } from "@effect/ui/html/testing"
import { Story } from "@effect/ui/testing"
import { assert, describe, it } from "@effect/vitest"
import { Effect } from "effect"
import { Carousel, CarouselMessage, carouselSlides } from "./Carousel.ts"

describe("Carousel", () => {
  it.effect("advances, wraps, and selects slides", () =>
    Effect.gen(function*() {
      const s = yield* Story.make(Carousel, {})
      assert.strictEqual(s.model.slide, 0)

      s.send(CarouselMessage.Next())
      assert.strictEqual(s.model.slide, 1)

      for (let index = 1; index < carouselSlides.length; index++) {
        s.send(CarouselMessage.Next())
      }
      assert.strictEqual(s.model.slide, 0)

      s.send(CarouselMessage.Previous())
      assert.strictEqual(s.model.slide, carouselSlides.length - 1)

      s.send(CarouselMessage.Select({ slide: 2 }))
      assert.strictEqual(s.model.slide, 2)
    }))

  it.effect("shows the next screenshot and marks its dot", () =>
    Effect.gen(function*() {
      const s = yield* HtmlScene.make(Carousel, {})

      s.expect(HtmlLocator.role("img", { name: carouselSlides[0].alt }))
        .toHaveAttribute("src", carouselSlides[0].src)
      s.click(HtmlLocator.role("button", { name: "Next slide" }))
      s.expect(HtmlLocator.role("img", { name: carouselSlides[1].alt }))
        .toHaveAttribute("src", carouselSlides[1].src)
      s.expect(HtmlLocator.role("button", { name: "Go to slide 2" })).toHaveAttribute(
        "aria-current",
        "true"
      )
    }))
})
