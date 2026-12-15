/**
 * Markdown documents as data, and the fold that renders them with `h`.
 *
 * A `Document` is the block tree of one Markdown source: CommonMark without
 * raw HTML, plus GFM tables and strikethrough, and island directives that
 * render your own views. `MarkdownParser.parseMarkdown` builds one, and the
 * Vite plugin in `@effect/ui/html/MarkdownVite` compiles `.md` imports
 * into its JSON form at build time, so no parser ships to the browser.
 * `decodeDocument` turns that JSON back into a `Document`, and `view`
 * renders it, with an override for any node and a view for each island.
 *
 * **Example** (Rendering a compiled post)
 *
 * ```ts
 * import { type Html, Markdown, MarkdownParser } from "@effect/ui/html"
 *
 * const post = MarkdownParser.parseMarkdown("# Hello\n\nRead the [changelog](/changelog).")
 *
 * const Post = <Msg>(h: Html.H<Msg>) =>
 *   Markdown.view(h, post, {
 *     views: {
 *       Link: (h, link, content) => h.a.attr("href", link.url).class("underline").children(content)
 *     }
 *   }).class("prose")
 * ```
 *
 * @stability experimental
 * @since 0.1.0
 */
import * as Option from "effect/Option";
import * as Predicate from "effect/Predicate";
import * as Schema from "effect/Schema";
import { scheme } from "./internal/url.js";
/**
 * Whether a link or image URL is allowed in a document: relative, or with the
 * `http:`, `https:`, `mailto:` or `tel:` scheme.
 *
 * **Details**
 *
 * ASCII control characters and spaces are ignored when reading the scheme,
 * as browsers ignore them, so `java\tscript:` is rejected like
 * `javascript:`.
 *
 * @stability experimental
 * @category predicates
 * @since 0.1.0
 */
export const isAllowedUrl = url => {
  const found = scheme(url);
  return found === undefined || found === "http" || found === "https" || found === "mailto" || found === "tel";
};
/** @internal */
export const unsupportedUrl = (url, line) => `Unsupported URL scheme in "${url}"${line === undefined ? "" : ` (line ${line})`}. Link and image URLs may be relative, or use the http:, https:, mailto:, or tel: schemes.`;
/**
 * A link or image URL that passes `isAllowedUrl`.
 *
 * @stability experimental
 * @category schemas
 * @since 0.1.0
 */
export const Url = /*#__PURE__*/Schema.String.check(/*#__PURE__*/Schema.makeFilter(url => isAllowedUrl(url) || unsupportedUrl(url)));
const OptionalString = /*#__PURE__*/Schema.OptionFromNullOr(Schema.String);
/**
 * The schema of an inline node.
 *
 * @stability experimental
 * @category schemas
 * @since 0.1.0
 */
export const Inline = /*#__PURE__*/Schema.suspend(() => Schema.Union([Schema.TaggedStruct("Text", {
  value: Schema.String
}), Schema.TaggedStruct("InlineCode", {
  value: Schema.String
}), Schema.TaggedStruct("HardBreak", {}), Schema.TaggedStruct("Emphasis", {
  content: Schema.Array(Inline)
}), Schema.TaggedStruct("Strong", {
  content: Schema.Array(Inline)
}), Schema.TaggedStruct("Strikethrough", {
  content: Schema.Array(Inline)
}), Schema.TaggedStruct("Link", {
  url: Url,
  title: OptionalString,
  content: Schema.Array(Inline)
}), Schema.TaggedStruct("Image", {
  url: Url,
  alt: Schema.String,
  title: OptionalString
})]));
const TableRowSchema = /*#__PURE__*/Schema.TaggedStruct("TableRow", {
  cells: /*#__PURE__*/Schema.Array(/*#__PURE__*/Schema.TaggedStruct("TableCell", {
    content: /*#__PURE__*/Schema.Array(Inline)
  }))
});
/**
 * The schema of a block node.
 *
 * @stability experimental
 * @category schemas
 * @since 0.1.0
 */
