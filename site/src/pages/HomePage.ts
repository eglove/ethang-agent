import { Head } from "@effect/ui"
import { Html } from "@effect/ui/html"
import { Schema } from "effect"
import { AppRoute } from "../routes.ts"

const commitment = (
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
    h.div.class("flex max-w-[1104px] flex-col gap-14").children(
      h.section.class("flex flex-col gap-5 pt-6").children(
        h.p.class("text-xs font-semibold uppercase tracking-[0.18em] text-[var(--accent)]").children(
          "AI agent harness"
        ),
        h.h1.class("max-w-2xl text-4xl font-bold leading-[1.1] tracking-tight sm:text-5xl").children(
          "A harness for stakeholders."
        ),
        h.p.class("max-w-2xl text-lg text-[var(--muted)]").children(
          "eThang Agent is an AI agent harness for the person who decides what should be true. Anyone who can state the outcome can use it: the harness supplies the structure - skills, the scientific method, verification gates and strict tool contracts - so any model can complete complex work."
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
        commitment(
          h,
          "Any work, any model",
          "Complex work is decomposed until none of it requires smartness. The harness supplies the structure the model does not have to invent."
        ),
        commitment(
          h,
          "Judgment stays with you",
          "What the work is, why it matters and when it is done remain yours. Implementation belongs to the harness and the model."
        ),
        commitment(
          h,
          "The harness orchestrates",
          "Agents do not supervise other agents. Scheduling belongs to the harness, driven by the records the work itself produces."
        )
      ),
      h.section.class("flex flex-col gap-4").children(
        h.h2.class("text-xl font-semibold tracking-tight").children("Start in one command"),
        h.pre.class(
          "overflow-x-auto rounded-lg border border-[var(--border)] bg-[var(--code-bg)] p-4 font-mono text-sm"
        ).children(
          h.code.children(
            "ethang-agent C:\\path\\to\\workspace\n",
            "ethang-agent --api"
          )
        ),
        h.p.class("text-sm text-[var(--muted)]").children(
          "The desktop opens on a workspace launcher. Naming a directory opens it directly; --api prints how another agent starts the HTTP service."
        )
      ),
      h.section.class("flex flex-col gap-4").children(
        h.h2.class("text-xl font-semibold tracking-tight").children("Read the guide"),
        h.div.class("grid gap-3 sm:grid-cols-2").children(
          docLink(h, "getting-started", "Getting started", "Install, launch and open your first workspace."),
          docLink(h, "sessions", "Sessions and agents", "Conversations, background agents, steering and reports."),
          docLink(h, "tools-and-skills", "Tools and skills", "What the model can do and how matched procedures are supplied."),
          docLink(h, "workflows", "Workflows", "Scripted sequences of steps and sessions with a journal."),
          docLink(h, "use-cases", "Use cases", "The jobs the harness fits, with example workflows and panels."),
          docLink(h, "workspace-ui", "Workspace UI", "A workspace's own interface, compiled into the desktop.")
        )
      )
    )
})
