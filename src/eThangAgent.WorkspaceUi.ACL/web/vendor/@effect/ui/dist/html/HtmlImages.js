import * as Effect from "effect/Effect";
import * as images from "./internal/images.js";
/**
 * The image loader. It defaults to one whose loads never settle.
 *
 * @stability experimental
 * @category references
 * @since 0.1.0
 */
export const Images = images.Images;
images.load((document, source) => Effect.callback(resume => {
  const image = document.createElement("img");
  const settle = status => resume(Effect.succeed(status));
  if (source.referrerPolicy !== undefined) {
    image.referrerPolicy = source.referrerPolicy;
  }
  image.crossOrigin = source.crossOrigin ?? null;
  if (source.sizes !== undefined) image.sizes = source.sizes;
  if (source.srcSet !== undefined) image.srcset = source.srcSet;
  if (source.src !== undefined) image.src = source.src;
  if (image.complete) {
    return settle(image.naturalWidth > 0 ? "loaded" : "error");
  }
  image.onload = () => settle("loaded");
  image.onerror = () => settle("error");
  return Effect.sync(() => {
    image.onload = null;
    image.onerror = null;
  });
}));
//# sourceMappingURL=HtmlImages.js.map