export const Block = /*#__PURE__*/Schema.suspend(() => Schema.Union([Schema.TaggedStruct("Heading", {
  level: Schema.Literals([1, 2, 3, 4, 5, 6]),
  content: Schema.Array(Inline)
}), Schema.TaggedStruct("Paragraph", {
  content: Schema.Array(Inline)
}), Schema.TaggedStruct("CodeBlock", {
  language: OptionalString,
  meta: OptionalString,
  value: Schema.String
}), Schema.TaggedStruct("List", {
  isOrdered: Schema.Boolean,
  startNumber: Schema.OptionFromNullOr(Schema.Number),
  items: Schema.NonEmptyArray(Schema.TaggedStruct("ListItem", {
    blocks: Schema.Array(Block)
  }))
}), Schema.TaggedStruct("Blockquote", {
  blocks: Schema.Array(Block)
}), Schema.TaggedStruct("ThematicBreak", {}), Schema.TaggedStruct("Table", {
  alignments: Schema.Array(Schema.Literals(["None", "Left", "Center", "Right"])),
  headerRow: TableRowSchema,
  bodyRows: Schema.Array(TableRowSchema)
}), Schema.TaggedStruct("Island", {
  name: Schema.String,
  attributes: Schema.Record(Schema.String, Schema.String),
  blocks: Schema.Array(Block)
})]));
/**
 * The schema of a `Document`, with its JSON form as the encoded side.
 *
 * @stability experimental
 * @category schemas
 * @since 0.1.0
 */
export const Document = /*#__PURE__*/Schema.Struct({
  blocks: /*#__PURE__*/Schema.Array(Block)
});
const decodeUncached = /*#__PURE__*/Schema.decodeUnknownSync(Document);
const decoded = /*#__PURE__*/new WeakMap();
/**
 * Decodes the JSON form of a document, such as the default export of a
 * compiled `.md` module. Throws on anything outside the vocabulary,
 * including a URL that fails `isAllowedUrl`.
 *
 * **Details**
 *
 * The result is cached per input object, so calling it from a view decodes
 * a module once rather than on every render. Passing `options` skips the
 * cache.
 *
 * @stability experimental
 * @category decoding
 * @since 0.1.0
 */
export const decodeDocument = (input, options) => {
  if (options !== undefined || !Predicate.isObject(input)) {
    return decodeUncached(input, options);
  }
  const cached = decoded.get(input);
  if (cached !== undefined) {
    return cached;
  }
  const document = decodeUncached(input);
  decoded.set(input, document);
  return document;
};
/**
 * Encodes a document into its JSON form.
 *
 * @stability experimental
 * @category encoding
 * @since 0.1.0
 */
export const encodeDocument = /*#__PURE__*/Schema.encodeSync(Document);
const textAlign = {
  None: undefined,
  Left: "left",
  Center: "center",
  Right: "right"
};
/**
 * Unstyled semantic elements for every node. Call one from an override to
 * keep its element and change something around it.
 *
 * @stability experimental
 * @category views
 * @since 0.1.0
 */
export const defaultViews = {
  Text: (_h, {
    value
  }) => value,
  InlineCode: (h, {
    value
  }) => h.code.children(value),
  HardBreak: h => h.br,
  Emphasis: (h, _emphasis, content) => h.em.children(content),
  Strong: (h, _strong, content) => h.strong.children(content),
  Strikethrough: (h, _strikethrough, content) => h.del.children(content),
  Link: (h, {
    title,
    url
  }, content) => h.a.attr("href", url).attr("title", Option.getOrUndefined(title)).children(content),
  Image: (h, {
    alt,
    title,
    url
  }) => h.img.attr("src", url).attr("alt", alt).attr("title", Option.getOrUndefined(title)),
  // Cast to one builder type: `children` on a union of builders requires `unknown`.
  Heading: (h, {
    level
  }, content) => h[`h${level}`].children(content),
  Paragraph: (h, _paragraph, content) => h.p.children(content),
  CodeBlock: (h, {
    value
  }) => h.pre.children(h.code.children(value)),
  List: (h, {
    isOrdered,
    startNumber
  }, items) => isOrdered ? h.ol.attr("start", Option.getOrUndefined(Option.map(startNumber, String))).children(items) : h.ul.children(items),
  ListItem: (h, _listItem, blocks) => h.li.children(blocks),
  Blockquote: (h, _blockquote, blocks) => h.blockquote.children(blocks),
  ThematicBreak: h => h.hr,
  Table: (h, _table, headerRow, bodyRows) => h.table.children(h.thead.children(headerRow), h.tbody.children(bodyRows)),
  TableRow: (h, _tableRow, cells) => h.tr.children(cells),
  // Cast for the same reason as `Heading`.
  TableCell: (h, _tableCell, content, alignment, isHeader) => (isHeader ? h.th : h.td).style({
    textAlign: textAlign[alignment]
  }).children(content)
};
const warned = /*#__PURE__*/new Set();
const warnOnce = (key, message) => {
  if (!warned.has(key)) {
    warned.add(key);
    // oxlint-disable-next-line no-console
    console.warn(message());
  }
};
/**
 * Pairs island attribute schemas with typed island views. Each view
 * receives its attributes decoded through its schema. Attributes that fail
 * the schema render nothing and warn once per name.
 *
 * **Details**
 *
 * Pass the same definitions to the parser's `islands` option, so that bad
 * attributes fail the build before they reach this decode.
 *
 * @stability experimental
 * @category islands
 * @since 0.1.0
 */
