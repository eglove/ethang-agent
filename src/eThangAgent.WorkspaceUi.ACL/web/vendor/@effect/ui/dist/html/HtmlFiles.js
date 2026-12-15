import * as Data from "effect/Data";
import * as Effect from "effect/Effect";
import * as Base64 from "effect/encoding/Base64";
import * as Schema from "effect/Schema";
import * as Stream from "effect/Stream";
import * as Command from "../Command.js";
import * as files from "./internal/files.js";
/**
 * A read of a `Blob` failed, such as for a file deleted or changed after the
 * user chose it. `cause` is the browser's error.
 *
 * @stability experimental
 * @category errors
 * @since 0.1.0
 */
export class FileReadError extends /*#__PURE__*/Data.TaggedError("FileReadError") {}
/**
 * Reads all of `blob`'s bytes. Interrupting it cancels the read.
 *
 * **Details**
 *
 * It reads `blob.stream()`, so it runs wherever `Blob` does, Node and
 * workers included. Read part of a large file with `blob.slice`.
 *
 * @stability experimental
 * @category reading
 * @since 0.1.0
 */
export const readAsBytes = blob => Stream.mkUint8Array(bytesOf(blob));
const bytesOf = blob => Stream.fromReadableStream({
  evaluate: () => blob.stream(),
  onError: cause => new FileReadError({
    cause
  })
});
/**
 * Reads `blob` as text in `encoding`, UTF-8 by default, as `TextDecoder`
 * decodes it. Interrupting it cancels the read.
 *
 * @stability experimental
 * @category reading
 * @since 0.1.0
 */
export const readAsText = (blob, encoding) => bytesOf(blob).pipe(Stream.decodeText({
  encoding
}), Stream.mkString);
/**
 * Reads `blob` as a `data:` URL with its type and base64 content, as
 * `FileReader.readAsDataURL` does. Interrupting it cancels the read.
 *
 * **Details**
 *
 * The URL holds the whole content, so it costs a third more than the file
 * wherever it goes, the Model and the message log included. For a large
 * image, prefer `URL.createObjectURL`, revoked once the image isn't shown.
 *
 * @stability experimental
 * @category reading
 * @since 0.1.0
 */
export const readAsDataUrl = blob => Effect.map(readAsBytes(blob), bytes => `data:${blob.type === "" ? "application/octet-stream" : blob.type};base64,${Base64.encode(bytes)}`);
/**
 * The file picker and downloads. It defaults to one whose picks never settle
 * and whose downloads do nothing.
 *
 * @stability experimental
 * @category references
 * @since 0.1.0
 */
export const Files = files.Files;
files.load({
  pick: (document, htmlHost, options) => Effect.callback(resume => {
    const input = document.createElement("input");
    input.type = "file";
    input.multiple = options.multiple === true;
    if (options.accept !== undefined) input.accept = options.accept.join(",");
    if (options.capture !== undefined) {
      input.setAttribute("capture", options.capture);
    }
    const settle = picked => resume(Effect.succeed({
      opened: true,
      files: picked
    }));
    input.onchange = () => settle(Array.from(input.files ?? []));
    input.oncancel = () => settle([]);
    if (!htmlHost.showPicker(input)) {
      return resume(Effect.succeed({
        opened: false,
        files: []
      }));
    }
    return Effect.sync(() => {
      input.onchange = null;
      input.oncancel = null;
    });
  }),
  download: (document, file) => Effect.sync(() => {
    const view = document.defaultView;
    if (view === null || typeof view.URL?.createObjectURL !== "function") {
      return;
    }
    const url = view.URL.createObjectURL(file);
    // Delay revocation beyond the Effect: the browser does not report when
    // it has finished reading the URL.
    view.setTimeout(() => view.URL.revokeObjectURL(url), 40_000);
    const anchor = document.createElement("a");
    anchor.href = url;
    anchor.download = file.name;
    anchor.click();
  })
});
/**
 * The Command behind `pick`, for a story's `.resolve(HtmlFiles.Pick, { opened, files })`.
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const Pick = /*#__PURE__*/Command.make("HtmlFiles.pick", {
  args: {
    accept: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Array(Schema.String)),
    multiple: /*#__PURE__*/Schema.optional(Schema.Boolean),
    capture: /*#__PURE__*/Schema.optional(/*#__PURE__*/Schema.Literals(["user", "environment"]))
  }
}, options => Files.use(files => files.pick(options)));
/**
 * Opens the browser's file picker and sends `f`'s message with the files the
 * user chose, or none when they dismissed it.
 *
 * **When to use**
 *
 * Use to open a picker from something other than a file input, such as a
 * menu item or a keyboard shortcut. A visible "Choose file" control is better
 * as a `label` for a file input, which the browser opens itself.
 *
 * **Details**
 *
 * See `Picked` for when the browser refuses to open it, and `Files` for
 * when it settles.
 *
 * **Example** (Opening a picker from a keyboard shortcut)
 *
 * ```ts
 * import { UiSchema } from "@effect/ui"
 * import { HtmlFiles } from "@effect/ui/html"
 * import { Schema } from "effect"
 *
 * const Message = UiSchema.TaggedEnum({
 *   PressedOpen: {},
 *   PickedImages: { files: Schema.Array(Schema.instanceOf(File)) }
 * })
 *
 * const command = HtmlFiles.pick(
 *   ({ files }) => Message.PickedImages({ files }),
 *   { accept: ["image/*"], multiple: true }
 * )
 * ```
 *
 * @stability experimental
 * @category commands
 * @since 0.1.0
 */
export const pick = (f, options = {}) => Command.map(Pick.make(options), f);
/**
 * Requests a download of `file` under `file.name`, without confirming a save.
 *
 * **When to use**
 *
 * Use at the end of a Command that makes the file, such as one that encodes
 * the Model as a JSON backup. Build the file in the Command from plain args,
 * not in `update`, so a story matches the args by value. The message log
 * still encodes those args, so declare a field that mustn't be logged with
 * `Schema.Redacted`.
 *
 * **Details**
 *
 * Completion does not tell the app whether the user saved the file, cancelled,
 * or the browser blocked the download. The default service does nothing;
 * `BrowserHost.layer` also skips the request if object URLs are unavailable.
 * Otherwise, `BrowserHost.layer` clicks a detached link to an object URL of the file,
 * and revokes the URL 40 seconds later, so interrupting the Command never
 * cancels a download that started.
 *
 * **Example** (Exporting the Model as JSON)
 *
 * ```ts
 * import { Command, Component } from "@effect/ui"
 * import { HtmlFiles } from "@effect/ui/html"
 * import { Effect, Schema } from "effect"
 *
 * const Settings = Schema.Struct({ theme: Schema.String })
 *
 * const Export = Command.make(
 *   "Export",
 *   { args: { settings: Settings } },
 *   ({ settings }) =>
 *     HtmlFiles.download(
 *       new File([JSON.stringify(settings)], "settings.json", {
 *         type: "application/json"
 *       })
 *     ).pipe(Effect.as(Component.noop))
 * )
 * ```
 *
 * @stability experimental
 * @category downloading
 * @since 0.1.0
 */
export const download = file => Files.use(files => files.download(file));
//# sourceMappingURL=HtmlFiles.js.map