import { Head } from "@effect/ui"
import { Html } from "@effect/ui/html"
import { Schema } from "effect"
import { AppRoute } from "../routes.ts"

const feature = (
  h: Html.H<never>,
  title: string,
  body: string
) =>
  h.div.class("rounded-lg border border-[var(--border)] bg-[var(--surface)] p-5").children(
    h.h3.class("mb-1.5 text-[15px] font-semibold").children(title),
    h.p.class("text-sm text-[var(--muted)]").children(body)
  )

const docLink = (h: Html.H<never>, slug: string, title: string, summary: string) =>
  h.a.class(
    "block rounded-lg border border-[var(--border)] p-4 no-underline transition-colors hover:border-[var(--accent)]"
  )
    .attr("href", AppRoute.Doc.href({ params: { slug } }))
    .children(
      h.p.class("mb-1 text-[15px] font-semibold").children(title),
      h.p.class("text-sm text-[var(--muted)]").children(summary)
    )

export const HomePage = Html.component({
  name: "HomePage",
  model: Schema.Struct({}),
  message: Schema.Never
}).make({
  init: () => ({}),
  update: ($) => $.model,
  head: () => [Head.title("Documentation")],
  view: (h) =>
    h.div.class("flex flex-col gap-14").children(
      h.section.class("flex flex-col gap-5 pt-6").children(
        h.p.class("text-xs font-semibold uppercase tracking-[0.18em] text-[var(--accent)]").children(
          "Windows desktop + local HTTP API"
        ),
        h.h1.class("max-w-2xl text-4xl font-bold leading-[1.1] tracking-tight sm:text-5xl").children(
          "A harness for stakeholders."
        ),
        h.p.class("max-w-2xl text-lg text-[var(--muted)]").children(
          "eThang Agent runs AI sessions in a folder you choose. It supplies tools, procedures, durable records, and resumable workflows. You decide what done means and review the evidence."
        ),
        h.div.class("flex flex-wrap gap-3 pt-1").children(
          h.a.class(
            "rounded-md bg-[var(--fg)] px-4 py-2 text-sm font-medium text-[var(--bg)] no-underline"
          )
            .attr("href", AppRoute.Doc.href({ params: { slug: "getting-started" } }))
            .children("Get started"),
          h.a.class(
            "rounded-md border border-[var(--border)] px-4 py-2 text-sm font-medium no-underline"
          )
            .attr("href", "https://github.com/eglove/ethang-agent")
            .attr("target", "_blank")
            .attr("rel", "noopener noreferrer")
            .children("View the source")
        )
      ),
      h.section.class("grid gap-4 sm:grid-cols-3").children(
        feature(
          h,
          "Work in your project",
          "Sessions read and change the directory you choose. Opening a workspace creates no configuration or state files in it."
        ),
        feature(
          h,
          "Inspect the work",
          "Transcripts, tool results, workflow journals, and experiment notes give you a record to review later."
        ),
        feature(
          h,
          "Resume repeated jobs",
          "Workflow checkpoints preserve completed steps and agent reports. Repair a failure without spending another turn on work that already succeeded."
        )
      ),
      h.figure.class("overflow-hidden rounded-lg border border-[var(--border)] bg-[var(--surface)]").children(
        h.img.class("block h-auto w-full")
          .attr("src", "/images/use-cases/release-panel.png")
          .attr("alt", "The cut-release demo's workspace UI, showing Git status, the next tag, and a completed workflow journal")
          .attr("loading", "lazy"),
        h.figcaption.class("border-t border-[var(--border)] px-4 py-3 text-sm text-[var(--muted)]").children(
          "A project-defined release panel, rendered by the desktop. It reads Git state and workflow history through the workspace context."
        )
      ),
      h.section.class("flex flex-col gap-4").children(
        h.h2.class("text-xl font-semibold tracking-tight").children("Install and open a project"),
        h.pre.class(
          "overflow-x-auto rounded-lg border border-[var(--border)] bg-[var(--code-bg)] p-4 font-mono text-sm"
        ).children(
          h.code.children(
            "winget install --id eThang.agent\n",
            "ethang-agent C:\\path\\to\\workspace\n"
          )
        ),
        h.p.class("text-sm text-[var(--muted)]").children(
          "Configure an OpenRouter API key in Settings before starting a session. Run ethang-agent without a path to choose a folder in the launcher."
        )
      ),
      h.section.class("flex flex-col gap-4").children(
        h.h2.class("text-xl font-semibold tracking-tight").children("Read the documentation"),
        h.div.class("grid gap-3 sm:grid-cols-2").children(
          docLink(h, "getting-started", "Getting started", "Install, connect OpenRouter, and open your first workspace."),
          docLink(h, "sessions", "Sessions and agents", "Run turns, steer active work, and read other agents' results."),
          docLink(h, "workflows", "Workflows", "Checkpoint commands and agent sessions, then resume after a failure."),
          docLink(h, "use-cases", "Use cases", "Explore release, test-triage, and document-answer demos."),
          docLink(h, "workspace-ui", "Workspace UI", "Add a project-specific Avalonia panel to the desktop."),
          docLink(h, "cli-and-api", "CLI and HTTP API", "Start the local service and drive sessions over HTTP.")
        )
      )
    )
})