export const islandsFor = (definitions, views) => {
  const islands = {};
  for (const name of Object.keys(definitions)) {
    const decode = Schema.decodeUnknownExit(definitions[name]);
    const render = views[name];
    islands[name] = (h, attributes, content, occurrenceIndex) => {
      const exit = decode(attributes);
      if (exit._tag === "Success") {
        return render(h, exit.value, content, occurrenceIndex);
      }
      warnOnce(`attributes:${name}`, () => `[@effect/ui/html/Markdown] Invalid attributes for island "${name}", so it renders nothing. Pass the island definitions to the parser's islands option to catch this at build time. ${exit.cause}`);
      return undefined;
    };
  }
  return islands;
};
/**
 * Renders a document's blocks, one node per top-level block, to place in
 * your own container.
 *
 * @stability experimental
 * @category views
 * @since 0.1.0
 */
export const viewBlocks = (h, document, config = {}) => {
  const views = {
    ...defaultViews,
    ...config.views
  };
  const islands = config.islands ?? {};
  const occurrences = new Map();
  const nextOccurrence = key => {
    const index = occurrences.get(key) ?? 0;
    occurrences.set(key, index + 1);
    return index;
  };
  const inlines = nodes => nodes.map(inline);
  const inline = node => {
    switch (node._tag) {
      case "Text":
        return views.Text(h, node);
      case "InlineCode":
        return views.InlineCode(h, node);
      case "HardBreak":
        return views.HardBreak(h, node);
      case "Emphasis":
        return views.Emphasis(h, node, inlines(node.content));
      case "Strong":
        return views.Strong(h, node, inlines(node.content));
      case "Strikethrough":
        return views.Strikethrough(h, node, inlines(node.content));
      case "Link":
        return views.Link(h, node, inlines(node.content));
      case "Image":
        return views.Image(h, node);
    }
  };
  const row = (table, tableRow, isHeader) => views.TableRow(h, tableRow, tableRow.cells.map((cell, column) => views.TableCell(h, cell, inlines(cell.content), table.alignments[column] ?? "None", isHeader)));
  const blocks = nodes => nodes.flatMap(node => block(node) ?? []);
  const block = node => {
    switch (node._tag) {
      case "Heading":
        return views.Heading(h, node, inlines(node.content));
      case "Paragraph":
        return views.Paragraph(h, node, inlines(node.content));
      case "CodeBlock":
        return views.CodeBlock(h, node, nextOccurrence("CodeBlock"));
      case "List":
        return views.List(h, node, node.items.map(item => views.ListItem(h, item, blocks(item.blocks))));
      case "Blockquote":
        return views.Blockquote(h, node, blocks(node.blocks));
      case "ThematicBreak":
        return views.ThematicBreak(h, node);
      case "Table":
        return views.Table(h, node, row(node, node.headerRow, true), node.bodyRows.map(body => row(node, body, false)));
      case "Island":
        {
          const occurrenceIndex = nextOccurrence(`Island:${node.name}`);
          const island = Object.hasOwn(islands, node.name) ? islands[node.name] : undefined;
          if (island === undefined) {
            warnOnce(`missing:${node.name}`, () => `[@effect/ui/html/Markdown] No island view registered for "${node.name}", so it renders nothing. Add it to the islands passed to Markdown.view.`);
            return undefined;
          }
          return island(h, node.attributes, blocks(node.blocks), occurrenceIndex);
        }
    }
  };
  return blocks(document.blocks);
};
/**
 * Renders a document in a `div`. Every node renders with `defaultViews`
 * unless `config.views` overrides it, and every island with its view in
 * `config.islands`.
 *
 * @stability experimental
 * @category views
 * @since 0.1.0
 */
export const view = (h, document, config) => h.div.children(viewBlocks(h, document, config));
//# sourceMappingURL=Markdown.js.map